using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using EelDitor.App.Services;
using EelDitor.Core.Git;

namespace EelDitor.App.Views;

/// <summary>The history of the file shown, in the bottom panel: the table and the commands of the repository log.</summary>
public sealed class HistoryPanel : DockPanel
{
    private readonly ListBox _list = LogTable.TableList();
    private readonly Decorator _tableHost = new();
    private readonly IReadOnlyList<GitCommit>? _commits;
    private readonly AppSettings _settings;
    private readonly FontFamily _font;
    private readonly bool _svn;
    private bool _commitDate;
    private double _size;

    /// <param name="commits">Null while they are being read.</param>
    /// <param name="settings">The log's font size and choice of date; both are common to the log and the history.</param>
    /// <param name="svn">Revisions of svn: one date, and no number of changed lines.</param>
    internal HistoryPanel(string name, IReadOnlyList<GitCommit>? commits, AppSettings settings, FontFamily font, bool svn = false)
    {
        (_commits, _settings, _font, _svn) = (commits, settings, font, svn);
        _commitDate = settings.GitLogCommitDate && !svn;
        _size = Math.Clamp(settings.GitLogFontSize, GitLogWindow.MinTextSize, GitLogWindow.MaxTextSize);
        var header = new DockPanel { Height = 26 }.Res(BackgroundProperty, "ChromeBrush");
        var close = new Button { Content = Glyph.Of("GlyphClose"), Padding = new Thickness(8, 0), Background = Brushes.Transparent };
        close.Click += (_, _) => CloseRequested?.Invoke();
        SetDock(close, Dock.Right);
        header.Children.Add(close);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        Button Command(object content, Action action)
        {
            var b = new Button { Content = content, FontSize = 12, Padding = new Thickness(8, 1), Background = Brushes.Transparent, Classes = { "panel" } };
            b.Click += (_, _) => action();
            buttons.Children.Add(b);
            return b;
        }
        var menu = new ContextMenu();
        var ofCommit = new List<Control>();
        MenuItem Both(string key, Action action)
        {
            var button = Command(Loc.T(key), action);
            var item = new MenuItem { Header = Loc.T(key) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            button.IsEnabled = item.IsEnabled = commits is { Count: > 0 };
            ofCommit.AddRange([button, item]);
            return item;
        }
        MenuItem OfCommit(string key, Action<GitCommit> action) => Both(key, () => { if (_list.SelectedItem is GitCommit c) action(c); });
        OfCommit("Git.LogShowChanges", c => CompareCommit?.Invoke(c)).AsDefault();
        OfCommit("Git.LogOpenVersion", c => OpenRevision?.Invoke(c));
        OfCommit("Git.LogCompareWorking", c => CompareWithCurrent?.Invoke(c));
        // Without a chosen commit there is nothing for these to act on (user's report: they looked ready, and did nothing).
        var needSelection = ofCommit.ToList();
        void Enable() { foreach (var c in needSelection) c.IsEnabled = _list.SelectedItem is GitCommit; }
        _list.SelectionChanged += (_, _) => Enable();
        Enable();
        // The whole log needs none.
        Both("History.FullLog", () => LogRequested?.Invoke(_list.SelectedItem as GitCommit));
        if (commits is { Count: > 0 })
        {
            ToolTip.SetTip(Command("A−", () => Zoom(-1)), Loc.T("Git.LogFontSmaller"));
            ToolTip.SetTip(Command("A+", () => Zoom(1)), Loc.T("Git.LogFontLarger"));
        }
        SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        header.Children.Add(new TextBlock
        {
            Text = Loc.T("History.Title", name, commits?.Count.ToString() ?? "…"),
            FontWeight = FontWeight.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        SetDock(header, Dock.Top);
        Children.Add(header);

        if (commits is not { Count: > 0 })
        {
            Children.Add(new TextBlock { Text = Loc.T(commits is null ? "Git.LogLoading" : "History.Empty"), Margin = new Thickness(10) }
                .Res(TextBlock.ForegroundProperty, "DimTextBrush"));
            return;
        }
        _list.Background = Brushes.Transparent;
        _list.ItemsSource = commits;
        _list.DoubleTapped += (_, _) => { if (_list.SelectedItem is GitCommit c) CompareCommit?.Invoke(c); };
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter && _list.SelectedItem is GitCommit c) { CompareCommit?.Invoke(c); e.Handled = true; } };
        // The menu is of the window's font, not the list's.
        menu[!TemplatedControl.FontFamilyProperty] = close[!TemplatedControl.FontFamilyProperty];
        menu.FontSize = 12;
        _list.ContextMenu = menu;
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!Shortcuts.HasCommand(e.KeyModifiers) || e.Delta.Y == 0) return;
            Zoom(Math.Sign(e.Delta.Y));
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        Children.Add(_tableHost);
        BuildTable();
    }

    /// <summary>The header and the rows, for the font size: the columns are as wide as their text.</summary>
    private void BuildTable()
    {
        if (_tableHost.Child is Panel old) old.Children.Clear(); // the list goes to the new one
        string columns = LogTable.CommitColumns(_font, _size, withSize: !_svn);
        var names = LogTable.Header(columns, LogTable.CommitHeaders(_svn ? Loc.T("Git.LogDate") : LogTable.DateHeader(_commitDate), withSize: !_svn));
        if (!_svn)
        {
            var date = (TextBlock)names.Children[1];
            LogTable.MakeDateSwitch(date, () =>
            {
                _settings.GitLogCommitDate = _commitDate = !_commitDate;
                SettingsStore.Save(_settings);
                date.Text = LogTable.DateHeader(_commitDate);
                object? selected = _list.SelectedItem;
                _list.ItemsSource = _commits?.ToList();
                _list.SelectedItem = selected;
            });
        }
        _list.ItemTemplate = new FuncDataTemplate<GitCommit?>((c, _) => c is null ? null // a container taken back while the list scrolls
            : LogTable.Row(columns, LogTable.CommitCells(c, _commitDate, _size, withSize: !_svn)));
        var table = LogTable.Section(_list, LogTable.Status(), names);
        Avalonia.Controls.Documents.TextElement.SetFontFamily(table, _font);
        Avalonia.Controls.Documents.TextElement.SetFontSize(table, _size);
        _tableHost.Child = table;
    }

    /// <summary>A step larger or smaller; 0: the default size. As in the log, whose size it is too.</summary>
    internal void Zoom(int step)
    {
        if (_commits is not { Count: > 0 }) return;
        if (SetTextSize(step == 0 ? GitLogWindow.DefaultTextSize : _size + step)) TextSizeChanged?.Invoke(_size);
    }

    /// <summary>False: it is that size already.</summary>
    internal bool SetTextSize(double size)
    {
        size = Math.Clamp(size, GitLogWindow.MinTextSize, GitLogWindow.MaxTextSize);
        if (size == _size) return false;
        _size = size;
        bool focused = _list.IsKeyboardFocusWithin;
        if (_commits is { Count: > 0 }) BuildTable();
        if (focused) _list.Focus();
        return true;
    }

    internal double TextSize => _size;

    /// <summary>The commits listed (tests).</summary>
    internal ListBox List => _list;

    public event Action? CloseRequested;
    public event Action<double>? TextSizeChanged;
    public event Action<GitCommit>? CompareCommit;
    public event Action<GitCommit>? CompareWithCurrent;
    public event Action<GitCommit>? OpenRevision;

    /// <summary>The file in the repository log, with the chosen commit (if any) selected: its message and other files.</summary>
    public event Action<GitCommit?>? LogRequested;
}
