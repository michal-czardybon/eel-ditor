using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using EelDitor.App.Services;
using EelDitor.Core.Git;

namespace EelDitor.App.Views;

/// <summary>
/// The repository's commits (TortoiseGit-like log): the selected commit's whole message and details, its files, and
/// for a file the changes, that version or a comparison with the working copy (double click: the changes). Two
/// selected commits (Ctrl+click) list the files that differ between them. "Load more" goes further back.
/// </summary>
internal sealed class GitLogWindow : Window
{
    private const string CommitColumns = "92,145,170,*";
    private const string FileColumns = "120,*";
    private const int Page = 100;
    private readonly MainWindow? _main;
    private readonly ListBox _commits = TableList();
    private readonly ListBox _files = TableList();
    private readonly SelectableTextBlock _details = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 8), FontSize = 12.5 };
    private readonly TextBlock _commitStatus = Status();
    private readonly TextBlock _fileStatus = Status();
    private readonly Button _loadMore = new() { Content = Loc.T("Git.LogLoadMore"), Margin = new Thickness(0, 4, 0, 0), IsVisible = false };
    private readonly List<GitCommit> _loaded = [];
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _fileRequest;
    private bool _closed;

    public GitLogWindow(string root, MainWindow? main = null)
    {
        Root = root;
        _main = main;
        Title = Loc.T("Git.LogTitle", root);
        Width = 1050;
        Height = 680;
        MinWidth = 560;
        MinHeight = 320;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Res(BackgroundProperty, "ChromeBrush");

        _commits.SelectionMode = SelectionMode.Multiple;
        _commits.ItemTemplate = new FuncDataTemplate<GitCommit?>((commit, _) => commit is null ? null
            : Row(CommitColumns, false, commit.ShortHash, commit.Date.LocalDateTime.ToString("yyyy-MM-dd HH:mm"), commit.Author, commit.Subject));
        _files.ItemTemplate = new FuncDataTemplate<GitCommitFile?>((file, _) => file is null ? null
            : Row(FileColumns, false, FileStatus(file.Status),
                file.OriginalPath is { } original ? $"{original} → {file.Path}" : file.Path));
        ToolTip.SetTip(_commits, Loc.T("Git.LogCompareTip"));

        var top = Section(_commits, _commitStatus, Row(CommitColumns, true,
            Loc.T("Git.LogHash"), Loc.T("Panel.ByDate"), Loc.T("Git.LogAuthor"), Loc.T("Git.LogSubject")));
        DockPanel.SetDock(_loadMore, Dock.Bottom);
        top.Children.Insert(0, _loadMore);
        var files = Section(_files, _fileStatus, Row(FileColumns, true, Loc.T("Git.LogChange"), Loc.T("Git.LogFile")));
        var details = new Border { Child = new ScrollViewer { Content = _details } }.Res(BackgroundProperty, "EditorBrush");
        var bottom = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,5,2*") };
        var columnSplitter = new GridSplitter { ResizeDirection = GridResizeDirection.Columns }.Res(BackgroundProperty, "BorderSubtleBrush");
        Grid.SetColumn(columnSplitter, 1);
        Grid.SetColumn(details, 2);
        bottom.Children.Add(files);
        bottom.Children.Add(columnSplitter);
        bottom.Children.Add(details);

        var splitter = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, HorizontalAlignment = HorizontalAlignment.Stretch }
            .Res(BackgroundProperty, "BorderSubtleBrush");
        Grid.SetRow(splitter, 1);
        Grid.SetRow(bottom, 2);
        Content = new Grid { RowDefinitions = new RowDefinitions("3*,5,3*"), Margin = new Thickness(8), Children = { top, splitter, bottom } };

        _files.ContextMenu = FileMenu();
        _files.DoubleTapped += (_, _) => { if (SelectedFile is { } f) _ = ShowChangesAsync(f); };
        _files.KeyDown += (_, e) => { if (e.Key == Key.Enter && SelectedFile is { } f) { _ = ShowChangesAsync(f); e.Handled = true; } };
        _commits.SelectionChanged += async (_, _) => await LoadSelectionAsync(root);
        _loadMore.Click += async (_, _) => await LoadCommitsAsync(root, more: true);
        Opened += async (_, _) => await LoadCommitsAsync(root, more: false);
        Closed += (_, _) =>
        {
            _closed = true;
            _fileRequest?.Cancel();
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Close(); e.Handled = true; } };
    }

    public string Root { get; }

    /// <summary>The commit to select once the log is loaded (from Blame), or null.</summary>
    private string? _pendingSelection;

    internal IReadOnlyList<GitCommit> Commits => _loaded;
    internal ListBox CommitList => _commits;
    internal ListBox FileList => _files;
    internal string? ShownDetails => _details.Text;

    private GitCommitFile? SelectedFile => _files.SelectedItem as GitCommitFile;

    /// <summary>The selected commits, the older first (the list is newest first).</summary>
    private List<GitCommit> SelectedCommits() =>
        _commits.SelectedItems?.OfType<GitCommit>().OrderByDescending(c => _loaded.IndexOf(c)).ToList() ?? [];

    private ContextMenu FileMenu()
    {
        MenuItem Item(string key, Func<GitCommitFile, Task> action)
        {
            var item = new MenuItem { Header = Loc.T(key) };
            item.Click += (_, _) => { if (SelectedFile is { } f) _ = action(f); };
            return item;
        }
        var open = Item("Git.LogOpenVersion", OpenVersionAsync);
        var working = Item("Git.LogCompareWorking", CompareWithWorkingAsync);
        var menu = new ContextMenu { Items = { Item("Git.LogShowChanges", ShowChangesAsync), open, working } };
        // With two commits selected the file is a difference between them: its versions are not of one commit.
        menu.Opening += (_, _) => open.IsEnabled = working.IsEnabled = SelectedCommits().Count == 1 && SelectedFile is { Status: not ['D', ..] };
        return menu;
    }

    private Task ShowChangesAsync(GitCommitFile file)
    {
        var commits = SelectedCommits();
        if (_main is null || commits.Count == 0) return Task.CompletedTask;
        return commits.Count == 1 ? _main.ShowCommitFileChangesAsync(Root, null, commits[0], file)
            : _main.ShowCommitFileChangesAsync(Root, commits[0].Hash, commits[^1], file);
    }

    private Task OpenVersionAsync(GitCommitFile file) =>
        _main is not null && SelectedCommits() is [var commit] ? _main.OpenFileVersionAsync(Root, commit, file.Path) : Task.CompletedTask;

    private Task CompareWithWorkingAsync(GitCommitFile file) =>
        _main is not null && SelectedCommits() is [var commit] ? _main.CompareWithWorkingCopyAsync(Root, commit, file) : Task.CompletedTask;

    /// <summary>Selects a commit (Blame asks for one); further commits are loaded until it is found.</summary>
    internal async Task SelectCommitAsync(string hash)
    {
        _pendingSelection = hash;
        for (int pages = 0; pages < 50 && !_closed; pages++)
        {
            if (_loaded.FirstOrDefault(c => c.Hash == hash) is { } found)
            {
                _commits.SelectedItems?.Clear();
                _commits.SelectedItem = found;
                _commits.ScrollIntoView(found);
                _pendingSelection = null;
                return;
            }
            if (!_loadMore.IsVisible && _loaded.Count > 0) return;
            if (!await LoadCommitsAsync(Root, more: _loaded.Count > 0)) return;
        }
    }

    /// <summary>A page of commits; false when nothing more could be loaded.</summary>
    private async Task<bool> LoadCommitsAsync(string root, bool more)
    {
        if (!more && _loaded.Count > 0) return true; // already loaded (SelectCommitAsync before Opened)
        SetStatus(_commitStatus, Loc.T("Git.LogLoading"));
        _loadMore.IsEnabled = false;
        try
        {
            var commits = await GitService.LogAsync(root, max: Page, ct: _lifetime.Token, skip: _loaded.Count);
            if (_closed) return false;
            _loaded.AddRange(commits.Where(c => !_loaded.Any(l => l.Hash == c.Hash)));
            _commits.ItemsSource = _loaded.ToList();
            _loadMore.IsVisible = commits.Count == Page;
            SetStatus(_commitStatus, _loaded.Count == 0 ? Loc.T("Git.LogEmpty") : null);
            if (!more && _loaded.Count > 0 && _pendingSelection is null) _commits.SelectedIndex = 0;
            return commits.Count > 0;
        }
        catch (OperationCanceledException) { return false; }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            if (!_closed) SetStatus(_commitStatus, ex.Message);
            return false;
        }
        finally { _loadMore.IsEnabled = true; }
    }

    /// <summary>The files and details of the selected commit, or the files that differ between two selected commits.</summary>
    private async Task LoadSelectionAsync(string root)
    {
        if (_closed) return;
        _fileRequest?.Cancel();
        _files.ItemsSource = null;
        var selected = SelectedCommits();
        if (selected.Count == 0)
        {
            SetStatus(_fileStatus, null);
            _details.Text = "";
            return;
        }

        using var request = new CancellationTokenSource();
        _fileRequest = request;
        SetStatus(_fileStatus, Loc.T("Git.LogLoading"));
        try
        {
            IReadOnlyList<GitCommitFile>? files;
            if (selected.Count == 1)
            {
                var commit = selected[0];
                files = await GitService.CommitFilesAsync(root, commit.Hash, request.Token);
                var details = await GitService.CommitDetailsAsync(root, commit.Hash, request.Token);
                if (request.IsCancellationRequested) return;
                _details.Text = details is null ? commit.Subject : DetailsText(details);
            }
            else
            {
                var (older, newer) = (selected[0], selected[^1]);
                files = await GitService.DiffFilesAsync(root, older.Hash, newer.Hash, request.Token);
                if (request.IsCancellationRequested) return;
                _details.Text = Loc.T("Git.LogComparing", older.ShortHash, older.Subject, newer.ShortHash, newer.Subject)
                    + (selected.Count > 2 ? "\n\n" + Loc.T("Git.LogComparingEnds") : "");
            }
            _files.ItemsSource = files;
            SetStatus(_fileStatus, files is null ? Loc.T("Git.LogFilesFailed")
                : files.Count == 0 ? Loc.T("Git.LogNoFiles") : null);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is Win32Exception or IOException)
        {
            if (!request.IsCancellationRequested) SetStatus(_fileStatus, ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_fileRequest, request)) _fileRequest = null;
        }
    }

    /// <summary>The details as git show prints them: hash, parents, author, committer when another, then the message.</summary>
    internal static string DetailsText(GitCommitDetails d)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(Loc.T("Git.LogHash")).Append(": ").AppendLine(d.Hash);
        if (d.Parents.Count > 0) sb.Append(Loc.T("Git.LogParents")).Append(": ").AppendLine(string.Join(", ", d.Parents.Select(p => p.Length > 8 ? p[..8] : p)));
        sb.Append(Loc.T("Git.LogAuthor")).Append(": ").Append(d.Author).Append(" <").Append(d.AuthorEmail).Append(">  ")
            .AppendLine(d.AuthorDate.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"));
        if (d.Committer != d.Author || Math.Abs((d.CommitDate - d.AuthorDate).TotalMinutes) > 1)
            sb.Append(Loc.T("Git.LogCommitter")).Append(": ").Append(d.Committer).Append("  ")
                .AppendLine(d.CommitDate.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"));
        sb.AppendLine().Append(d.Message);
        return sb.ToString();
    }

    private static string FileStatus(string status) => status[0] switch
    {
        'A' or 'D' or 'M' or 'R' => Loc.T(GitService.StatusKey(status[..1])),
        _ => status,
    };

    private static ListBox TableList()
    {
        var list = new ListBox { FontSize = 12 };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(PaddingProperty, new Thickness(8, 3)) },
        });
        return list;
    }

    private static DockPanel Section(ListBox list, TextBlock status, Grid header)
    {
        var bar = new Border { Child = header, Padding = new Thickness(8, 5) }.Res(BackgroundProperty, "PanelBrush");
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(status, Dock.Top);
        return new DockPanel { Children = { bar, status, list } };
    }

    private static Grid Row(string columns, bool header, params string[] values)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(columns) };
        for (int i = 0; i < values.Length; i++)
        {
            var cell = new TextBlock
            {
                Text = values[i],
                FontSize = 12,
                FontWeight = header ? FontWeight.SemiBold : FontWeight.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 0, 8, 0),
            };
            if (!header) ToolTip.SetTip(cell, values[i]);
            Grid.SetColumn(cell, i);
            row.Children.Add(cell);
        }
        return row;
    }

    private static TextBlock Status() => new TextBlock { IsVisible = false, Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap }
        .Res(TextBlock.ForegroundProperty, "DimTextBrush");

    private static void SetStatus(TextBlock control, string? message)
    {
        control.Text = message;
        control.IsVisible = message is not null;
    }
}
