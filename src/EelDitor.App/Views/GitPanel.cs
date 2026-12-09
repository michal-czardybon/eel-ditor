using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using EelDitor.App.Services;
using EelDitor.Core.Git;

namespace EelDitor.App.Views;

/// <summary>A changed file in one of the two lists of the git panel.</summary>
public sealed record GitRow(GitEntry Entry, bool Staged)
{
    public char State => Staged ? Entry.Index : Entry.IsUntracked ? '?' : Entry.IsConflict ? 'U' : Entry.WorkTree;

    /// <summary>VS Code style letter: U = untracked (new), C = conflict.</summary>
    public string Letter => State switch { '?' => "U", 'U' => "C", var c => c.ToString() };

    public string Name => Path.GetFileName(Entry.RelativePath);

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

/// <summary>
/// Sidebar tab with the git changes of the repository of the current file: unstaged and staged lists
/// (click shows the change in the comparison view). Each list has the actions that belong to it above it; the commit
/// message and Commit / Push are in the staged section.
/// </summary>
public sealed class GitPanel : DockPanel
{
    private readonly ComboBox _repositories = new()
    {
        Name = "GitRepositories", PlaceholderText = Loc.T("Git.NoRepository"),
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };
    private IReadOnlyList<string> _repositoryRoots = [];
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
    private readonly ListBox _unstaged = List();
    private readonly ListBox _staged = List();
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

    public GitPanel()
    {
        _info.Res(TextBlock.ForegroundProperty, "DimTextBrush");
        _tracking.Res(TextBlock.ForegroundProperty, "DimTextBrush");
        ToolTip.SetTip(_branch, Loc.T("Git.BranchTip"));
        _branch.Click += (_, _) => BranchMenuRequested?.Invoke(_branch);
        ToolTip.SetTip(_more, Loc.T("Git.MoreTip"));
        _more.Click += (_, _) => MoreMenuRequested?.Invoke(_more);
        _repositories.ItemTemplate = new FuncDataTemplate<string>((path, _) =>
        {
            var label = new PathTextBlock { FullPath = path };
            ToolTip.SetTip(label, path);
            return label;
        });
        _repositories.SelectionChanged += (_, _) =>
        {
            if (!_updatingRepositories && _repositories.SelectedItem is string root) RepositorySelected?.Invoke(root);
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

        // The repository, then the two sections, each with its own actions as a mini toolbar across the panel.
        var top = new StackPanel { Margin = new Thickness(8, 8, 8, 6), Spacing = 4 };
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
        // Unstaged header and list; staged header, its actions with the commit message, and list.
        _body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,*") };
        AddSection(0, _unstagedHeader, "Git.StageAll", () => StageRequested?.Invoke(Rows(_unstaged, all: true)), _unstaged);
        AddSection(2, _stagedHeader, "Git.UnstageAll", () => UnstageRequested?.Invoke(Rows(_staged, all: true)), _staged, commitArea);
        Children.Add(_body);

        _message.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.Control) { RequestCommit(); e.Handled = true; }
        };
        KeyDown += (_, e) => { if (e.Key == Key.F5) { RescanRequested?.Invoke(); e.Handled = true; } };
        Show(null);
    }

    public event Action? RescanRequested;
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
        }
        _updatingRepositories = true;
        if (!_repositoryRoots.SequenceEqual(roots))
        {
            _repositoryRoots = roots;
            _repositories.ItemsSource = roots;
        }
        _repositories.SelectedItem = selected;
        _repositories.IsEnabled = roots.Count > 0;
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
        string tracking = status.InProgress == GitOperation.Merge ? Loc.T("Git.MergeInProgress")
            : status.InProgress == GitOperation.Rebase ? Loc.T("Git.RebaseInProgress")
            : !status.HasUpstream ? Loc.T("Git.NoUpstream")
            : status.Ahead == 0 && status.Behind == 0 ? Loc.T("Git.UpToDate")
            : $"↑{status.Ahead} ↓{status.Behind}";
        // A TextBlock: an underscore in a branch name is not an access key.
        _branch.Content = new TextBlock { Text = $"⎇ {status.Branch} ▾" };
        _tracking.Text = tracking;
        var unstaged = status.Entries.Where(e => e.HasUnstaged).Select(e => new GitRow(e, false)).ToList();
        var staged = status.Entries.Where(e => e.HasStaged).Select(e => new GitRow(e, true)).ToList();
        // Rows are records: a rescan's equal row is selected again by the list, which is not a click. Showing its
        // changes again brought back a comparison the user had left (another file opened, the diff closed).
        _refilling = true;
        try
        {
            _unstaged.ItemsSource = unstaged;
            _staged.ItemsSource = staged;
        }
        finally { _refilling = false; }
        _unstagedHeader.Text = Loc.T("Git.Unstaged", unstaged.Count);
        _stagedHeader.Text = Loc.T("Git.Staged", staged.Count);
        UpdateStageButtons();
        if (info is not null) _info.Text = info;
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
        _commit.IsEnabled = _shownStatus is { } s && (Amend || s.Entries.Any(e => e.HasStaged));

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
        _stage.IsEnabled = _unstaged.SelectedItems?.Count > 0;
        _unstage.IsEnabled = _staged.SelectedItems?.Count > 0;
    }

    /// <summary>Selects rows of a list (tests).</summary>
    /// <summary>"Open file" on a row (its menu item, a double click).</summary>
    internal void RequestOpen(GitRow row) => OpenRequested?.Invoke(row);

    internal void SelectRows(bool staged, Func<GitRow, bool> which)
    {
        var list = staged ? _staged : _unstaged;
        list.SelectedItems?.Clear();
        foreach (var r in (list.ItemsSource as IEnumerable<GitRow>) ?? []) if (which(r)) list.SelectedItems?.Add(r);
    }

    internal Button StageButton => _stage;
    internal Button UnstageButton => _unstage;
    internal string BranchText => $"{(_branch.Content as TextBlock)?.Text} {_tracking.Text}";

    public void FocusMessage() => _message.Focus();

    private void RequestCommit()
    {
        if (string.IsNullOrWhiteSpace(CommitMessage)) { _message.Focus(); _info.Text = Loc.T("Git.MessageRequired"); return; }
        if (!_commit.IsEnabled) { _info.Text = Loc.T("Git.NothingStaged"); return; }
        CommitRequested?.Invoke(CommitMessage.Trim(), Amend);
    }

    private static IReadOnlyList<GitRow> Rows(ListBox list, bool all = false) =>
        all ? (list.ItemsSource as IEnumerable<GitRow>)?.ToList() ?? [] : list.SelectedItems?.OfType<GitRow>().ToList() ?? [];

    private void AddSection(int row, TextBlock header, string allKey, Action all, ListBox list, Control? tools = null)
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

        list.SelectionChanged += (_, _) =>
        {
            UpdateStageButtons();
            if (!_refilling && list.SelectedItems?.Count == 1 && list.SelectedItem is GitRow r) ShowChangesRequested?.Invoke(r);
        };
        list.DoubleTapped += (_, _) => { if (list.SelectedItem is GitRow r) RequestOpen(r); };
        var menu = new ContextMenu();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            var rows = Rows(list);
            if (rows.Count == 0) return;
            MenuItem M(string key, Action a) { var m = new MenuItem { Header = Loc.T(key) }; m.Click += (_, _) => a(); return m; }
            if (rows[0].Staged) menu.Items.Add(M("Git.Unstage", () => UnstageRequested?.Invoke(rows)));
            else menu.Items.Add(M(rows.All(r => r.Entry.IsUntracked) ? "Git.Add" : "Git.Stage", () => StageRequested?.Invoke(rows)));
            if (!rows[0].Staged && rows.Any(r => !r.Entry.IsUntracked))
                menu.Items.Add(M("Git.Discard", () => DiscardRequested?.Invoke(rows.Where(r => !r.Entry.IsUntracked).ToList())));
            menu.Items.Add(new Separator());
            menu.Items.Add(M("Git.ShowChanges", () => ShowChangesRequested?.Invoke(rows[0])));
            menu.Items.Add(M("Git.OpenFile", () => RequestOpen(rows[0])));
            // The files themselves, from disk (an untracked file has no other way out of the list).
            var onDisk = rows.Where(r => File.Exists(r.Entry.FullPath)).ToList();
            if (onDisk.Count > 0)
            {
                menu.Items.Add(new Separator());
                menu.Items.Add(M("Panel.DeleteFile", () => DeleteRequested?.Invoke(onDisk)));
            }
        };
        list.ContextMenu = menu;
    }

    private static TextBlock Header() => new() { FontSize = 12, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    private static ListBox List() => new()
    {
        Background = Brushes.Transparent,
        SelectionMode = SelectionMode.Multiple,
        ItemTemplate = new FuncDataTemplate<GitRow?>((r, _) =>
        {
            if (r is null) return new TextBlock();
            var letter = new TextBlock { Text = r.Letter, FontWeight = FontWeight.SemiBold, Width = 16, FontSize = 12 }.Res(TextBlock.ForegroundProperty, r.BrushKey);
            var name = new TextBlock { Text = r.Name, FontSize = 12, Margin = new Thickness(0, 0, 6, 0) };
            var folder = new PathTextBlock { FullPath = r.Folder, FontSize = 11, VerticalAlignment = VerticalAlignment.Center }
                .Res(TextBlock.ForegroundProperty, "DimTextBrush");
            var row = new DockPanel { Background = Brushes.Transparent };
            SetDock(letter, Dock.Left);
            SetDock(name, Dock.Left);
            row.Children.Add(letter);
            row.Children.Add(name);
            row.Children.Add(folder);
            ToolTip.SetTip(row, $"{r.Entry.RelativePath} — {Loc.T(r.StatusKey)}");
            return row;
        }),
    };
}
