using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using EelDitor.App.Services;
using EelDitor.Core.Git;

namespace EelDitor.App.Views;

/// <summary>
/// The git commands started from the editor (stage, unstage, commit, push, pull…) and what git answered, like Git GUI's
/// output window: each command as typed in a shell, its output, and whether it succeeded. It opens by itself for
/// commit, push and pull and when a command fails; the Git tab's "Console" button opens it any time. The text can be
/// selected and copied; web addresses in it (a server's "create a pull request" link) open with Ctrl+click. Its font
/// size is the repository log's (one setting: both show git's text).
/// </summary>
public sealed partial class GitConsoleWindow : Window
{
    private readonly IReadOnlyList<GitService.Command> _commands;
    private readonly Func<GitService.Command, string?> _note;
    private readonly AppSettings? _settings;
    private readonly Action<string>? _openLink;
    private double _textSize;
    private readonly SelectableTextBlock _text = new()
    {
        FontFamily = new FontFamily("Consolas, Menlo, DejaVu Sans Mono, monospace"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(10, 8),
    };
    private readonly ScrollViewer _scroll;
    private readonly Button _smaller = new() { Content = "A−", FontSize = 12, Padding = new Thickness(10, 3) };
    private readonly Button _larger = new() { Content = "A+", FontSize = 12, Padding = new Thickness(10, 3) };

    /// <summary>The web addresses in the text: where they are (as the text block counts) and what they say.</summary>
    private readonly List<(int Start, int Length, string Url)> _links = [];

    [GeneratedRegex(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    /// <param name="commands">The commands of this session, oldest first (the list grows; call <see cref="Refresh"/>).</param>
    /// <param name="note">An explanation to add under a command's output (e.g. why a pull did nothing), or null.</param>
    /// <param name="clear">Empties the list.</param>
    /// <param name="settings">Where the font size is kept (shared with the repository log); null: not kept.</param>
    /// <param name="openLink">Opens a web address (Ctrl+click on it).</param>
    public GitConsoleWindow(IReadOnlyList<GitService.Command> commands, Func<GitService.Command, string?> note, Action clear,
        AppSettings? settings = null, Action<string>? openLink = null)
    {
        _commands = commands;
        _note = note;
        _settings = settings;
        _openLink = openLink;
        _textSize = Math.Clamp(settings?.GitLogFontSize ?? GitLogWindow.DefaultTextSize, GitLogWindow.MinTextSize, GitLogWindow.MaxTextSize);
        _text.FontSize = _textSize;
        Title = Loc.T("Git.ConsoleTitle");
        this.Res(BackgroundProperty, "ChromeBrush");
        Width = 760;
        Height = 420;
        MinWidth = 360;
        MinHeight = 200;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _scroll = new ScrollViewer { Content = _text, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        var textBorder = new Border { Child = _scroll, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Margin = new Thickness(10, 10, 10, 6) }
            .Res(Border.BorderBrushProperty, "BorderSubtleBrush").Res(Border.BackgroundProperty, "EditorBrush");
        var clearButton = new Button { Content = Loc.T("Git.ConsoleClear"), FontSize = 12, Padding = new Thickness(14, 3) };
        clearButton.Click += (_, _) => { clear(); Refresh(); };
        var close = new Button { Content = Loc.T("Button.Close"), FontSize = 12, Padding = new Thickness(14, 3) };
        close.Click += (_, _) => Close();
        _smaller.Click += (_, _) => SetTextSize(_textSize - 1);
        _larger.Click += (_, _) => SetTextSize(_textSize + 1);
        ToolTip.SetTip(_smaller, Loc.T("Git.ConsoleFontSmaller"));
        ToolTip.SetTip(_larger, Loc.T("Git.ConsoleFontLarger"));
        var size = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(10, 0, 10, 10), Children = { _smaller, _larger } };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(10, 0, 10, 10), Children = { clearButton, close } };
        var bottom = new DockPanel();
        DockPanel.SetDock(size, Dock.Left);
        bottom.Children.Add(size);
        bottom.Children.Add(buttons);
        var dock = new DockPanel();
        DockPanel.SetDock(bottom, Dock.Bottom);
        dock.Children.Add(bottom);
        dock.Children.Add(textBorder);
        Content = dock;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.OemPlus or Key.Add) { SetTextSize(_textSize + 1); e.Handled = true; }
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.OemMinus or Key.Subtract) { SetTextSize(_textSize - 1); e.Handled = true; }
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.D0 or Key.NumPad0) { SetTextSize(GitLogWindow.DefaultTextSize); e.Handled = true; }
        };
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0) return;
            SetTextSize(_textSize + Math.Sign(e.Delta.Y));
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _text.AddHandler(PointerReleasedEvent, OnReleased, Avalonia.Interactivity.RoutingStrategies.Tunnel | Avalonia.Interactivity.RoutingStrategies.Bubble, handledEventsToo: true);
        _text.PointerMoved += (_, e) => UpdateCursor(e.GetPosition(_text), e.KeyModifiers);
        Refresh();
    }

    /// <summary>The text shown (tests).</summary>
    internal string Text => _text.Inlines?.Text ?? "";

    /// <summary>The web addresses that open with Ctrl+click (tests).</summary>
    internal IReadOnlyList<string> Links => _links.Select(l => l.Url).ToList();

    internal double TextSize => _textSize;

    /// <summary>The text's size (kept in the settings with the repository log's).</summary>
    internal void SetTextSize(double size)
    {
        size = Math.Clamp(Math.Round(size * 2) / 2, GitLogWindow.MinTextSize, GitLogWindow.MaxTextSize);
        if (size == _textSize) return;
        _text.FontSize = _textSize = size;
        if (_settings is { } settings)
        {
            settings.GitLogFontSize = size;
            SettingsStore.Save(settings);
        }
    }

    /// <summary>Shows the commands again (one was added or has finished) and scrolls to the end.</summary>
    public void Refresh()
    {
        var inlines = new InlineCollection();
        if (_commands.Count == 0)
            inlines.Add(new Run(Loc.T("Git.ConsoleEmpty")).Res(TextElement.ForegroundProperty, "DimTextBrush"));
        foreach (var c in _commands)
        {
            if (inlines.Count > 0) inlines.Add(new LineBreak());
            inlines.Add(new Run($"{c.Started:HH:mm:ss}  ").Res(TextElement.ForegroundProperty, "DimTextBrush"));
            inlines.Add(new Run("$ " + c.CommandLine) { FontWeight = FontWeight.SemiBold }.Res(TextElement.ForegroundProperty, "AccentTextBrush"));
            inlines.Add(new LineBreak());
            if (c.Result is not { } r)
            {
                inlines.Add(new Run(Loc.T("Git.ConsoleRunning")).Res(TextElement.ForegroundProperty, "DimTextBrush"));
                inlines.Add(new LineBreak());
                continue;
            }
            string output = (Encoding.UTF8.GetString(r.Output) + r.Error).Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
            if (output.Length > 0)
            {
                AddWithLinks(inlines, output);
                inlines.Add(new LineBreak());
            }
            if (r.ExitCode == 0)
                inlines.Add(new Run("✔ " + Loc.T("Git.ConsoleDone")).Res(TextElement.ForegroundProperty, "GitAddedBrush"));
            else
                inlines.Add(new Run("✖ " + Loc.T("Git.ConsoleFailed", r.ExitCode)) { FontWeight = FontWeight.SemiBold }.Res(TextElement.ForegroundProperty, "GitDeletedBrush"));
            inlines.Add(new LineBreak());
            if (_note(c) is { Length: > 0 } note)
            {
                inlines.Add(new Run(note).Res(TextElement.ForegroundProperty, "WarningTextBrush"));
                inlines.Add(new LineBreak());
            }
        }
        _text.Inlines = inlines;
        // Where the addresses are, as the text block counts its text (a line break may count as two characters).
        _links.Clear();
        foreach (Match m in UrlPattern().Matches(Text))
        {
            string url = TrimUrl(m.Value);
            _links.Add((m.Index, url.Length, url));
        }
        Avalonia.Threading.Dispatcher.UIThread.Post(() => _scroll.ScrollToEnd(), Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>The output, its web addresses underlined.</summary>
    private static void AddWithLinks(InlineCollection inlines, string output)
    {
        int at = 0;
        foreach (Match m in UrlPattern().Matches(output))
        {
            string url = TrimUrl(m.Value);
            if (m.Index > at) inlines.Add(new Run(output[at..m.Index]));
            inlines.Add(new Run(url) { TextDecorations = TextDecorations.Underline }.Res(TextElement.ForegroundProperty, "AccentTextBrush"));
            at = m.Index + url.Length;
        }
        if (at < output.Length) inlines.Add(new Run(output[at..]));
    }

    /// <summary>An address without the punctuation after it in a sentence ("see https://x.org/a.").</summary>
    private static string TrimUrl(string url) => url.TrimEnd('.', ',', ';', ':', ')', ']', '!', '?');

    /// <summary>The address at a point of the text, or null.</summary>
    internal string? LinkAt(Point point)
    {
        // The rectangles of each address's text: HitTestPoint's nearest position would also catch a click past a line's end.
        if (_links.Count == 0) return null;
        var layout = _text.TextLayout;
        foreach (var (start, length, url) in _links)
            foreach (var rect in layout.HitTestTextRange(start, length))
                if (rect.Inflate(1).Contains(point)) return url;
        return null;
    }

    /// <summary>Ctrl+click opens the address under the pointer (a plain click selects, as in the editor).</summary>
    internal bool OpenLinkAt(Point point, KeyModifiers modifiers)
    {
        if (!modifiers.HasFlag(KeyModifiers.Control) || LinkAt(point) is not { } url) return false;
        _openLink?.Invoke(url);
        return true;
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Left && OpenLinkAt(e.GetPosition(_text), e.KeyModifiers)) e.Handled = true;
    }

    private void UpdateCursor(Point point, KeyModifiers modifiers)
    {
        string? url = LinkAt(point);
        _text.Cursor = url is not null && modifiers.HasFlag(KeyModifiers.Control) ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        ToolTip.SetTip(_text, url is null ? null : Loc.T("Git.ConsoleLinkTip", url));
    }
}
