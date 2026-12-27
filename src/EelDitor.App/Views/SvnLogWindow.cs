using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using EelDitor.App.Services;
using EelDitor.Core.Git;
using EelDitor.Core.Svn;

namespace EelDitor.App.Views;

/// <summary>
/// The history of a Subversion working copy: its revisions, and the message and changed files of the selected one. A file's
/// changes open in the main window, as from git's log. Git's log is about branches and local commits, which svn has none of.
/// </summary>
public sealed class SvnLogWindow : Window
{
    private const int Page = 100;
    private readonly MainWindow _main;
    private readonly List<SvnRevision> _loaded = [];
    private readonly ListBox _revisions = new() { Name = "SvnRevisions", Background = Brushes.Transparent, FontSize = 12 };
    private readonly ListBox _files = new() { Name = "SvnFiles", Background = Brushes.Transparent, FontSize = 12 };
    private readonly SelectableTextBlock _message = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(10, 6) };
    private readonly TextBlock _state = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Button _more = new() { Content = Loc.T("Git.LogLoadMore"), FontSize = 12, Padding = new Thickness(12, 3), IsVisible = false };
    private readonly TextBox _path = new() { Name = "SvnPath", Width = 260, FontSize = 12, Watermark = Loc.T("Git.LogPath") };
    private int _version;

    public string Root { get; }

    /// <summary>The revisions listed (tests).</summary>
    internal IReadOnlyList<SvnRevision> Loaded => _loaded;

    /// <param name="path">The file or folder whose history is shown; null or empty: the whole working copy.</param>
    public SvnLogWindow(string root, MainWindow main, string? path = null)
    {
        _path.Text = path;
        Root = root;
        _main = main;
        Title = Loc.T("Svn.LogTitle", Path.GetFileName(Path.TrimEndingDirectorySeparator(root)));
        this.Res(BackgroundProperty, "ChromeBrush");
        Width = 900;
        Height = 600;
        MinWidth = 480;
        MinHeight = 300;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _state.Res(TextBlock.ForegroundProperty, "DimTextBrush");

        _revisions.ItemTemplate = new FuncDataTemplate<SvnRevision?>((r, _) =>
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("70,130,130,*"), Background = Brushes.Transparent };
            if (r is null) return row;
            void Cell(string text, int column, bool dim)
            {
                var t = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0) };
                if (dim) t.Res(TextBlock.ForegroundProperty, "DimTextBrush");
                Grid.SetColumn(t, column);
                row.Children.Add(t);
            }
            Cell("r" + r.Number, 0, true);
            Cell(r.Date.LocalDateTime.ToString("yyyy-MM-dd HH:mm"), 1, true);
            Cell(r.Author, 2, true);
            Cell(r.Subject, 3, false);
            return row;
        });
        _files.ItemTemplate = new FuncDataTemplate<SvnChange?>((c, _) =>
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Background = Brushes.Transparent };
            if (c is null) return row;
            row.Children.Add(new TextBlock { Text = c.Action.ToString(), FontWeight = FontWeight.SemiBold, Width = 14 }
                .Res(TextBlock.ForegroundProperty, c.Action switch { 'A' => "GitAddedBrush", 'D' => "GitDeletedBrush", _ => "GitModifiedBrush" }));
            row.Children.Add(new TextBlock { Text = c.Path + (c.IsDirectory ? "/" : "") });
            if (c.CopiedFrom is { } from) row.Children.Add(new TextBlock { Text = $"← {from} (r{c.CopiedRevision})" }.Res(TextBlock.ForegroundProperty, "DimTextBrush"));
            return row;
        });
        foreach (var list in new[] { _revisions, _files })
            list.Styles.Add(new Avalonia.Styling.Style(x => Avalonia.Styling.Selectors.OfType<ListBoxItem>(x))
            {
                Setters = { new Avalonia.Styling.Setter(PaddingProperty, new Thickness(8, 2)), new Avalonia.Styling.Setter(MinHeightProperty, 22.0) },
            });
        _revisions.SelectionChanged += (_, _) =>
        {
            var r = _revisions.SelectedItem as SvnRevision;
            _message.Text = r?.Message;
            _files.ItemsSource = r?.Changes;
        };
        // A click shows a file's changes, as in git's log.
        _files.SelectionChanged += (_, _) =>
        {
            if (_files.SelectedItem is SvnChange change && _revisions.SelectedItem is SvnRevision r) _main.ShowSvnChangeAsync(Root, r, change).Watch();
        };

        var refresh = new Button { Content = Loc.T("Git.LogRefresh"), FontSize = 12, Padding = new Thickness(12, 3) };
        ToolTip.SetTip(refresh, "F5");
        refresh.Click += (_, _) => LoadAsync(anew: true).Watch();
        _path.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; LoadAsync(anew: true).Watch(); } };
        ToolTip.SetTip(_path, Loc.T("Git.LogPath"));
        _more.Click += (_, _) => LoadAsync(anew: false).Watch();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(8, 6), Children = { refresh, _path, _more, _state } };
        var body = new Grid { RowDefinitions = new RowDefinitions("3*,4,2*"), ColumnDefinitions = new ColumnDefinitions("*,4,*") };
        void Put(Control c, int row, int column, int span = 1)
        {
            Grid.SetRow(c, row);
            Grid.SetColumn(c, column);
            Grid.SetColumnSpan(c, span);
            body.Children.Add(c);
        }
        Put(_revisions, 0, 0, 3);
        Put(new GridSplitter { ResizeDirection = GridResizeDirection.Rows }.Res(BackgroundProperty, "BorderSubtleBrush"), 1, 0, 3);
        Put(new ScrollViewer { Content = _message }, 2, 0);
        Put(new GridSplitter { ResizeDirection = GridResizeDirection.Columns }.Res(BackgroundProperty, "BorderSubtleBrush"), 2, 1);
        Put(_files, 2, 2);
        DockPanel.SetDock(bar, Dock.Top);
        Content = new DockPanel { Children = { bar, new Border { Child = body }.Res(Border.BackgroundProperty, "EditorBrush") } };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.F5) { LoadAsync(anew: true).Watch(); e.Handled = true; }
        };
        Opened += (_, _) => { if (_loaded.Count == 0) LoadAsync(anew: true).Watch(); };
    }

    /// <param name="until">Pages are read until this revision is listed.</param>
    private async Task LoadAsync(bool anew, long? until = null)
    {
        int version = ++_version;
        string? path = _path.Text?.Trim().Replace('\\', '/').Trim('/') is { Length: > 0 } typed ? typed : null;
        _state.Text = Loc.T("Git.LogLoading");
        do
        {
            long? from = anew || _loaded.Count == 0 ? null : _loaded[^1].Number - 1;
            var (page, result) = from is 0 ? ([], default) : await _main.WithSvnLoginAsync(this, login => SvnService.LogAsync(Root, path, Page, from, login), x => x.Result);
            if (version != _version) return;
            if (result.ExitCode != 0)
            {
                if (anew) { _loaded.Clear(); _revisions.ItemsSource = null; _more.IsVisible = false; } // not another path's history
                _state.Text = result.Error.Trim();
                return;
            }
            if (anew) _loaded.Clear();
            anew = false;
            _loaded.AddRange(page);
            _more.IsVisible = page.Count == Page;
        } while (until is { } wanted && _more.IsVisible && _loaded[^1].Number > wanted);
        object? selected = (_revisions.SelectedItem as SvnRevision)?.Number;
        _revisions.ItemsSource = _loaded.ToList();
        _revisions.SelectedItem = _loaded.FirstOrDefault(r => Equals(r.Number, selected)) ?? _loaded.FirstOrDefault();
        _state.Text = _loaded.Count == 0 ? Loc.T("Git.LogEmpty") : "";
    }

    /// <summary>Shows the history of a file or folder; "": of the whole working copy.</summary>
    internal Task ShowPathAsync(string path)
    {
        if ((_path.Text ?? "") == path && _loaded.Count > 0) return Task.CompletedTask;
        _path.Text = path;
        return LoadAsync(anew: true);
    }

    /// <summary>Selects a revision (a click in the blame column).</summary>
    public async Task SelectAsync(long revision)
    {
        if (_path.Text is { Length: > 0 } && _loaded.All(r => r.Number != revision)) await ShowPathAsync(""); // of another file
        if (_loaded.Count == 0 || _loaded[^1].Number > revision) await LoadAsync(anew: _loaded.Count == 0, until: revision);
        if (_loaded.FirstOrDefault(r => r.Number == revision) is not { } found) return;
        _revisions.SelectedItem = found;
        _revisions.ScrollIntoView(found);
    }
}
