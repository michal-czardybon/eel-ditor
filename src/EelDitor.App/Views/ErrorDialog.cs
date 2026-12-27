using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using EelDitor.App.Services;

namespace EelDitor.App.Views;

/// <summary>
/// The dialog of an unexpected error, with details to copy and send to the developer. One at a time: another error meanwhile is
/// added to its details. An error that keeps coming (in drawing, on a timer) must not keep the user from working, so the same
/// one is shown at most <see cref="MaxTimes"/> times, and not right after it was closed; then it goes to the status bar only.
/// </summary>
internal static class ErrorDialog
{
    private const int MaxTimes = 3, MaxErrorsTogether = 5;
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(5);

    private sealed class Shown { public int Times; public DateTime Closed; }

    private static readonly Dictionary<string, Shown> _shown = [];
    private static TextBox? _openDetails;
    private static readonly List<string> _openSignatures = [];

    /// <summary>Shows the error; false when it is not shown (the caller then says it in the status bar).</summary>
    public static bool Show(Window main, Exception ex)
    {
        string signature = ErrorReport.Signature(ex);
        string details = ErrorReport.Details(ex, DateTime.Now);
        if (_openDetails is { } open)
        {
            if (_openSignatures.Contains(signature)) return true;
            if (_openSignatures.Count >= MaxErrorsTogether) return false;
            _openSignatures.Add(signature);
            open.Text += "\n\n----------------\n\n" + details;
            return true;
        }
        if (!main.IsVisible) return false;
        if (!_shown.TryGetValue(signature, out var shown)) _shown[signature] = shown = new Shown();
        if (shown.Times >= MaxTimes || DateTime.UtcNow - shown.Closed < Pause) return false;
        shown.Times++;
        ShowAsync(Owner(main), details, signature);
        return true;
    }

    internal static void ResetForTests()
    {
        _shown.Clear();
        _openSignatures.Clear();
        _openDetails = null;
    }

    /// <summary>The window in use (the history of a file, a dialog), which the main one's dialog would open behind.</summary>
    private static Window Owner(Window main) =>
        (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Windows.FirstOrDefault(w => w.IsActive && w.IsVisible) ?? main;

    private static async void ShowAsync(Window owner, string details, string signature)
    {
        var box = new TextBox
        {
            Text = details, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, Height = 220, Width = 620,
            FontFamily = new FontFamily("Consolas, Menlo, DejaVu Sans Mono, monospace"), FontSize = 12, VerticalContentAlignment = VerticalAlignment.Top,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(box, ScrollBarVisibility.Auto);
        var dialog = Dialogs.CreateWindow(AppInfo.Name);
        var copy = new Button { Content = Loc.T("Error.CopyDetails"), MinWidth = 80, HorizontalContentAlignment = HorizontalAlignment.Center };
        copy.Classes.Add("accent");
        copy.Click += async (_, _) =>
        {
            try
            {
                if (dialog.Clipboard is not { } clipboard) return;
                await clipboard.SetTextAsync(box.Text);
                copy.Content = Loc.T("Error.DetailsCopied");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Another program holds the clipboard: the text is selected, to be copied by hand or by another click.
                box.Focus();
                box.SelectAll();
            }
        };
        var close = new Button { Content = Loc.T("Button.Close"), MinWidth = 80, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        close.Click += (_, _) => dialog.Close();
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 12,
            Children =
            {
                new TextBlock { Text = Loc.T("Error.DialogText"), TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left },
                new HyperlinkButton { Content = AppInfo.IssuesUrl, NavigateUri = new Uri(AppInfo.IssuesUrl), Padding = default, Margin = new Thickness(0, -6, 0, 0) },
                box,
                new TextBlock { Text = Loc.T("Error.DialogPrivacy"), TextWrapping = TextWrapping.Wrap, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left, Opacity = 0.75 },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { copy, close } },
            },
        };
        // The focus is in the text, not on a button: the dialog comes while the user types, and a space would press it.
        dialog.Opened += (_, _) => box.Focus();
        _openDetails = box;
        _openSignatures.Clear();
        _openSignatures.Add(signature);
        try { await dialog.ShowDialog(owner); }
        catch (InvalidOperationException ex) { ErrorLog.Write(ex); } // the owner was closed meanwhile
        finally
        {
            _openDetails = null;
            foreach (string s in _openSignatures)
            {
                if (!_shown.TryGetValue(s, out var shown)) _shown[s] = shown = new Shown { Times = 1 };
                shown.Closed = DateTime.UtcNow;
            }
        }
    }
}
