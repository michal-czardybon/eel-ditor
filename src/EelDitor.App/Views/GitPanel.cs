using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Git;

namespace EelDitor.App.Views;

/// <summary>A changed file in one of the two lists of the git panel.</summary>
public sealed record GitRow(GitEntry Entry, bool Staged)
{
    /// <summary>Its level in the folder tree (by folder), or -1 in a flat list (by name, by date), where its folder is shown.</summary>
    public int Depth { get; init; } = -1;

    public char State => Staged ? Entry.Index : Entry.IsUntracked ? '?' : Entry.IsConflict ? 'U' : Entry.WorkTree;

    /// <summary>VS Code style letter: U = untracked (new), C = conflict.</summary>
    public string Letter => State switch { '?' => "U", 'U' => "C", var c => c.ToString() };

    /// <summary>A part of the file's changes is staged and a part is not: the file is in both lists.</summary>
    public bool InPart => Entry.HasStaged && Entry.HasUnstaged;

    public string Name => Path.GetFileName(Entry.RelativePath) + (Entry.IsDirectory ? Path.DirectorySeparatorChar : "");

    public string Folder => Path.GetDirectoryName(Entry.RelativePath)?.Replace('\\', '/') ?? "";

    public string BrushKey => State switch
    {
        'A' or '?' => "GitAddedBrush",
        'D' => "GitDeletedBrush",
        'U' => "GitConflictBrush",
        _ => "GitModifiedBrush",
    };

    public string StatusKey => GitService.StatusKey(State switch { 'A' => "A", '?' => "?", 'D' => "D", 'R' or 'C' => "R", 'U' => "U", _ => "M" });
}

/// <summary>A folder of the changed files when they are listed by folder: a click folds it (its files are hidden) or unfolds it.</summary>
public sealed record GitFolderRow(string Path, string Display, int Depth, int Count, bool Expanded)
{
    /// <summary>The list it is in: "u" unstaged, "s" staged; of svn's list "c" the changed files, "n" the new ones.</summary>
    public string Group { get; init; } = "u";
}

/// <summary>The heading of a part of svn's list: the changed files, or the new ones.</summary>
public sealed record SvnGroupRow(string Group, string Title);

/// <summary>
/// Sidebar tab with the git changes of the repository of the current file: unstaged and staged lists
/// (click shows the change in the comparison view). Each list has the actions that belong to it above it; the commit
/// message and Commit / Push are in the staged section.
/// </summary>
public sealed partial class GitPanel : DockPanel
{
    /// <summary>Which unstaged files are listed: all, those git tracks (changed, deleted, in conflict), or new ones.</summary>
    internal enum UnstagedFilter { All, Changed, New }

    private readonly List<(RadioButton Button, UnstagedFilter Filter)> _filterButtons = [];
    private UnstagedFilter _filter;
    private Control _filterRow = null!;
    private Button _stageAll = null!;
    private readonly ComboBox _repositories = new()
    {
        Name = "GitRepositories", PlaceholderText = Loc.T("Git.NoRepository"),
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private IReadOnlyList<string> _repositoryRoots = [];

    /// <summary>The last items of the list of repositories: commands (by their texts' key), never the selected repository.</summary>
    internal sealed record RepositoryCommand(string Key);

    internal static readonly RepositoryCommand CloneItem = new("Menu.File.Clone"), CheckoutItem = new("Menu.File.Checkout"), InitItem = new("Menu.File.Init");
    private readonly Dictionary<string, string> _commitMessages = new();
    private string? _selectedRoot;
    private GitStatus? _shownStatus;
    private bool _updatingRepositories;

    /// <summary>The lists are being given a new status (see <see cref="Show"/>): a selection change is not the user's.</summary>
    private bool _refilling;
    private readonly Button _branch = new()
    {
        Name = "GitBranch", FontSize = 12, Padding = new Thickness(4, 1), Background = Brushes.Transparent, Focusable = false,
    };
    private readonly TextBlock _tracking = new() { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _more = new() { Content = "…" };
    private readonly CheckBox _amend = new() { Name = "GitAmend", Content = "Amend", FontSize = 12, Margin = new Thickness(8, 0, 8, 2), MinHeight = 0 };
    private string? _amendMessage;
    private readonly TextBox _message = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 64, FontSize = 12,
        Watermark = Loc.T("Git.MessageWatermark"),
    };
    private readonly ListBox _unstaged, _staged;
    private readonly TextBlock _unstagedHeader = Header();
    private readonly TextBlock _stagedHeader = Header();
    private readonly TextBlock _info = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(8, 4) };
    private readonly Button _commit = new() { Content = Loc.T("Git.Commit"), Classes = { "accent" } };
    private readonly Button _push = new() { Content = Loc.T("Git.Push") };
    private readonly Button _pull = new() { Content = Loc.T("Git.Pull") };
    private readonly Button _log = new() { Content = Loc.T("Git.Log") };
    private readonly Button _stage = new() { Content = Loc.T("Git.StageButton"), IsEnabled = false };
    private readonly Button _unstage = new() { Content = Loc.T("Git.UnstageButton"), IsEnabled = false };
    private readonly Grid _body;
    private readonly List<(RadioButton Button, FileListMode Mode)> _modeButtons = [];
    private FileListMode _listMode = FileListMode.Folders;

    /// <summary>Folded folders, by list ("u" or "s") and path.</summary>
    private readonly HashSet<string> _folded = new(StringComparer.OrdinalIgnoreCase);

    public GitPanel()
    {
        _unstaged = List();
        _staged = List();
        SetupSvnList();
        _info.Res(TextBlock.ForegroundProperty, "DimTextBrush");
        _tracking.Res(TextBlock.ForegroundProperty, "DimTextBrush");
        ToolTip.SetTip(_branch, Loc.T("Git.BranchTip"));
        _branch.Click += (_, _) => BranchMenuRequested?.Invoke(_branch);
        ToolTip.SetTip(_more, Loc.T("Git.MoreTip"));
        _more.Click += (_, _) => MoreMenuRequested?.Invoke(_more);
        _repositories.ItemsSource = new[] { CloneItem, CheckoutItem, InitItem };
        _repositories.ItemTemplate = new FuncDataTemplate<object>((item, _) =>
        {
            if (item is RepositoryCommand { Key: var key })
            {
                // In the colour of links: a command, not one more repository.
                var command = new TextBlock { Text = Loc.T(key) }.Res(TextBlock.ForegroundProperty, "AccentTextBrush");
                ToolTip.SetTip(command, Loc.T(key + "Tip"));
                if (!ReferenceEquals(item, CloneItem)) return command;
                return new Border { Child = command, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 6, 0, 0) }.Res(Border.BorderBrushProperty, "BorderSubtleBrush");
            }
            string path = item as string ?? "";
            var label = new PathTextBlock { FullPath = path };
            ToolTip.SetTip(label, path);
            return label;
        });
        _repositories.SelectionChanged += (_, _) =>
        {
            if (_updatingRepositories) return;
            if (_repositories.SelectedItem is string root) RepositorySelected?.Invoke(root);
            else if (_repositories.SelectedItem is RepositoryCommand command)
            {
                // Chosen in the open list; the arrow keys and the wheel over the closed one only pass by, and must not open a dialog.
                bool chosen = _repositories.IsDropDownOpen;
                Dispatcher.UIThread.Post(() =>
                {
                    _updatingRepositories = true;
                    _repositories.SelectedItem = _selectedRoot;
                    _updatingRepositories = false;
                    if (!chosen) return;
                    _repositories.IsDropDownOpen = false;
                    (command == CloneItem ? CloneRequested : command == CheckoutItem ? CheckoutRequested : InitRequested)?.Invoke();
                });
            }
        };

        var rescan = new Button { Content = Loc.T("Git.Rescan") };
        ToolTip.SetTip(rescan, "F5");
        rescan.Click += (_, _) => RescanRequested?.Invoke();
        ToolTip.SetTip(_commit, "Ctrl+Enter");
        _commit.Click += (_, _) => RequestCommit();
        _push.Click += (_, _) => PushRequested?.Invoke();
        ToolTip.SetTip(_push, Loc.T("Git.PushTip"));
        _pull.Click += (_, _) => PullRequested?.Invoke();
        ToolTip.SetTip(_pull, Loc.T("Git.PullTip"));
        _log.Click += (_, _) => LogRequested?.Invoke();
        ToolTip.SetTip(_log, Loc.T("Git.LogTip"));
        // Stage / Unstage act on the files selected in the lists below.
        _stage.Click += (_, _) => { if (Rows(_unstaged) is { Count: > 0 } rows) StageRequested?.Invoke(rows); };
        ToolTip.SetTip(_stage, Loc.T("Git.StageTip"));
        _unstage.Click += (_, _) => { if (Rows(_staged) is { Count: > 0 } rows) UnstageRequested?.Invoke(rows); };
        ToolTip.SetTip(_unstage, Loc.T("Git.UnstageTip"));
        var console = new Button { Content = Loc.T("Git.Console") };
        ToolTip.SetTip(console, Loc.T("Git.ConsoleTip"));
        console.Click += (_, _) => ConsoleRequested?.Invoke();

        // How the files are listed: the first row, as in the Open files tab (by date: modified on disk; no order of opening).
        foreach (var (mode, label) in new[] { (FileListMode.Folders, "Panel.ByFolder"), (FileListMode.Name, "Panel.ByName"), (FileListMode.Modified, "Panel.ByDate") })
        {
            var option = new RadioButton { Content = Loc.T(label) };
            ToolTip.SetTip(option, Loc.T(label + "Tip"));
            option.Click += (_, _) =>
            {
                ListMode = mode;
                ListModeChanged?.Invoke(mode);
            };
            _modeButtons.Add((option, mode));
        }
        var modes = OptionBar.Row(_modeButtons.Select(x => x.Button).ToList(), ListModes);
        SetDock(modes, Dock.Top);
        Children.Add(modes);
        // The second row of options: which of the unstaged files are listed. A line parts it from the first: they are two settings.
        foreach (var filter in Enum.GetValues<UnstagedFilter>())
        {
            var option = new RadioButton { Name = "Filter" + filter };
            ToolTip.SetTip(option, Loc.T($"Git.Filter{filter}Tip"));
            option.Click += (_, _) => { _filter = filter; Fill(); };
            _filterButtons.Add((option, filter));
        }
        _filterRow = new Border { Child = OptionBar.Row(_filterButtons.Select(x => x.Button).ToList(), new WrapPanel()), BorderThickness = new Thickness(0, 1, 0, 0), Margin = new Thickness(0, 4, 0, 0) }
            .Res(Border.BorderBrushProperty, "BorderSubtleBrush");
        SetDock(_filterRow, Dock.Top);
        Children.Add(_filterRow);
        ListMode = FileListMode.Folders;

        // The repository, then the two sections, each with its own actions as a mini toolbar across the panel.
        var top = new StackPanel { Margin = new Thickness(8, 4, 8, 6), Spacing = 4 };
        top.Children.Add(_repositories);
        // The branch name is the way to change the branch (its menu).
        top.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _branch, _tracking } });
        SetDock(top, Dock.Top);
        Children.Add(top);
        // Git's own words for its commands (Stage, Commit, Push…), in every language; the tooltips explain them.
        var actions = ButtonBar.Strip([rescan, _stage, _pull, _log, _more], new WrapPanel());
        SetDock(actions, Dock.Top);
        Children.Add(actions);
        _message.Margin = new Thickness(8, 6, 8, 4);
        ToolTip.SetTip(_amend, Loc.T("Git.AmendTip"));
        _amend.IsCheckedChanged += (_, _) => OnAmendChanged();
        var commitArea = new StackPanel();
        commitArea.Children.Add(ButtonBar.Strip([_unstage, _commit, _push, console], new WrapPanel()));
        commitArea.Children.Add(_message);
        commitArea.Children.Add(_amend);
        SetDock(_info, Dock.Bottom);
        Children.Add(_info);

        // Narrower than the usual toolbar buttons, so each row fits in the default sidebar width.
        foreach (var b in new[] { rescan, _stage, _pull, _log, _more, _unstage, _commit, _push, console }) b.Padding = new Thickness(7, 0);
        // Unstaged header and list; a splitter (the two lists share the height as the user drags it); staged header,
        // its actions with the commit message, and list.
        _body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,Auto,*") };
        _stageAll = AddSection(0, _unstagedHeader, "Git.StageAll", () => StageRequested?.Invoke(Rows(_unstaged, all: true)), _unstaged);
        // Seen as the other splitters of the window are (a transparent one could not be found).
        ListsSplitter = new GridSplitter
        {
            Height = 4, ResizeDirection = GridResizeDirection.Rows, HorizontalAlignment = HorizontalAlignment.Stretch,
        }.Res(BackgroundProperty, "BorderSubtleBrush");
        ToolTip.SetTip(ListsSplitter, Loc.T("Git.SplitterTip"));
        Grid.SetRow(ListsSplitter, 2);
        _body.Children.Add(ListsSplitter);
        ListsSplitter.DragCompleted += (_, _) => ListsSplitChanged?.Invoke(ListsSplit);
        AddSection(3, _stagedHeader, "Git.UnstageAll", () => UnstageRequested?.Invoke(Rows(_staged, all: true)), _staged, commitArea);
        Children.Add(_body);

        _message.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == Shortcuts.Command) { RequestCommit(); e.Handled = true; }
        };
        KeyDown += (_, e) => { if (e.Key == Key.F5) { RescanRequested?.Invoke(); e.Handled = true; } };
        Show(null);
    }

    public event Action? RescanRequested;
    public event Action? CloneRequested;
    public event Action? InitRequested;

    /// <summary>The history of one file or folder (a path in the repository).</summary>
    public event Action<string>? PathLogRequested;
    public event Action<GitRow>? BlameRequested;
    public event Action? CheckoutRequested;
    public event Action<string>? RepositorySelected;
    public event Action<string, bool>? CommitRequested;

    /// <summary>"Amend" was ticked: the window answers with <see cref="FillAmendMessage"/>.</summary>
    public event Action? AmendRequested;
    public event Action? PushRequested;
    public event Action? PullRequested;
    public event Action<Control>? BranchMenuRequested;
    public event Action<Control>? MoreMenuRequested;
    public event Action? LogRequested;
    public event Action? ConsoleRequested;
    public event Action<GitRow>? ShowChangesRequested;
    public event Action<GitRow>? OpenRequested;

    /// <summary>"Open file": the file opened as one of the open files, not only for a look.</summary>
    public event Action<GitRow>? KeepRequested;

    /// <summary>The user chose how the files are listed.</summary>
    public event Action<FileListMode>? ListModeChanged;

    /// <summary>The user moved the splitter between the two lists (<see cref="ListsSplit"/>).</summary>
    public event Action<double>? ListsSplitChanged;

    /// <summary>The splitter between the two lists (tests).</summary>
    internal GridSplitter ListsSplitter { get; }

    /// <summary>The unstaged list's share of the height the two lists have (0.1–0.9; 0.5 by default).</summary>
    public double ListsSplit
    {
        get
        {
            if (_svn) return _gitListsSplit;
            double upper = _body.RowDefinitions[1].Height.Value, lower = _body.RowDefinitions[5].Height.Value;
            return upper + lower > 0 ? upper / (upper + lower) : 0.5;
        }
        set
        {
            value = double.IsFinite(value) ? Math.Clamp(value, 0.1, 0.9) : 0.5;
            _gitListsSplit = value;
            if (_svn) return; // one list
            _body.RowDefinitions[1].Height = new GridLength(value, GridUnitType.Star);
            _body.RowDefinitions[5].Height = new GridLength(1 - value, GridUnitType.Star);
        }
    }

    /// <summary>The options of how the files are listed (tests).</summary>
    internal WrapPanel ListModes { get; } = new();

    /// <summary>How the files are listed: by folder (a tree), by name or by date (flat).</summary>
    public FileListMode ListMode
    {
        get => _listMode;
        set
        {
            if (value is not (FileListMode.Folders or FileListMode.Name or FileListMode.Modified)) value = FileListMode.Folders;
            foreach (var (button, mode) in _modeButtons) button.IsChecked = mode == value;
            if (_listMode == value) return;
            _listMode = value;
            Fill();
        }
    }
    public event Action<IReadOnlyList<GitRow>>? StageRequested;
    public event Action<IReadOnlyList<GitRow>>? UnstageRequested;
    public event Action<IReadOnlyList<GitRow>>? DiscardRequested;

    /// <summary>Delete the rows' files from disk.</summary>
    public event Action<IReadOnlyList<GitRow>>? DeleteRequested;

    public string CommitMessage { get => _message.Text ?? ""; set => _message.Text = value; }

    public string? Root { get; private set; }

    public void SetRepositories(IReadOnlyList<string> roots, string? selected)
    {
        if (_selectedRoot != selected)
        {
            Amend = false;
            if (_selectedRoot is { } previous) _commitMessages[previous] = CommitMessage;
            _selectedRoot = selected;
            CommitMessage = selected is null ? "" : _commitMessages.GetValueOrDefault(selected, "");
            _info.Text = "";
            _filter = UnstagedFilter.All;
        }
        _updatingRepositories = true;
        if (!_repositoryRoots.SequenceEqual(roots))
        {
            _repositoryRoots = roots;
            _repositories.ItemsSource = new List<object>(roots) { CloneItem, CheckoutItem, InitItem };
        }
        _repositories.SelectedItem = selected;
        ToolTip.SetTip(_repositories, selected);
        _updatingRepositories = false;
    }

    /// <summary>Shows the status of the selected repository, when available.</summary>
    public void Show(GitStatus? status, string? info = null)
    {
        if (status is not null && ReferenceEquals(status, _shownStatus) && info is null) return;
        if (_shownStatus is null && status is not null) _info.Text = "";
        _shownStatus = status;
        Root = status?.Root;
        if (_linesRoot != Root) { _lines = null; _linesRoot = null; }
        ShowAsSvn(status?.IsSvn == true);
        _body.IsVisible = status is not null;
        UpdateCommitButton();
        _push.IsEnabled = _pull.IsEnabled = _log.IsEnabled = _more.IsEnabled = status is not null;
        _branch.IsVisible = status is not null;
        if (status is null)
        {
            _tracking.Text = "";
            _unstaged.ItemsSource = _staged.ItemsSource = null;
            _info.Text = info ?? "";
            return;
        }
        string tracking = status.IsSvn ? "r" + status.Revision
            : status.InProgress != GitOperation.None ? Loc.T("Git.OperationInProgress", GitService.CommandOf(status.InProgress))
            : !status.HasUpstream ? Loc.T("Git.NoUpstream")
            : status.Ahead == 0 && status.Behind == 0 ? Loc.T("Git.UpToDate")
            : $"↑{status.Ahead} ↓{status.Behind}";
        // A TextBlock: an underscore in a branch name is not an access key.
        _branch.Content = new TextBlock { Text = status.IsSvn ? status.Branch : $"⎇ {status.Branch} ▾", TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170 };
        _tracking.Text = tracking;
        Fill();
        if (info is not null) _info.Text = info;
    }

    private LineCounts? _lines;
    private string? _linesRoot;

    /// <summary>
    /// The lines added and removed in the files of the lists (null: not shown). They come after the list: the rows stay, only their
    /// numbers change. The ones before stay until then, or they would blink with every change on the disk.
    /// </summary>
    public void ShowLines(string? root, LineCounts? lines)
    {
        if (lines is not null && root != Root) return;
        (_linesRoot, _lines) = (root, lines);
        foreach (var list in new[] { _unstaged, _staged })
            foreach (var cell in list.GetVisualDescendants().OfType<TextBlock>())
                if (cell is { Name: LinesCell, Tag: GitRow row }) SetLines(cell, row);
    }

    private const string LinesCell = "Lines";

    private void SetLines(TextBlock cell, GitRow row)
    {
        cell.Inlines!.Clear();
        var count = _lines?.Of(row.Entry, row.Staged) ?? default;
        if (count.Added > 0) cell.Inlines.Add(new Avalonia.Controls.Documents.Run("+" + count.Added).Res(Avalonia.Controls.Documents.TextElement.ForegroundProperty, "GitAddedBrush"));
        if (count is { Added: > 0, Removed: > 0 }) cell.Inlines.Add(new Avalonia.Controls.Documents.Run(" "));
        if (count.Removed > 0) cell.Inlines.Add(new Avalonia.Controls.Documents.Run("−" + count.Removed).Res(Avalonia.Controls.Documents.TextElement.ForegroundProperty, "GitDeletedBrush"));
        cell.IsVisible = count != default;
    }

    /// <summary>Fills both lists from the shown status, as <see cref="ListMode"/> says.</summary>
    private void Fill()
    {
        if (_shownStatus is not { } status) return;
        if (status.IsSvn) { FillSvn(status); return; }
        var unstaged = status.Entries.Where(e => e.HasUnstaged).Select(e => new GitRow(e, false)).ToList();
        var staged = status.Entries.Where(e => e.HasStaged).Select(e => new GitRow(e, true)).ToList();
        // With one kind only there is nothing to choose and the filter is off: it never leaves an empty list, and does not
        // hide files by itself when the other kind comes back. The row stays, or everything under it would jump.
        int created = unstaged.Count(r => r.Entry.IsUntracked), all = unstaged.Count;
        bool both = created > 0 && created < all;
        if (!both) _filter = UnstagedFilter.All;
        foreach (var (button, filter) in _filterButtons)
        {
            button.IsChecked = filter == _filter;
            button.IsEnabled = both || filter == UnstagedFilter.All;
            button.Content = filter switch
            {
                UnstagedFilter.Changed => Loc.T("Git.FilterChanged", all - created),
                UnstagedFilter.New => Loc.T("Git.FilterNew", created),
                _ => Loc.T("Git.FilterAll"),
            };
        }
        unstaged.RemoveAll(r => !Listed(r.Entry));
        _stageAll.Content = Loc.T(_filter switch { UnstagedFilter.Changed => "Git.StageAllChanged", UnstagedFilter.New => "Git.StageAllNew", _ => "Git.StageAll" });
        // Rows are records: a rescan's equal row is selected again by the list, which is not a click. Showing its
        // changes again brought back a comparison the user had left (another file opened, the diff closed).
        _refilling = true;
        try
        {
            _unstaged.ItemsSource = Items(unstaged, "u");
            _staged.ItemsSource = Items(staged, "s");
        }
        finally { _refilling = false; }
        _unstagedHeader.Text = Loc.T("Git.Unstaged", all);
        _stagedHeader.Text = Loc.T("Git.Staged", staged.Count);
        UpdateStageButtons();
    }

    private bool Listed(GitEntry e) => _filter == UnstagedFilter.All || e.IsUntracked == (_filter == UnstagedFilter.New);

    /// <summary>The items of a list: its rows by name or by date, or a tree of folders (folded ones without their files).</summary>
    private List<object> Items(List<GitRow> rows, string list)
    {
        var byName = StringComparer.OrdinalIgnoreCase;
        if (_listMode == FileListMode.Name)
            return rows.OrderBy(r => r.Name, byName).ThenBy(r => r.Folder, byName).Cast<object>().ToList();
        if (_listMode == FileListMode.Modified)
        {
            static DateTime Written(GitRow r) => File.Exists(r.Entry.FullPath) ? File.GetLastWriteTimeUtc(r.Entry.FullPath) : DateTime.MinValue;
            return rows.OrderByDescending(Written).ThenBy(r => r.Name, byName).Cast<object>().ToList();
        }

        // By folder: each folder with changed files is a node; a folder inside another such folder is nested in it and
        // named relative to it, as the groups of the open files are.
        var root = new FolderNode("", "");
        var nodes = new Dictionary<string, FolderNode>(byName) { [""] = root };
        foreach (string folder in rows.Select(r => r.Folder).Where(f => f.Length > 0).Distinct(byName).Order(byName))
        {
            var parent = nodes.Values.Where(n => n.Path.Length > 0 && folder.StartsWith(n.Path + "/", StringComparison.OrdinalIgnoreCase))
                .MaxBy(n => n.Path.Length) ?? root;
            var node = new FolderNode(folder, parent == root ? folder : folder[(parent.Path.Length + 1)..]);
            parent.Children.Add(node);
            nodes[folder] = node;
        }
        foreach (var row in rows) nodes[row.Folder].Files.Add(row);
        var items = new List<object>();
        void Add(FolderNode node, int depth)
        {
            foreach (var child in node.Children.OrderBy(c => c.Display, byName))
            {
                bool expanded = !_folded.Contains(list + child.Path);
                items.Add(new GitFolderRow(child.Path, child.Display, depth, child.Count, expanded) { Group = list });
                if (expanded) Add(child, depth + 1);
            }
            foreach (var row in node.Files.OrderBy(r => r.Name, byName)) items.Add(row with { Depth = depth });
        }
        Add(root, 0);
        return items;
    }

    private sealed class FolderNode(string path, string display)
    {
        public string Path { get; } = path;
        public string Display { get; } = display;
        public List<FolderNode> Children { get; } = [];
        public List<GitRow> Files { get; } = [];
        public int Count => Files.Count + Children.Sum(c => c.Count);
    }

    private void ToggleFolder(GitFolderRow folder)
    {
        string key = folder.Group + folder.Path;
        if (!_folded.Remove(key)) _folded.Add(key);
        Fill();
    }

    /// <summary>The next commit replaces the last one.</summary>
    public bool Amend { get => _amend.IsChecked == true; set => _amend.IsChecked = value; }

    /// <summary>The last commit's message, to be edited; a message already typed stays.</summary>
    public void FillAmendMessage(string message)
    {
        if (!Amend || CommitMessage.Trim().Length > 0) return;
        _amendMessage = message;
        CommitMessage = message;
    }

    private void OnAmendChanged()
    {
        UpdateCommitButton();
        if (Amend) { AmendRequested?.Invoke(); return; }
        // Unticked: the old message goes away again, unless it was edited.
        if (_amendMessage is not null && CommitMessage == _amendMessage) CommitMessage = "";
        _amendMessage = null;
    }

    private void UpdateCommitButton() =>
        _commit.IsEnabled = _shownStatus is { } s && (s.IsSvn ? Chosen.Count > 0 : Amend || s.Entries.Any(e => e.HasStaged));

    public void SetInfo(string root, string text)
    {
        if (_selectedRoot == root) _info.Text = text;
    }

    public void ClearCommitMessage(string root, string committed)
    {
        if (_selectedRoot == root)
        {
            if (CommitMessage.Trim() == committed) CommitMessage = "";
        }
        else if (_commitMessages.TryGetValue(root, out string? draft) && draft.Trim() == committed)
            _commitMessages.Remove(root);
    }

    private void UpdateStageButtons()
    {
        _stage.IsEnabled = Rows(_unstaged).Count > 0;
        _unstage.IsEnabled = Rows(_staged).Count > 0;
    }

    /// <summary>"Preview file" on a row (its menu item, a double click): the file for a look, not one of the open files.</summary>
    internal void RequestOpen(GitRow row) => OpenRequested?.Invoke(row);

    /// <summary>"Open file" on a row (its menu item): the file becomes one of the open files.</summary>
    internal void RequestKeep(GitRow row) => KeepRequested?.Invoke(row);

    /// <summary>Selects rows of a list (tests).</summary>
    internal void SelectRows(bool staged, Func<GitRow, bool> which)
    {
        var list = staged ? _staged : _unstaged;
        list.SelectedItems?.Clear();
        foreach (var r in AllRows(list)) if (which(r)) list.SelectedItems?.Add(r);
    }

    internal Button StageButton => _stage;
    internal Button UnstageButton => _unstage;
    internal string BranchText => $"{(_branch.Content as TextBlock)?.Text} {_tracking.Text}";

    public void FocusMessage() => _message.Focus();

    private void RequestCommit()
    {
        if (string.IsNullOrWhiteSpace(CommitMessage)) { _message.Focus(); _info.Text = Loc.T("Git.MessageRequired"); return; }
        if (!_commit.IsEnabled) { _info.Text = Loc.T(_svn ? "Svn.NothingChosen" : "Git.NothingStaged"); return; }
        CommitRequested?.Invoke(CommitMessage.Trim(), Amend);
    }

    /// <summary>The selected rows of a list (folders are not rows), or all its rows; "all" includes those in folded folders, not those the filter hides.</summary>
    private IReadOnlyList<GitRow> Rows(ListBox list, bool all = false)
    {
        if (!all) return list.SelectedItems?.OfType<GitRow>().ToList() ?? [];
        bool staged = ReferenceEquals(list, _staged);
        return _shownStatus?.Entries.Where(e => staged ? e.HasStaged : e.HasUnstaged && Listed(e)).Select(e => new GitRow(e, staged)).ToList() ?? [];
    }

    /// <summary>The rows a list shows.</summary>
    internal static IEnumerable<GitRow> AllRows(ListBox list) =>
        (list.ItemsSource as System.Collections.IEnumerable)?.OfType<GitRow>() ?? [];

    /// <summary>A header with its "all" button (returned), the tools and the list.</summary>
    private Button AddSection(int row, TextBlock header, string allKey, Action all, ListBox list, Control? tools = null)
    {
        var allButton = new Button { Content = Loc.T(allKey), FontSize = 11, Padding = new Thickness(6, 1), Background = Brushes.Transparent };
        allButton.Click += (_, _) => all();
        var head = new DockPanel { Margin = new Thickness(8, 6, 4, 2) };
        SetDock(allButton, Dock.Right);
        head.Children.Add(allButton);
        head.Children.Add(header);
        Grid.SetRow(head, row);
        if (tools is not null)
        {
            Grid.SetRow(tools, row + 1);
            _body.Children.Add(tools);
        }
        Grid.SetRow(list, tools is null ? row + 1 : row + 2);
        _body.Children.Add(head);
        _body.Children.Add(list);

        bool staged = ReferenceEquals(list, _staged);
        // A right click selects the row for its menu, and does nothing else: showing its changes took the focus to
        // the comparison, which closed the menu as it opened (user's report).
        bool rightClick = false;
        // The folder a right click was on: its menu stages (or unstages) the whole folder.
        GitFolderRow? clickedFolder = null;
        list.AddHandler(PointerPressedEvent, (_, e) =>
        {
            rightClick = !e.GetCurrentPoint(list).Properties.IsLeftButtonPressed;
            clickedFolder = rightClick
                ? (e.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.Content as GitFolderRow
                : null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.AddHandler(KeyDownEvent, (_, _) => { rightClick = false; clickedFolder = null; }, RoutingStrategies.Tunnel, handledEventsToo: true);
        list.SelectionChanged += (_, e) =>
        {
            if (e.AddedItems.OfType<SvnGroupRow>().FirstOrDefault() is { } heading)
            {
                Dispatcher.UIThread.Post(() => list.SelectedItems?.Remove(heading));
                return;
            }
            // A folder is not a file to select: a click on it folds or unfolds it.
            if (e.AddedItems.OfType<GitFolderRow>().FirstOrDefault() is { } folder)
            {
                bool click = !_refilling && !rightClick;
                Dispatcher.UIThread.Post(() =>
                {
                    list.SelectedItems?.Remove(folder);
                    if (click) ToggleFolder(folder);
                });
                return;
            }
            UpdateStageButtons();
            if (!_refilling && !rightClick && list.SelectedItems?.Count == 1 && list.SelectedItem is GitRow r) ShowChangesRequested?.Invoke(r);
        };
        list.DoubleTapped += (_, _) => { if (list.SelectedItem is GitRow r) RequestOpen(r); };
        var menu = new ContextMenu();
        menu.Opening += (_, e) =>
        {
            menu.Items.Clear();
            MenuItem M(string key, Action a) { var m = new MenuItem { Header = Loc.T(key) }; m.Click += (_, _) => a(); return m; }
            if (clickedFolder is { } folder)
            {
                var inFolder = Rows(list, all: true)
                    .Where(r => r.Folder.Equals(folder.Path, StringComparison.OrdinalIgnoreCase)
                        || r.Folder.StartsWith(folder.Path + "/", StringComparison.OrdinalIgnoreCase)).ToList();
                if (inFolder.Count > 0 && !_svn) // svn: its box does it
                {
                    menu.Items.Add(staged
                        ? M("Git.UnstageFolder", () => UnstageRequested?.Invoke(inFolder))
                        : M("Git.StageFolder", () => StageRequested?.Invoke(inFolder)));
                    menu.Items.Add(new Separator());
                }
                menu.Items.Add(M("Git.FolderLog", () => PathLogRequested?.Invoke(folder.Path)));
                return;
            }
            var rows = Rows(list);
            // An empty menu opened as a thin line, a black stroke beside the folder (user's report).
            if (rows.Count == 0) { e.Cancel = true; return; }
            if (_svn)
            {
                if (rows.All(r => r.Entry.IsUntracked)) menu.Items.Add(M("Svn.Add", () => StageRequested?.Invoke(rows)));
                if (rows.Any(r => r.Entry.IsConflict)) menu.Items.Add(M("Svn.MarkResolved", () => ResolveRequested?.Invoke(rows.Where(r => r.Entry.IsConflict).ToList())));
            }
            else if (rows[0].Staged) menu.Items.Add(M("Git.Unstage", () => UnstageRequested?.Invoke(rows)));
            else menu.Items.Add(M(rows.All(r => r.Entry.IsUntracked) ? "Git.Add" : "Git.Stage", () => StageRequested?.Invoke(rows)));
            // Of several rows, those it can bring back: one in conflict made git refuse them all.
            var discarded = rows.Where(r => !r.Staged && (_svn ? !r.Entry.IsUntracked : r.Entry.CanDiscard)).ToList();
            if (discarded.Count > 0) menu.Items.Add(M("Git.Discard", () => DiscardRequested?.Invoke(discarded)));
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            menu.Items.Add(M("Git.ShowChanges", () => ShowChangesRequested?.Invoke(rows[0])));
            // "Preview" is for a look (as a click shows a file); "Open" makes it one of the open files (user's naming:
            // "Open file" next to "Add to Open files" read as the same thing twice).
            menu.Items.Add(M("Git.PeekFile", () => RequestOpen(rows[0])).AsDefault());
            if (File.Exists(rows[0].Entry.FullPath)) menu.Items.Add(M("Git.OpenFile", () => RequestKeep(rows[0])));
            if (rows is [{ Entry: { IsUntracked: false } entry } one])
            {
                menu.Items.Add(new Separator());
                // A file renamed since the last commit has its history under the old name.
                menu.Items.Add(M(entry.IsDirectory ? "Git.FolderLog" : "Git.FileRepoLog", () => PathLogRequested?.Invoke(entry.OriginalPath ?? entry.RelativePath)));
                if (!entry.IsDirectory && File.Exists(entry.FullPath)) menu.Items.Add(M("Git.Blame", () => BlameRequested?.Invoke(one)));
            }
            // The files themselves, from disk (an untracked file has no other way out of the list).
            var onDisk = rows.Where(r => File.Exists(r.Entry.FullPath)).ToList();
            if (onDisk.Count > 0)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(M("Panel.DeleteFile", () => DeleteRequested?.Invoke(onDisk)));
            }
        };
        list.ContextMenu = menu;
        return allButton;
    }

    private static TextBlock Header() => new() { FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    /// <summary>Indentation of one level of the folder tree, and the room of a folder's arrow: as in the open files' tree.</summary>
    private const double Indent = 16, ArrowRoom = 24;

    /// <summary>A path as the open files' tree shows it (with the system's separator; git writes '/').</summary>
    private static string Shown(string path) => path.Replace('/', System.IO.Path.DirectorySeparatorChar);

    /// <summary>
    /// The lists look as the open files' tree (by folder) and lists (by name, by date) do: the same arrows, indents,
    /// row height and fonts, the file's name in the colour of its state and the state's letter on the right. A folder
    /// shows how many changed files it has (also when folded).
    /// </summary>
    private ListBox List()
    {
        var list = new ListBox
        {
            Background = Brushes.Transparent,
            SelectionMode = SelectionMode.Multiple,
            ItemTemplate = new FuncDataTemplate<object?>((item, _) =>
            {
                if (item is GitFolderRow f)
                {
                    // The arrow of the Open files tree (Styles.axaml): they differed in shape and size (user's report).
                    var arrow = new Avalonia.Controls.Shapes.Path
                    {
                        StrokeThickness = 1.3, Width = 12, Height = 12,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    }.Res(Avalonia.Controls.Shapes.Shape.StrokeProperty, "DimTextBrush")
                     .Res(Avalonia.Controls.Shapes.Path.DataProperty, f.Expanded ? "TreeArrowExpanded" : "TreeArrowCollapsed");
                    var arrowBox = new Border { Width = ArrowRoom, Child = arrow };
                    var count = new TextBlock { Text = f.Count.ToString(), FontSize = 11, Margin = new Thickness(6, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center }
                        .Res(TextBlock.ForegroundProperty, "DimTextBrush");
                    var label = new PathTextBlock { FullPath = Shown(f.Display), FontSize = 12, VerticalAlignment = VerticalAlignment.Center }
                        .Res(TextBlock.ForegroundProperty, "DimTextBrush");
                    var head = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(f.Depth * Indent, 0, 0, 0) };
                    SetDock(arrowBox, Dock.Left);
                    SetDock(count, Dock.Right);
                    head.Children.Add(arrowBox);
                    if (_svn) AddBox(head, f); // in the column of the files' boxes
                    head.Children.Add(count);
                    head.Children.Add(label);
                    ToolTip.SetTip(head, Shown(f.Path));
                    return head;
                }
                if (item is SvnGroupRow g)
                {
                    var title = new TextBlock { Text = g.Title, FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                    var heading = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(0, 3, 0, 1) };
                    AddBox(heading, g);
                    heading.Children.Add(title);
                    return heading;
                }
                if (item is not GitRow r) return new TextBlock();
                var letter = new TextBlock
                {
                    Text = r.Letter, FontWeight = FontWeight.SemiBold, FontSize = 11, MinWidth = 22, TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                }.Res(TextBlock.ForegroundProperty, r.BrushKey);
                var name = new TextBlock { Text = r.Name, FontSize = 13, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }
                    .Res(TextBlock.ForegroundProperty, r.BrushKey);
                // In the tree a file is lined up with the names of the folders beside it (past their arrows); a flat
                // list names the folder after the file.
                var row = new DockPanel { Background = Brushes.Transparent, Margin = new Thickness(r.Depth < 0 ? 0 : r.Depth * Indent + ArrowRoom, 0, 0, 0) };
                SetDock(letter, Dock.Right);
                row.Children.Add(letter);
                if (_svn) AddBox(row, r);
                var lines = new TextBlock { Name = LinesCell, Tag = r, FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                SetLines(lines, r);
                SetDock(lines, Dock.Right);
                row.Children.Add(lines);
                if (r.InPart)
                {
                    // Otherwise the same file in both lists is a riddle, and a part left out of the commit a surprise.
                    var part = new TextBlock { Text = Loc.T("Git.Partly"), FontSize = 11, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }
                        .Res(TextBlock.ForegroundProperty, "DimTextBrush");
                    ToolTip.SetTip(part, Loc.T("Git.PartlyTip"));
                    SetDock(part, Dock.Right);
                    row.Children.Add(part);
                }
                if (r.Depth < 0)
                {
                    SetDock(name, Dock.Left);
                    row.Children.Add(name);
                    row.Children.Add(new PathTextBlock { FullPath = Shown(r.Folder), FontSize = 11, VerticalAlignment = VerticalAlignment.Center }
                        .Res(TextBlock.ForegroundProperty, "DimTextBrush"));
                }
                else row.Children.Add(name);
                ToolTip.SetTip(row, $"{Shown(r.Entry.RelativePath)} — {Loc.T(r.StatusKey)}");
                return row;
            }),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(ListBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ListBoxItem.PaddingProperty, new Thickness(4, 0)),
                new Setter(ListBoxItem.MinHeightProperty, 22.0),
            },
        });
        return list;
    }
}
