using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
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
    /// <summary>The lists' and details' font size by default, and its limits (Ctrl+wheel, Ctrl+plus / minus, A− / A+).</summary>
    internal const double DefaultTextSize = 12.5, MinTextSize = 9, MaxTextSize = 24;
    private const int Page = 100;
    private const int MaxLanes = 24;
    private readonly MainWindow? _main;
    private IReadOnlyList<string> _remotes = [];
    private readonly AppSettings? _settings;
    private readonly FontFamily _font;
    private double _textSize;
    private bool _commitDate;
    private string _textColumns = "";
    private string _commitColumns;
    private readonly Grid _commitHeader;
    private readonly Grid _fileHeader;
    private readonly TextBlock _dateHeader;
    private readonly Grid _content;
    private string _fileColumns = "";
    private bool _refreshing;
    private GitLogQuery _query;
    private int _generation;
    private GitGraph _graph = new();
    private readonly Dictionary<string, GitGraphRow> _graphRows = [];
    private int _lanes;
    // A wider gap after the branch: which commits, then how they are filtered.
    private readonly ComboBox _branch = new() { MinWidth = 150, Margin = new Thickness(0, 0, 18, 4) };
    private BranchChoice? _currentItem;
    private readonly BranchChoice _allBranches = new(Loc.T("Git.LogBranchAll"), null, false);

    /// <summary>An item of the branch list: all branches (no ref), a branch or tag, or HEAD on no branch.</summary>
    internal sealed record BranchChoice(string Text, GitRef? Ref, bool Current)
    {
        public override string ToString() => Text;
    }
    /// <summary>The current branch is chosen (by default): after a checkout the log follows the new one.</summary>
    private bool _followHead = true;
    private readonly TextBox _search = new() { Width = 200, Margin = new Thickness(0, 0, 4, 4), Watermark = Loc.T("Git.LogSearch") };
    private readonly ComboBox _field = new() { Margin = new Thickness(0, 0, 6, 4) };
    private readonly TextBox _path = new() { Width = 220, Margin = new Thickness(0, 0, 6, 4), Watermark = Loc.T("Git.LogPath") };
    private readonly CalendarDatePicker _since = new() { Width = 130, Margin = new Thickness(0, 0, 4, 4), Watermark = Loc.T("Git.LogSince") };
    private readonly CalendarDatePicker _until = new() { Width = 130, Margin = new Thickness(0, 0, 6, 4), Watermark = Loc.T("Git.LogUntil") };
    private readonly Button _clear = new() { Content = Loc.T("Git.LogClear"), Margin = new Thickness(0, 0, 0, 4) };
    private readonly Button _refresh = new() { Content = Loc.T("Git.LogRefresh"), Margin = new Thickness(12, 0, 4, 4) };
    private readonly Button _pull = new() { Content = Loc.T("Git.Pull"), Margin = new Thickness(0, 0, 0, 4) };
    private readonly Button _smaller = new() { Content = "A−", Margin = new Thickness(12, 0, 4, 4) };
    private readonly Button _larger = new() { Content = "A+", Margin = new Thickness(0, 0, 0, 4) };
    private bool _settingFilters;
    private Avalonia.Threading.DispatcherTimer? _typing;
    private readonly ListBox _commits = TableList();
    private readonly ListBox _files = TableList();
    private readonly Grid _fields = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(10, 8, 10, 6) };
    private readonly Border _rule = new Border { Height = 1, Margin = new Thickness(10, 0), IsVisible = false }.Res(Border.BackgroundProperty, "BorderSubtleBrush");
    private readonly SelectableTextBlock _message = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10, 8) };
    private string _shownDetails = "";
    private readonly TextBlock _commitStatus = Status();
    private readonly TextBlock _fileStatus = Status();
    private readonly Button _loadMore = new() { Content = Loc.T("Git.LogLoadMore"), Margin = new Thickness(0, 4, 0, 0), IsVisible = false };
    private readonly List<GitCommit> _loaded = [];
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _fileRequest;
    private bool _closed;

    /// <param name="path">A file or directory (relative to the root) whose history is shown, or null: the whole repository.</param>
    public GitLogWindow(string root, MainWindow? main = null, string? path = null)
    {
        Root = root;
        _main = main;
        _settings = main?.Settings;
        _textSize = Math.Clamp(_settings?.GitLogFontSize ?? DefaultTextSize, MinTextSize, MaxTextSize);
        _commitDate = _settings?.GitLogCommitDate == true;
        _query = new GitLogQuery(Path: path);
        // The editor's font for what the log shows (lists and details): hashes, dates and counts line up. The filters,
        // buttons and menus keep the interface's.
        _font = main?.Editor.FontFamily ?? new FontFamily(AppSettings.DefaultFontFamily);
        ComputeColumns();
        _commitColumns = "0," + _textColumns;
        Title = Loc.T("Git.LogTitle", root);
        Width = 1050;
        Height = 680;
        MinWidth = 560;
        MinHeight = 320;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        this.Res(BackgroundProperty, "ChromeBrush");

        _commits.SelectionMode = SelectionMode.Multiple;
        _commits.ItemTemplate = new FuncDataTemplate<GitCommit?>((commit, _) => commit is null ? null : CommitRow(commit));
        _files.ItemTemplate = new FuncDataTemplate<GitCommitFile?>((file, _) => file is null ? null
            : Row(_fileColumns,
                Cell(FileStatus(file.Status), StatusBrush(file.Status)),
                LinesCell(file),
                Cell(file.OriginalPath is { } original ? $"{original} → {file.Path}" : file.Path)));
        ToolTip.SetTip(_commits, Loc.T("Git.LogCompareTip"));

        _commitHeader = Header(_commitColumns,
            "", Loc.T("Git.LogHash"), DateHeader, Loc.T("Git.LogAuthor"), Loc.T("Git.LogChanges"), Loc.T("Git.LogSubject"));
        // The date column switches between the author's date and the commit's (TortoiseGit has both).
        _dateHeader = (TextBlock)_commitHeader.Children[2];
        _dateHeader.Cursor = new Cursor(StandardCursorType.Hand);
        _dateHeader.Background = Brushes.Transparent;
        ToolTip.SetTip(_dateHeader, Loc.T("Git.LogDateTip"));
        _dateHeader.PointerPressed += (_, e) => { ShowCommitDate = !ShowCommitDate; e.Handled = true; };
        var top = Section(_commits, _commitStatus, _commitHeader);
        DockPanel.SetDock(_loadMore, Dock.Bottom);
        top.Children.Insert(0, _loadMore);
        var filters = FilterBar();
        DockPanel.SetDock(filters, Dock.Top);
        top.Children.Insert(1, filters);
        _fileHeader = Header(_fileColumns, Loc.T("Git.LogChange"), Loc.T("Git.LogLines"), Loc.T("Git.LogFile"));
        var files = Section(_files, _fileStatus, _fileHeader);
        var details = new Border { Child = new ScrollViewer { Content = new StackPanel { Children = { _fields, _rule, _message } } } }
            .Res(BackgroundProperty, "EditorBrush");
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
        // The lists and details in their own font and size; the filter bar and the button keep the window's.
        Content = _content = new Grid { RowDefinitions = new RowDefinitions("3*,5,3*"), Margin = new Thickness(8), Children = { top, splitter, bottom } };
        Avalonia.Controls.Documents.TextElement.SetFontFamily(_content, _font);
        Avalonia.Controls.Documents.TextElement.SetFontSize(_content, _textSize);
        foreach (var control in new Control[] { filters, _loadMore })
        {
            control[!FontFamilyProperty] = this[!FontFamilyProperty];
            control[!FontSizeProperty] = this[!FontSizeProperty];
        }
        AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!Shortcuts.HasCommand(e.KeyModifiers) || e.Delta.Y == 0) return;
            SetTextSize(_textSize + Math.Sign(e.Delta.Y));
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        _smaller.Click += (_, _) => SetTextSize(_textSize - 1);
        _larger.Click += (_, _) => SetTextSize(_textSize + 1);
        ToolTip.SetTip(_smaller, Loc.T("Git.LogFontSmaller"));
        ToolTip.SetTip(_larger, Loc.T("Git.LogFontLarger"));
        _refresh.Click += (_, _) => RefreshAsync().Watch();
        _pull.Click += (_, _) => PullAsync().Watch();
        ToolTip.SetTip(_refresh, Loc.T("Git.LogRefreshTip"));
        ToolTip.SetTip(_pull, Loc.T("Git.PullTip"));
        _pull.IsVisible = main is not null;

        _files.ContextMenu = FileMenu();
        _commits.ContextMenu = CommitMenu();
        foreach (var menu in new[] { _files.ContextMenu, _commits.ContextMenu })
        {
            menu[!FontFamilyProperty] = this[!FontFamilyProperty];
            menu[!FontSizeProperty] = this[!FontSizeProperty];
        }
        _commits.KeyDown += (_, e) =>
        {
            if (e.Key == Key.C && e.KeyModifiers == Shortcuts.Command) { CopyHashesAsync().Watch(); e.Handled = true; }
        };
        _files.DoubleTapped += (_, _) => { if (SelectedFile is { } f) ShowChangesAsync(f).Watch(); };
        _files.KeyDown += (_, e) => { if (e.Key == Key.Enter && SelectedFile is { } f) { ShowChangesAsync(f).Watch(); e.Handled = true; } };
        _commits.SelectionChanged += async (_, _) => { if (!_refreshing) await LoadSelectionAsync(root); };
        _loadMore.Click += async (_, _) => await LoadCommitsAsync(root, more: true);
        Opened += async (_, _) =>
        {
            LoadBranchesAsync().Watch();
            await LoadCommitsAsync(root, more: false);
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _typing?.Stop();
            _fileRequest?.Cancel();
            // Not disposed: what is still being read asks for its token again, and then ends as cancelled.
            _lifetime.Cancel();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.F5 && e.KeyModifiers == KeyModifiers.None) { RefreshAsync().Watch(); e.Handled = true; }
            else if (e.KeyModifiers == Shortcuts.Command && e.Key is Key.OemPlus or Key.Add) { SetTextSize(_textSize + 1); e.Handled = true; }
            else if (e.KeyModifiers == Shortcuts.Command && e.Key is Key.OemMinus or Key.Subtract) { SetTextSize(_textSize - 1); e.Handled = true; }
            else if (e.KeyModifiers == Shortcuts.Command && e.Key is Key.D0 or Key.NumPad0) { SetTextSize(DefaultTextSize); e.Handled = true; }
        };
    }

    /// <summary>Column widths for the font and its size: hash, date, author and size as wide as their text.</summary>
    private void ComputeColumns()
    {
        double ch = CharWidth(_font, _textSize);
        string Cols(params int[] chars) => string.Join(",", chars.Select(c => ((int)Math.Ceiling(c * ch + 10)).ToString())) + ",*";
        _textColumns = Cols(8, 16, 18, 13);
        _fileColumns = Cols(14, 11);
    }

    internal double TextSize => _textSize;

    /// <summary>The font size of the lists and details (kept in the settings); the columns follow it.</summary>
    internal void SetTextSize(double size)
    {
        size = Math.Clamp(Math.Round(size * 2) / 2, MinTextSize, MaxTextSize);
        if (size == _textSize) return;
        _textSize = size;
        Avalonia.Controls.Documents.TextElement.SetFontSize(_content, size);
        ComputeColumns();
        UpdateCommitColumns();
        _fileHeader.ColumnDefinitions = new ColumnDefinitions(_fileColumns);
        foreach (var chip in _fields.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("chip")))
            chip.FontSize = ChipSize;
        RebuildRows();
        if (_settings is { } settings)
        {
            settings.GitLogFontSize = size;
            SettingsStore.Save(settings);
        }
    }

    private double ChipSize => _textSize - 1.5;

    private string DateHeader => Loc.T(_commitDate ? "Git.LogCommitDate" : "Git.LogAuthorDate") + " ⇄";

    /// <summary>The date column shows the commit's date (when it was made in this form) instead of the author's.</summary>
    internal bool ShowCommitDate
    {
        get => _commitDate;
        set
        {
            if (_commitDate == value) return;
            _commitDate = value;
            _dateHeader.Text = DateHeader;
            RebuildRows();
            if (_settings is { } settings)
            {
                settings.GitLogCommitDate = value;
                SettingsStore.Save(settings);
            }
        }
    }

    /// <summary>The rows again (new column widths or dates), keeping the selection and without loading it again.</summary>
    private void RebuildRows()
    {
        _refreshing = true;
        try
        {
            var selected = _commits.SelectedItems?.OfType<GitCommit>().ToList() ?? [];
            var file = _files.SelectedItem;
            var files = _files.ItemsSource;
            _commits.ItemsSource = _loaded.ToList();
            _commits.SelectedItems?.Clear();
            foreach (var c in selected) _commits.SelectedItems?.Add(c);
            _files.ItemsSource = null;
            _files.ItemsSource = files;
            _files.SelectedItem = file;
        }
        finally { _refreshing = false; }
    }

    public string Root { get; }

    /// <summary>The commit to select once the log is loaded (from Blame), or null.</summary>
    private string? _pendingSelection;

    internal IReadOnlyList<GitCommit> Commits => _loaded;
    internal ListBox CommitList => _commits;
    internal ListBox FileList => _files;
    /// <summary>The details pane as text: its fields ("label: value" lines), then the message.</summary>
    internal string ShownDetails => _shownDetails;

    private GitCommitFile? SelectedFile => _files.SelectedItem as GitCommitFile;

    /// <summary>The selected commits, the older first (the list is newest first).</summary>
    private List<GitCommit> SelectedCommits() =>
        _commits.SelectedItems?.OfType<GitCommit>().OrderByDescending(c => _loaded.IndexOf(c)).ToList() ?? [];

    private ContextMenu FileMenu()
    {
        MenuItem Item(string key, Func<GitCommitFile, Task> action)
        {
            var item = new MenuItem { Header = Loc.T(key) };
            item.Click += (_, _) => { if (SelectedFile is { } f) action(f).Watch(); };
            return item;
        }
        var open = Item("Git.LogOpenVersion", OpenVersionAsync);
        var working = Item("Git.LogCompareWorking", CompareWithWorkingAsync);
        var menu = new ContextMenu { Items = { Item("Git.LogShowChanges", ShowChangesAsync), open, working } };
        // With two commits selected the file is a difference between them: its versions are not of one commit.
        menu.Opening += (_, _) => open.IsEnabled = working.IsEnabled = SelectedCommits().Count == 1 && SelectedFile is { Status: not ['D', ..] };
        return menu;
    }

    // ---------------------------------------------------------------- commands on commits

    /// <summary>
    /// The commands on the selected commits, built when the menu opens: copy, checkout (a branch at the commit, a
    /// remote one as a new tracking branch, or the commit itself), new branch or tag, reset, revert, cherry-pick.
    /// Git's commands keep git's names in every language, as in the Git tab.
    /// </summary>
    private ContextMenu CommitMenu()
    {
        var menu = new ContextMenu();
        menu.Opening += (_, e) =>
        {
            menu.Items.Clear();
            var commits = SelectedCommits();
            if (commits.Count == 0) { e.Cancel = true; return; }
            foreach (var item in CommitMenuItems(commits)) menu.Items.Add(item);
        };
        return menu;
    }

    /// <summary>The items of the commit menu for these commits (the older first); separators as "-".</summary>
    internal List<object> CommitMenuItems(IReadOnlyList<GitCommit> commits)
    {
        MenuItem Item(string header, Func<Task> action, string? tip = null)
        {
            var item = new MenuItem { Header = header };
            if (tip is not null) ToolTip.SetTip(item, tip);
            item.Click += (_, _) => action().Watch();
            return item;
        }
        var copyHash = Item(Loc.T("Git.LogCopyHash"), CopyHashesAsync);
        copyHash.InputGesture = new KeyGesture(Key.C, Shortcuts.Command);
        var items = new List<object> { copyHash, Item(Loc.T("Git.LogCopyMessage"), () => CopyMessagesAsync(commits)) };
        if (commits is [var commit])
        {
            items.Add(new Separator());
            var local = commit.Refs.Where(r => r.Kind == GitRefKind.Branch).ToList();
            foreach (var branch in local)
                items.Add(Item(Loc.T("Git.LogCheckoutBranch", branch.Name), () => CheckoutAsync(branch)));
            foreach (var remote in commit.Refs.Where(r => r.Kind == GitRefKind.Remote && !local.Any(l => l.Name == RemoteBranchName(r.Name))))
                items.Add(Item(Loc.T("Git.LogCheckoutRemote", remote.Name, RemoteBranchName(remote.Name)), () => CheckoutAsync(remote),
                    Loc.T("Git.LogCheckoutRemoteTip", RemoteBranchName(remote.Name), remote.Name)));
            items.Add(Item(Loc.T("Git.LogCheckoutDetached"), () => CheckoutAsync(commit), Loc.T("Git.LogCheckoutDetachedTip")));
            items.Add(Item(Loc.T("Git.LogCreateBranch"), () => CreateBranchAsync(commit)));
            items.Add(Item(Loc.T("Git.LogCreateTag"), () => CreateTagAsync(commit)));
            foreach (var tag in commit.Refs.Where(r => r.Kind == GitRefKind.Tag))
                foreach (string remote in _remotes)
                    items.Add(Item(Loc.T("Git.LogPushTag", tag.Name, remote), () => PushTagAsync(remote, tag.Name), Loc.T("Git.LogPushTagTip")));
            items.Add(new Separator());
            items.Add(Item(Loc.T("Git.LogReset"), () => ResetAsync(commit), Loc.T("Git.LogResetTip")));
        }
        else items.Add(new Separator());
        items.Add(Item(Loc.T("Git.LogRevert"), () => RevertAsync(commits), Loc.T("Git.LogRevertTip")));
        items.Add(Item(Loc.T("Git.LogCherryPick"), () => CherryPickAsync(commits), Loc.T("Git.LogCherryPickTip")));
        return items;
    }

    /// <summary>"origin/feature" → "feature": the local branch that checking out a remote one creates.</summary>
    private static string RemoteBranchName(string remote) => remote.IndexOf('/') is var slash and >= 0 ? remote[(slash + 1)..] : remote;

    /// <summary>The selected commits' full hashes, one per line, newest first (as listed).</summary>
    internal async Task CopyHashesAsync()
    {
        var commits = SelectedCommits();
        if (commits.Count == 0 || Clipboard is null) return;
        await Clipboard.SetTextAsync(string.Join(Environment.NewLine, Enumerable.Reverse(commits).Select(c => c.Hash)));
    }

    /// <summary>The whole messages of the commits, newest first, separated by an empty line.</summary>
    private async Task CopyMessagesAsync(IReadOnlyList<GitCommit> commits)
    {
        var messages = new List<string>();
        foreach (var c in commits.Reverse())
            messages.Add((await GitService.CommitDetailsAsync(Root, c.Hash, _lifetime.Token))?.Message.TrimEnd() ?? c.Subject);
        if (_closed || Clipboard is null) return;
        await Clipboard.SetTextAsync(string.Join(Environment.NewLine + Environment.NewLine, messages));
    }

    /// <summary>Checkout of a local branch, of a remote one (as a new tracking branch) or of the commit (detached HEAD, confirmed).</summary>
    private async Task CheckoutAsync(GitRef branch)
    {
        if (branch.Kind == GitRefKind.Branch) await RunAsync("switch", () => GitService.SwitchAsync(Root, branch.Name));
        else await RunAsync("switch", () => GitService.SwitchTrackingAsync(Root, branch.Name));
    }

    private async Task CheckoutAsync(GitCommit commit)
    {
        if (await Dialogs.Ask(this, "git switch --detach", Loc.T("Git.LogDetachedConfirm", commit.ShortHash, commit.Subject),
                "Checkout", Loc.T("Button.Cancel")) != 0) return;
        await RunAsync("switch", () => GitService.SwitchDetachedAsync(Root, commit.Hash));
    }

    private async Task CreateBranchAsync(GitCommit commit)
    {
        var name = new TextBox { Watermark = Loc.T("Git.LogBranchName"), MinWidth = 360 };
        var switchTo = new CheckBox { Content = Loc.T("Git.LogSwitchToBranch"), IsChecked = true };
        if (!await Dialogs.Form(this, Loc.T("Git.LogCreateBranchTitle", commit.ShortHash), Loc.T("Git.LogCreate"), name,
                Caption(commit), name, switchTo)
            || (name.Text ?? "").Trim() is not { Length: > 0 } branch) return;
        if (switchTo.IsChecked == true) await RunAsync("switch", () => GitService.CreateBranchAsync(Root, branch, commit.Hash, switchTo: true));
        else { await GitService.CreateBranchAsync(Root, branch, commit.Hash, switchTo: false); await AfterCommandAsync(); }
    }

    private async Task CreateTagAsync(GitCommit commit)
    {
        var name = new TextBox { Watermark = Loc.T("Git.LogTagName"), MinWidth = 360 };
        var message = new TextBox { Watermark = Loc.T("Git.LogTagMessage"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 80 };
        // Not ticked: a tag on the server is public, and hard to take back once others have it.
        string? remote = _remotes.Contains("origin") ? "origin" : _remotes.FirstOrDefault();
        var push = new CheckBox { Name = "PushTag", Content = Loc.T("Git.LogTagPush", remote ?? ""), IsVisible = remote is not null };
        if (!await Dialogs.Form(this, Loc.T("Git.LogCreateTagTitle", commit.ShortHash), Loc.T("Git.LogCreate"), name,
                Caption(commit), name, message, push)
            || (name.Text ?? "").Trim() is not { Length: > 0 } tag) return;
        var created = await GitService.CreateTagAsync(Root, tag, commit.Hash, message.Text);
        if (created.ExitCode == 0 && push.IsChecked == true && remote is not null) await PushTagAsync(remote, tag);
        await AfterCommandAsync();
    }

    private async Task PushTagAsync(string remote, string tag)
    {
        if (_main is { } main) await main.PushTagAsync(Root, remote, tag);
        else await GitService.PushTagAsync(Root, remote, tag);
    }

    /// <summary>Reset of the current branch to the commit; the kind is chosen, mixed by default (git's own).</summary>
    private async Task ResetAsync(GitCommit commit)
    {
        string branch = await GitService.CurrentBranchAsync(Root, _lifetime.Token) ?? "HEAD";
        if (_closed) return;
        RadioButton Mode(string key, bool chosen) => new() { GroupName = "reset", IsChecked = chosen, Content = new TextBlock { Text = Loc.T(key), TextWrapping = TextWrapping.Wrap } };
        var soft = Mode("Git.LogResetSoft", false);
        var mixed = Mode("Git.LogResetMixed", true);
        var hard = Mode("Git.LogResetHard", false);
        ((TextBlock)hard.Content!).Res(TextBlock.ForegroundProperty, "GitDeletedBrush");
        if (!await Dialogs.Form(this, "git reset", "Reset", mixed,
                new TextBlock { Text = Loc.T("Git.LogResetWhat", branch), TextWrapping = TextWrapping.Wrap }, Caption(commit), soft, mixed, hard))
            return;
        var mode = soft.IsChecked == true ? GitResetMode.Soft : hard.IsChecked == true ? GitResetMode.Hard : GitResetMode.Mixed;
        await RunAsync("reset", () => GitService.ResetAsync(Root, commit.Hash, mode));
    }

    private async Task RevertAsync(IReadOnlyList<GitCommit> commits)
    {
        var newestFirst = commits.Reverse().ToList();
        if (await Dialogs.Ask(this, "git revert", Loc.T("Git.LogRevertConfirm", List(newestFirst)), "Revert", Loc.T("Button.Cancel")) != 0) return;
        await RunSequenceAsync("revert", () => GitService.RevertAsync(Root, newestFirst));
    }

    private async Task CherryPickAsync(IReadOnlyList<GitCommit> commits)
    {
        string branch = await GitService.CurrentBranchAsync(Root, _lifetime.Token) ?? "HEAD";
        if (_closed) return;
        if (await Dialogs.Ask(this, "git cherry-pick", Loc.T("Git.LogCherryPickConfirm", branch, List(commits)), "Cherry-pick", Loc.T("Button.Cancel")) != 0) return;
        await RunSequenceAsync("cherry-pick", () => GitService.CherryPickAsync(Root, commits));
    }

    private static string List(IEnumerable<GitCommit> commits)
    {
        var list = commits.ToList();
        return string.Join(Environment.NewLine, list.Take(10).Select(c => $"{c.ShortHash} {c.Subject}")) + (list.Count > 10 ? Environment.NewLine + "…" : "");
    }

    /// <summary>The commit a command acts on, as in the log: its hash in amber, its subject in bold.</summary>
    internal SelectableTextBlock Caption(GitCommit commit)
    {
        var caption = new SelectableTextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = _font };
        caption.Inlines!.Add(new Avalonia.Controls.Documents.Run(commit.ShortHash + " ")
            .Res(Avalonia.Controls.Documents.TextElement.ForegroundProperty, "IconAmberBrush"));
        caption.Inlines.Add(new Avalonia.Controls.Documents.Run(commit.Subject) { FontWeight = FontWeight.SemiBold });
        return caption;
    }



    /// <summary>A command that can change the files: through the main window (unsaved documents, reloading, the Git tab).</summary>
    private async Task RunAsync(string name, Func<Task<GitService.Result>> command)
    {
        if (_main is { } main) await main.RunRepositoryCommandAsync(this, Root, name, command);
        else await command();
        await AfterCommandAsync();
    }

    /// <summary>A command that can stop on a conflict (revert, cherry-pick): what to do then is asked over the log.</summary>
    private async Task RunSequenceAsync(string name, Func<Task<GitService.Result>> command)
    {
        if (_main is { } main) await main.RunSequenceAsync(this, Root, name, command);
        else await command();
        await AfterCommandAsync();
    }

    /// <summary>The branches and the list again (a command moved them); the selected commit stays selected when still listed.</summary>
    private async Task AfterCommandAsync()
    {
        if (_closed) return;
        string? selected = SelectedCommits() is [var one] ? one.Hash : null;
        await LoadBranchesAsync();
        await ReloadAsync();
        if (selected is not null && _loaded.FirstOrDefault(c => c.Hash == selected) is { } again)
        {
            _commits.SelectedItems?.Clear();
            _commits.SelectedItem = again;
            _commits.ScrollIntoView(again);
        }
        CommandsDone?.Invoke();
    }

    /// <summary>
    /// Refresh (F5): the branches and commits read from the repository again, for changes made outside the log (a commit
    /// in the Git tab, git in a console); the Git tab's status of the repository too.
    /// </summary>
    internal async Task RefreshAsync()
    {
        if (_main is { } main) await main.RefreshRepositoryAsync(Root);
        await AfterCommandAsync();
    }

    /// <summary>Pull, as in the Git tab, with its questions over the log; then the log is listed again.</summary>
    internal async Task PullAsync()
    {
        if (_main is not { } main) return;
        _pull.IsEnabled = false;
        try { await main.PullAsync(this, Root); }
        finally { _pull.IsEnabled = true; }
        await AfterCommandAsync();
    }

    /// <summary>Raised when a command from the commit menu has finished and the log is listed again (tests).</summary>
    internal event Action? CommandsDone;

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

    /// <summary>Selects a commit (Blame asks for one); further commits are loaded until it is found. False: not listed.</summary>
    internal async Task<bool> SelectCommitAsync(string hash)
    {
        _pendingSelection = hash;
        try
        {
            for (int pages = 0; pages < 50 && !_closed; pages++)
            {
                if (_loaded.FirstOrDefault(c => c.Hash == hash) is { } found)
                {
                    _commits.SelectedItems?.Clear();
                    _commits.SelectedItem = found;
                    _commits.ScrollIntoView(found);
                    return true;
                }
                if (!_loadMore.IsVisible && _loaded.Count > 0) return false;
                if (!await LoadCommitsAsync(Root, more: _loaded.Count > 0)) return false;
            }
            return false;
        }
        finally { _pendingSelection = null; }
    }

    private Task<bool>? _loading;

    /// <summary>A page of commits; false when nothing more could be loaded. One page is read at a time.</summary>
    private async Task<bool> LoadCommitsAsync(string root, bool more)
    {
        if (_loading is { IsCompleted: false } running)
        {
            bool loaded = await running;
            if (!more) return loaded;
        }
        if (!more && _loaded.Count > 0) return true; // already loaded (SelectCommitAsync before Opened)
        var load = _loading = LoadPageAsync(root, more);
        return await load;
    }

    private async Task<bool> LoadPageAsync(string root, bool more)
    {
        int generation = _generation;
        var query = _query;
        SetStatus(_commitStatus, Loc.T("Git.LogLoading"));
        _loadMore.IsEnabled = false;
        try
        {
            var commits = await GitService.LogAsync(root, query, Page, _loaded.Count, _lifetime.Token);
            if (_closed || generation != _generation) return false;
            var added = commits.Where(c => !_loaded.Any(l => l.Hash == c.Hash)).ToList();
            foreach (var c in added) _graphRows[c.Hash] = _graph.Next(c.Hash, c.Parents);
            _loaded.AddRange(added);
            _lanes = Math.Min(MaxLanes, _graphRows.Count == 0 ? 0 : _graphRows.Values.Max(r => r.Lanes));
            UpdateCommitColumns();
            _commits.ItemsSource = _loaded.ToList();
            _loadMore.IsVisible = commits.Count == Page;
            SetStatus(_commitStatus, _loaded.Count > 0 ? null : query.Filtered ? Loc.T("Git.LogNoMatch") : Loc.T("Git.LogEmpty"));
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

    /// <summary>
    /// The graph column is as wide as its lanes, and empty while filters list only some commits: lines between them
    /// would join commits that are not parent and child.
    /// </summary>
    private bool ShowGraph => !_query.Filtered && _lanes > 0;

    private void UpdateCommitColumns()
    {
        int width = ShowGraph ? (int)(_lanes * GitGraphCell.LaneWidth + 4 + 8) : 0;   // + the cell's right margin
        _commitColumns = width + "," + _textColumns;
        _commitHeader.ColumnDefinitions = new ColumnDefinitions(_commitColumns);
    }

    /// <summary>Lists the commits of the current filters from the start.</summary>
    private async Task ReloadAsync()
    {
        _generation++;
        _loaded.Clear();
        _graph = new GitGraph();
        _graphRows.Clear();
        _lanes = 0;
        _commits.ItemsSource = null;
        _loadMore.IsVisible = false;
        if (_loading is { IsCompleted: false } running) await running;
        await LoadCommitsAsync(Root, more: false);
    }

    /// <summary>Shows the history of a file or directory (relative to the root); null: the whole repository.</summary>
    internal Task ShowPathAsync(string? path)
    {
        _settingFilters = true;
        _path.Text = path ?? "";
        _settingFilters = false;
        return ApplyFiltersAsync();
    }

    internal GitLogQuery Query => _query;

    private DockPanel FilterBar()
    {
        // The current branch is marked like HEAD in the list: its name, then a blue "HEAD" label (bold text did not
        // stand out in a proportional font).
        _branch.ItemTemplate = new FuncDataTemplate<BranchChoice?>((choice, _) =>
        {
            if (choice is null) return null;
            var text = new TextBlock { Text = choice.Text, VerticalAlignment = VerticalAlignment.Center };
            if (!choice.Current) return text;
            var head = Chips([new GitRef("HEAD", GitRefKind.Head)], wrap: false);
            head.Margin = new Thickness(8, 0, 0, 0);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { text, head } };
            ToolTip.SetTip(row, Loc.T("Git.LogBranchCurrent"));
            return row;
        });
        _branch.Items.Add(_allBranches);
        _field.Items.Add(Loc.T("Git.LogInMessage"));
        _field.Items.Add(Loc.T("Git.LogInAuthor"));
        _field.Items.Add(Loc.T("Git.LogInHash"));
        _field.SelectedIndex = 0;
        _path.Text = _query.Path ?? "";
        ToolTip.SetTip(_search, Loc.T("Git.LogSearch"));
        ToolTip.SetTip(_path, Loc.T("Git.LogPath"));

        _branch.SelectionChanged += (_, _) =>
        {
            _followHead = _branch.SelectedItem is null || ReferenceEquals(_branch.SelectedItem, _currentItem);
            if (!_settingFilters) ApplyFiltersAsync().Watch();
        };
        _field.SelectionChanged += (_, _) => { if (!_settingFilters && !string.IsNullOrEmpty(_search.Text)) ApplyFiltersAsync().Watch(); };
        _since.SelectedDateChanged += (_, _) => { if (!_settingFilters) ApplyFiltersAsync().Watch(); };
        _until.SelectedDateChanged += (_, _) => { if (!_settingFilters) ApplyFiltersAsync().Watch(); };
        // Typing filters after a pause; Enter at once.
        var typing = _typing = new Avalonia.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        typing.Tick += (_, _) => { typing.Stop(); ApplyFiltersAsync().Watch(); };
        void Typed() { if (_settingFilters) return; typing.Stop(); typing.Start(); }
        _search.TextChanged += (_, _) => { if (_field.SelectedIndex != 2) Typed(); };
        _path.TextChanged += (_, _) => Typed();
        void Enter(object? s, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            typing.Stop();
            ApplyFiltersAsync().Watch();
            e.Handled = true;
        }
        _search.KeyDown += Enter;
        _path.KeyDown += Enter;
        _clear.Click += (_, _) =>
        {
            _settingFilters = true;
            _search.Text = _path.Text = "";
            _since.SelectedDate = _until.SelectedDate = null;
            _branch.SelectedItem = _currentItem;
            _settingFilters = false;
            ApplyFiltersAsync().Watch();
        };
        // The filters, and at the right edge the repository commands and how the log is shown (its font size).
        var view = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Children = { _refresh, _pull, _smaller, _larger } };
        DockPanel.SetDock(view, Dock.Right);
        // The two ends of the range of days (and Clear) wrap together, never one of them alone.
        var dates = new StackPanel { Orientation = Orientation.Horizontal, Children = { _since, _until, _clear } };
        var filters = new WrapPanel { Children = { _branch, _search, _field, _path, dates } };
        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 2), Children = { view, filters } };
        // Fluent gives text boxes, combo boxes, date pickers and buttons different minimum heights and paddings;
        // one height and centred text make the bar one even row.
        foreach (var control in FilterControls.OfType<TemplatedControl>())
        {
            control.Height = FilterHeight;
            control.MinHeight = 0;
            control.VerticalAlignment = VerticalAlignment.Center;
            switch (control)
            {
                case ContentControl c: c.VerticalContentAlignment = VerticalAlignment.Center; break;
                case TextBox t: t.VerticalContentAlignment = VerticalAlignment.Center; break;
                case CalendarDatePicker d: d.VerticalContentAlignment = VerticalAlignment.Center; break;
            }
            control.Padding = new Thickness(8, 0);
        }
        // The date picker's own text box keeps the theme's minimum height and top-aligned text otherwise.
        bar.Styles.Add(new Style(x => x.OfType<CalendarDatePicker>().Template().OfType<TextBox>())
        {
            Setters =
            {
                new Setter(MinHeightProperty, 0d),
                new Setter(TextBox.VerticalContentAlignmentProperty, VerticalAlignment.Center),
            },
        });
        return bar;
    }

    internal const double FilterHeight = 28;

    /// <summary>The controls of the bar that are shown (Pull only with the main window).</summary>
    internal IEnumerable<Control> FilterControls =>
        new Control[] { _branch, _search, _field, _path, _since, _until, _clear, _refresh, _pull, _smaller, _larger }.Where(c => c.IsVisible);

    internal ComboBox BranchBox => _branch;

    /// <summary>
    /// The branches and tags to choose from, after "All branches"; the current branch (or HEAD, when it is on no
    /// branch) marked "HEAD", chosen by default, and in the title bar. Listed again after a command: the chosen ref
    /// stays chosen while it exists, and the current branch follows a checkout.
    /// </summary>
    private async Task LoadBranchesAsync()
    {
        _remotes = await GitService.RemotesAsync(Root, _lifetime.Token);
        var refs = await GitService.RefsAsync(Root, _lifetime.Token);
        string? current = await GitService.CurrentBranchAsync(Root, _lifetime.Token);
        if (_closed) return;
        bool all = _branch.SelectedIndex == 0 && !_followHead;
        string? chosen = _followHead || all ? null : (_branch.SelectedItem as BranchChoice)?.Ref?.FullName;
        BranchChoice? again = null;
        Title = current is null ? Loc.T("Git.LogTitle", Root) + " — " + Loc.T("Git.LogDetachedHead") : Loc.T("Git.LogTitleBranch", Root, current);
        _settingFilters = true;
        try
        {
            while (_branch.Items.Count > 1) _branch.Items.RemoveAt(1);
            _currentItem = null;
            BranchChoice Item(string text, GitRef r, bool isCurrent)
            {
                var item = new BranchChoice(text, r, isCurrent);
                if (isCurrent) _currentItem = item;
                _branch.Items.Add(item);
                return item;
            }
            if (current is null) Item(Loc.T("Git.LogDetachedHead"), new GitRef("HEAD", GitRefKind.Head), true);
            foreach (var r in refs)
            {
                var item = Item(r.Kind == GitRefKind.Tag ? "tag: " + r.Name : r.Name, r, r.Kind == GitRefKind.Branch && r.Name == current);
                if (chosen is not null && r.FullName == chosen) again = item;
            }
            if (all) _branch.SelectedIndex = 0;
            else _branch.SelectedItem = again ?? _currentItem;
        }
        finally { _settingFilters = false; }
        // The chosen ref is gone (deleted): the current branch is listed instead.
        if (chosen is not null && again is null) await ApplyFiltersAsync();
    }

    /// <summary>Reads the filters; a new query lists the commits again. A hash (field "Commit") selects that commit instead.</summary>
    private async Task ApplyFiltersAsync()
    {
        if (_closed) return;
        string text = (_search.Text ?? "").Trim();
        bool byHash = _field.SelectedIndex == 2;
        // The current branch is HEAD: after a checkout it is the new one.
        var selected = _branch.SelectedItem as BranchChoice;
        var query = new GitLogQuery(
            Revision: selected is null || selected.Current ? null : selected.Ref?.FullName,
            AllBranches: _branch.SelectedIndex == 0,
            Text: byHash || text.Length == 0 ? null : text,
            Field: _field.SelectedIndex == 1 ? GitLogField.Author : GitLogField.Message,
            Path: string.IsNullOrWhiteSpace(_path.Text) ? null : _path.Text.Trim(),
            Since: _since.SelectedDate is { } since ? DateOnly.FromDateTime(since) : null,
            Until: _until.SelectedDate is { } until ? DateOnly.FromDateTime(until) : null);
        if (query != _query)
        {
            _query = query;
            await ReloadAsync();
        }
        if (byHash && text.Length > 0)
        {
            var hash = await GitService.ResolveCommitAsync(Root, text, _lifetime.Token);
            if (_closed) return;
            if (hash is null || !await SelectCommitAsync(hash)) SetStatus(_commitStatus, Loc.T("Git.LogCommitNotFound", text));
        }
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
            ShowDetails([], "");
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
                if (details is null) ShowDetails([Field(Loc.T("Git.LogHash"), Value(commit.Hash, "IconAmberBrush"))], commit.Subject);
                else ShowDetails(DetailFields(commit, details), details.Message);
            }
            else
            {
                var (older, newer) = (selected[0], selected[^1]);
                files = await GitService.DiffFilesAsync(root, older.Hash, newer.Hash, request.Token);
                if (request.IsCancellationRequested) return;
                ShowDetails([], Loc.T("Git.LogComparing", older.ShortHash, older.Subject, newer.ShortHash, newer.Subject)
                    + (selected.Count > 2 ? "\n\n" + Loc.T("Git.LogComparingEnds") : ""));
            }
            _files.ItemsSource = files;
            SetStatus(_fileStatus, files is null ? Loc.T("Git.LogFilesFailed")
                : files.Count == 0 ? Loc.T("Git.LogNoFiles") : null);
            // The history of a file or directory: its file is selected among the commit's files.
            if (files is not null && _query.Path is { } path)
            {
                string p = path.Replace('\\', '/').Trim('/');
                if (files.FirstOrDefault(f => f.Path == p || f.Path.StartsWith(p + "/", StringComparison.Ordinal)) is { } match)
                {
                    _files.SelectedItem = match;
                    _files.ScrollIntoView(match);
                }
            }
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

    /// <summary>One line of the details: a label and its value (<paramref name="Text"/>: the value as plain text).</summary>
    private sealed record DetailField(string Label, Control Value, string Text);

    private static DetailField Field(string label, SelectableTextBlock value) => new(label, value, value.Text ?? "");

    /// <summary>The fields of a commit, each on its own line: hash, parents, refs, author, date, committer when another, size.</summary>
    private List<DetailField> DetailFields(GitCommit commit, GitCommitDetails d)
    {
        const string time = "yyyy-MM-dd HH:mm:ss";
        var fields = new List<DetailField> { Field(Loc.T("Git.LogHash"), Value(d.Hash, "IconAmberBrush")) };
        if (d.Parents.Count > 0)
            fields.Add(Field(Loc.T("Git.LogParents"), Value(string.Join(", ", d.Parents.Select(p => p.Length > 8 ? p[..8] : p)), "IconAmberBrush")));
        if (commit.Refs.Count > 0)
            fields.Add(new(Loc.T("Git.LogRefs"), Chips(commit.Refs, wrap: true), string.Join(", ", commit.Refs.Select(r => r.Name))));
        fields.Add(Field(Loc.T("Git.LogAuthor"), Value($"{d.Author} <{d.AuthorEmail}>")));
        fields.Add(Field(Loc.T("Git.LogDate"), Value(d.AuthorDate.LocalDateTime.ToString(time))));
        if (d.Committer != d.Author || Math.Abs((d.CommitDate - d.AuthorDate).TotalMinutes) > 1)
            fields.Add(Field(Loc.T("Git.LogCommitter"), Value($"{d.Committer}  {d.CommitDate.LocalDateTime.ToString(time)}")));
        if (commit.Stat is { } stat)
        {
            var size = StatCell(stat);
            size.Children.Add(Cell("  (" + Loc.T("Git.LogFilesChanged", stat.Files) + ")", "DimTextBrush"));
            fields.Add(new(Loc.T("Git.LogChanges"), size, $"+{stat.Insertions} -{stat.Deletions} ({Loc.T("Git.LogFilesChanged", stat.Files)})"));
        }
        return fields;
    }

    /// <summary>The fields in a grid (labels dimmed), a rule, then the message as plain text.</summary>
    private void ShowDetails(IReadOnlyList<DetailField> fields, string message)
    {
        _fields.Children.Clear();
        _fields.RowDefinitions.Clear();
        for (int i = 0; i < fields.Count; i++)
        {
            _fields.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = Cell(fields[i].Label, "DimTextBrush");
            label.Margin = new Thickness(0, 1, 14, 1);
            fields[i].Value.Margin = new Thickness(0, 1);
            Grid.SetRow(label, i);
            Grid.SetRow(fields[i].Value, i);
            Grid.SetColumn(fields[i].Value, 1);
            _fields.Children.Add(label);
            _fields.Children.Add(fields[i].Value);
        }
        _fields.IsVisible = fields.Count > 0;
        _rule.IsVisible = fields.Count > 0 && message.Length > 0;
        _message.Text = message;
        _shownDetails = string.Concat(fields.Select(f => $"{f.Label}: {f.Text}\n")) + (fields.Count > 0 ? "\n" : "") + message;
    }

    private Grid CommitRow(GitCommit commit)
    {
        var subject = Cell(commit.Subject);
        Control subjectCell = subject;
        if (commit.Refs.Count > 0)
        {
            var chips = Chips(commit.Refs, wrap: false);
            DockPanel.SetDock(chips, Dock.Left);
            subjectCell = new DockPanel { Children = { chips, subject } };
        }
        var stat = commit.Stat is { } s ? StatCell(s) : new StackPanel();
        var graph = new GitGraphCell { Row = _graphRows.GetValueOrDefault(commit.Hash), IsVisible = ShowGraph };
        return Row(_commitColumns,
            graph,
            Cell(commit.ShortHash, "IconAmberBrush"),
            Cell((_commitDate ? commit.CommitDate ?? commit.Date : commit.Date).LocalDateTime.ToString("yyyy-MM-dd HH:mm"), "DimTextBrush"),
            Cell(commit.Author),
            stat,
            subjectCell);
    }

    /// <summary>"+12 -3": lines added in green, removed in red; the number of files in the tooltip.</summary>
    private static StackPanel StatCell(GitStat stat)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { Cell("+" + stat.Insertions, "GitAddedBrush"), Cell(" -" + stat.Deletions, "GitDeletedBrush") },
        };
        foreach (var child in panel.Children.OfType<TextBlock>()) ToolTip.SetTip(child, null);
        ToolTip.SetTip(panel, Loc.T("Git.LogStatTip", stat.Files, stat.Insertions, stat.Deletions));
        return panel;
    }

    /// <summary>A file's lines added and removed, like the commit's size; "binary" when git counts none.</summary>
    private static Control LinesCell(GitCommitFile file)
    {
        if (file.Insertions is { } added && file.Deletions is { } removed)
        {
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Cell("+" + added, "GitAddedBrush"), Cell(" -" + removed, "GitDeletedBrush") },
            };
            foreach (var child in panel.Children.OfType<TextBlock>()) ToolTip.SetTip(child, null);
            return panel;
        }
        return file.Binary ? Cell(Loc.T("Git.LogBinary"), "DimTextBrush") : new StackPanel();
    }

    /// <summary>Branches and tags as small framed labels: HEAD blue, local branches green, remote violet, tags amber.</summary>
    private Panel Chips(IReadOnlyList<GitRef> refs, bool wrap)
    {
        Panel panel = wrap ? new WrapPanel() : new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var r in refs)
        {
            string brush = r.Kind switch
            {
                GitRefKind.Head => "AccentTextBrush",
                GitRefKind.Branch => "GitAddedBrush",
                GitRefKind.Remote => "IconVioletBrush",
                GitRefKind.Tag => "IconAmberBrush",
                _ => "DimTextBrush",
            };
            var text = new TextBlock { Text = r.Name, FontSize = ChipSize, VerticalAlignment = VerticalAlignment.Center, Classes = { "chip" } }
                .Res(TextBlock.ForegroundProperty, brush);
            panel.Children.Add(new Border
            {
                Child = text,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 0),
                Margin = new Thickness(0, 0, 5, wrap ? 2 : 0),
                VerticalAlignment = VerticalAlignment.Center,
            }.Res(Border.BorderBrushProperty, brush));
        }
        return panel;
    }

    private static string StatusBrush(string status) => status[0] switch
    {
        'A' => "GitAddedBrush",
        'D' => "GitDeletedBrush",
        _ => "GitModifiedBrush",
    };

    /// <summary>The width of one character of the (monospace) font, for columns as wide as their text.</summary>
    private static double CharWidth(FontFamily font, double size)
    {
        try
        {
            var text = new FormattedText("0123456789", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(font), size, null);
            return text.Width > 0 ? text.Width / 10 : size * 0.6;
        }
        catch (Exception) { return size * 0.6; }
    }

    private static string FileStatus(string status) => status[0] switch
    {
        'A' or 'D' or 'M' or 'R' => Loc.T(GitService.StatusKey(status[..1])),
        _ => status,
    };

    private static ListBox TableList()
    {
        var list = new ListBox();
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

    private static Grid Row(string columns, params Control[] cells)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(columns) };
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i].Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(cells[i], i);
            row.Children.Add(cells[i]);
        }
        return row;
    }

    private static Grid Header(string columns, params string[] names) =>
        Row(columns, [.. names.Select(name =>
        {
            var cell = Cell(name);
            cell.FontWeight = FontWeight.SemiBold;
            ToolTip.SetTip(cell, null);
            return cell;
        })]);

    /// <summary>A table cell: one line, cut with an ellipsis (the whole text in its tooltip), optionally coloured.</summary>
    private static TextBlock Cell(string text, string? brush = null)
    {
        var cell = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(cell, text);
        return brush is null ? cell : cell.Res(TextBlock.ForegroundProperty, brush);
    }

    /// <summary>A value in the details: selectable (a hash can be copied), wrapped.</summary>
    private static SelectableTextBlock Value(string text, string? brush = null)
    {
        var value = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        return brush is null ? value : value.Res(TextBlock.ForegroundProperty, brush);
    }

    private static TextBlock Status() => new TextBlock { IsVisible = false, Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap }
        .Res(TextBlock.ForegroundProperty, "DimTextBrush");

    private static void SetStatus(TextBlock control, string? message)
    {
        control.Text = message;
        control.IsVisible = message is not null;
    }
}
