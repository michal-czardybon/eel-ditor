using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using EelDitor.App.Services;
using EelDitor.Core.Files;

namespace EelDitor.App.Views;

/// <summary>
/// What to compare: two files or two folders, each with its dates (which one is newer is what the user wants to know before
/// choosing the sides), a button that swaps them, the last compared pairs, and how to compare.
/// </summary>
internal sealed class CompareDialog
{
    private const int MaxRecent = 10;

    private sealed class Side
    {
        public required TextBox Box { get; init; }
        public required TextBlock Dates { get; init; }
        public required TextBlock Newer { get; init; }
        /// <summary>When it was last changed: the file, or the newest file in the folder; null while not known.</summary>
        public DateTime? Changed { get; set; }
        public CancellationTokenSource? Reading { get; set; }
        public string Path => Normal(Box.Text);
    }

    private readonly bool _folders;
    private readonly AppSettings _settings;
    private readonly Window _window;
    private readonly Side _left, _right;
    private readonly TextBlock _problem = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _ok = new() { MinWidth = 80, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
    private readonly CheckBox _skipIgnored = new() { Name = "CompareSkipIgnored", Content = Loc.T("Compare.SkipIgnored") };
    private readonly CheckBox _skipBinary = new() { Name = "CompareSkipBinary", Content = Loc.T("Compare.SkipBinary") };
    private readonly CheckBox _ignoreWhitespace = new() { Name = "CompareIgnoreWhitespace", Content = Loc.T("Diff.IgnoreWhitespace") };
    private bool _accepted;

    private CompareDialog(bool folders, string? left, string? right, AppSettings settings)
    {
        _folders = folders;
        _settings = settings;
        _window = Dialogs.CreateWindow(Loc.T(folders ? "Mode.CompareFolders" : "Mode.CompareFiles"));
        _left = NewSide("CompareLeft", left);
        _right = NewSide("CompareRight", right);

        var swap = new Button { Name = "CompareSwap", Content = Loc.T("Compare.Swap") };
        swap.Click += (_, _) => (_left.Box.Text, _right.Box.Text) = (_right.Box.Text, _left.Box.Text);
        var recent = new Button { Content = Loc.T("Compare.Recent") + " ▾", IsEnabled = Recent.Count > 0 };
        recent.Click += (_, _) => RecentMenu().ShowAt(recent);

        _skipIgnored.IsChecked = settings.CompareSkipIgnored;
        _skipBinary.IsChecked = settings.CompareSkipBinary;
        _ignoreWhitespace.IsChecked = settings.CompareIgnoreWhitespace;
        ToolTip.SetTip(_skipIgnored, Loc.T("Compare.SkipIgnoredTip"));
        ToolTip.SetTip(_ignoreWhitespace, Loc.T("Diff.IgnoreWhitespaceTip"));
        // Which folder is newer is said of the files that will be compared.
        _skipIgnored.IsCheckedChanged += (_, _) => { ReadDates(_left); ReadDates(_right); };

        _ok.Content = Loc.T("Compare.Run");
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { _accepted = true; _window.Close(); };
        var cancel = new Button { Content = Loc.T("Button.Cancel"), MinWidth = 80, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        cancel.Click += (_, _) => _window.Close();

        var panel = new StackPanel { Margin = new Thickness(20), Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = Loc.T(folders ? "Compare.LeftFolder" : "Compare.LeftFile") });
        AddSide(panel, _left);
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6), Children = { swap, recent } });
        panel.Children.Add(new TextBlock { Text = Loc.T(folders ? "Compare.RightFolder" : "Compare.RightFile") });
        AddSide(panel, _right);
        panel.Children.Add(new StackPanel { Margin = new Thickness(0, 8, 0, 0), Children = { _ignoreWhitespace } });
        if (folders) ((StackPanel)panel.Children[^1]).Children.InsertRange(0, [_skipIgnored, _skipBinary]);
        panel.Children.Add(_problem);
        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0),
            Children = { _ok, cancel },
        });
        _window.Content = panel;
        _window.Opened += (_, _) => { if (_left.Path.Length == 0) _left.Box.Focus(); else if (_right.Path.Length == 0) _right.Box.Focus(); else _ok.Focus(); };
        _window.Closed += (_, _) => { _left.Reading?.Cancel(); _right.Reading?.Cancel(); };
        Check();
    }

    /// <summary>Asks; the options go into the settings. Null: cancelled.</summary>
    public static async Task<(string Left, string Right)?> AskAsync(Window owner, bool folders, string? left, string? right, AppSettings settings)
    {
        var dialog = new CompareDialog(folders, left, right, settings);
        await dialog._window.ShowDialog(owner);
        if (!dialog._accepted) return null;
        var pair = (dialog._left.Path, dialog._right.Path);
        settings.CompareIgnoreWhitespace = dialog._ignoreWhitespace.IsChecked == true;
        if (folders)
        {
            settings.CompareSkipIgnored = dialog._skipIgnored.IsChecked == true;
            settings.CompareSkipBinary = dialog._skipBinary.IsChecked == true;
        }
        var recent = dialog.Recent;
        string entry = pair.Item1 + "\n" + pair.Item2;
        recent.RemoveAll(r => FolderFiles.PathComparer.Equals(r, entry));
        recent.Insert(0, entry);
        if (recent.Count > MaxRecent) recent.RemoveRange(MaxRecent, recent.Count - MaxRecent);
        return pair;
    }

    /// <summary>Why the two cannot be compared (a language key), or null.</summary>
    public static string? ProblemWith(bool folders, string left, string right) =>
        left.Length == 0 || right.Length == 0 ? ""
        : folders ? !Directory.Exists(left) || !Directory.Exists(right) ? "Compare.NoFolder" : FolderFiles.PathComparer.Equals(left, right) ? "Compare.SameFolder" : null
        : !File.Exists(left) || !File.Exists(right) ? "Compare.NoFile" : FolderFiles.PathComparer.Equals(left, right) ? "Compare.SameFile" : null;

    /// <summary>A path as typed or pasted (in quotes from Explorer's "Copy as path"), full; empty when it is none.</summary>
    public static string Normal(string? typed)
    {
        typed = typed?.Trim().Trim('"') ?? "";
        if (typed.Length == 0 || !Path.IsPathFullyQualified(typed)) return "";
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(typed)); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return ""; }
    }

    private List<string> Recent => _folders ? _settings.RecentFolderPairs : _settings.RecentFilePairs;

    private MenuFlyout RecentMenu()
    {
        var menu = new MenuFlyout();
        foreach (var pair in Recent.Select(r => r.Split('\n')).Where(p => p.Length == 2))
        {
            var item = new MenuItem { Header = new TextBlock { Text = $"{pair[0]}  ↔  {pair[1]}" } }; // a TextBlock: "_" is no access key
            item.Click += (_, _) => (_left.Box.Text, _right.Box.Text) = (pair[0], pair[1]);
            menu.Items.Add(item);
        }
        return menu;
    }

    private Side NewSide(string name, string? path)
    {
        var side = new Side
        {
            Box = new TextBox { Name = name, Text = path ?? "" },
            Dates = new TextBlock { Name = name + "Dates", FontSize = 12, Text = " " }.Res(TextBlock.ForegroundProperty, "DimTextBrush"),
            Newer = new TextBlock { Name = name + "Newer", FontSize = 12, FontWeight = FontWeight.SemiBold, Text = Loc.T("Compare.Newer"), IsVisible = false }.Res(TextBlock.ForegroundProperty, "AccentTextBrush"),
        };
        // The end of a long path is what tells two copies apart; while it is typed in, the caret is the user's.
        void ShowEnd() { if (!side.Box.IsFocused) side.Box.CaretIndex = side.Box.Text?.Length ?? 0; }
        side.Box.TextChanged += (_, _) => { ShowEnd(); Check(); ReadDates(side); };
        side.Box.Loaded += (_, _) => ShowEnd();
        return side;
    }

    private void AddSide(StackPanel panel, Side side)
    {
        var browse = new Button { Content = "…", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(browse, Loc.T(_folders ? "Git.CloneBrowse" : "Compare.BrowseFile"));
        browse.Click += async (_, _) =>
        {
            var storage = _window.StorageProvider;
            string near = side.Path.Length > 0 ? side.Path : (side == _left ? _right : _left).Path;
            var start = Path.GetDirectoryName(near) is { Length: > 0 } folder ? await storage.TryGetFolderFromPathAsync(folder) : null;
            string? picked = _folders
                ? (await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false, SuggestedStartLocation = start })).FirstOrDefault()?.TryGetLocalPath()
                : (await storage.OpenFilePickerAsync(new FilePickerOpenOptions { AllowMultiple = false, SuggestedStartLocation = start })).FirstOrDefault()?.TryGetLocalPath();
            if (picked is not null) side.Box.Text = picked;
        };
        DockPanel.SetDock(browse, Dock.Right);
        panel.Children.Add(new DockPanel { Width = 560, Children = { browse, side.Box } });
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { side.Dates, side.Newer } });
        ReadDates(side);
    }

    private void Check()
    {
        if (_left is null || _right is null) return; // the first side is being made
        string? problem = ProblemWith(_folders, _left.Path, _right.Path);
        _ok.IsEnabled = problem is null;
        // Nothing is wrong yet with a box that is still empty.
        _problem.Text = problem is { Length: > 0 } ? Loc.T(problem) : " ";
    }

    private void ReadDates(Side side)
    {
        side.Reading?.Cancel();
        var reading = side.Reading = new CancellationTokenSource();
        side.Changed = null;
        ShowNewer();
        ReadDatesAsync(side, side.Path, reading.Token).Watch();
    }

    private async Task ReadDatesAsync(Side side, string path, CancellationToken ct)
    {
        side.Dates.Text = " ";
        if (path.Length == 0) return;
        try
        {
            await Task.Delay(200, ct); // while a path is typed
            if (!(_folders ? Directory.Exists(path) : File.Exists(path))) return;
            string created = (_folders ? Directory.GetCreationTime(path) : File.GetCreationTime(path)).ToString("g");
            DateTime? changed;
            if (_folders)
            {
                side.Dates.Text = Loc.T("Compare.FolderDates", created, "…");
                bool skipIgnored = _skipIgnored.IsChecked == true;
                changed = await FolderComparison.NewestFileAsync(path, skipIgnored, ct);
            }
            else changed = File.GetLastWriteTime(path);
            if (ct.IsCancellationRequested) return;
            side.Changed = changed;
            side.Dates.Text = _folders ? Loc.T("Compare.FolderDates", created, changed?.ToString("g") ?? "—")
                : Loc.T("Compare.FileDates", created, changed!.Value.ToString("g"), new FileInfo(path).Length.ToString("N0"));
            ShowNewer();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { side.Dates.Text = ex.Message; }
    }

    private void ShowNewer()
    {
        if (_left is null || _right is null) return;
        _left.Newer.IsVisible = _left.Changed > _right.Changed;
        _right.Newer.IsVisible = _right.Changed > _left.Changed;
    }
}
