using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Interactivity;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Files;
using EelDitor.Core.Git;
using EelDitor.Core.Svn;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

public partial class MainWindow
{
    private GitPanel? _gitPanel;
    private GitLogWindow? _gitLog;
    private DocumentMap? _documentMap;
    private static readonly StringComparison RepositoryComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    private static readonly StringComparer RepositoryComparer = StringComparer.FromComparison(RepositoryComparison);
    private readonly Dictionary<string, int> _gitScans = new(RepositoryComparer);
    private int _gitScanVersion;
    private string? _selectedGitRoot, _launchedGitRoot;

    private static string? RequestedGitRoot(IEnumerable<string> targets)
    {
        string? target = targets.LastOrDefault(arg => arg.StartsWith(SingleInstance.GitArgumentPrefix, StringComparison.Ordinal));
        if (target is null) return null;
        string directory = target[SingleInstance.GitArgumentPrefix.Length..];
        return Directory.Exists(directory) ? Repositories.FindRoot(directory) : null;
    }

    /// <summary>Creates the sidebar tabs' content: the document map under the file tree and the git panel.</summary>
    private void SetupSidebar()
    {
        SetupFileListModes();
        EditorDocument.ShowSizes = _settings.ShowFileSizes;
        _documentMap = new DocumentMap(Editor);
        _documentMap.ApplyPalette(Palette);
        MapHost.Child = _documentMap;
        SetupOutline();
        FilterBox.Watermark = FilterHint;

        var panel = _gitPanel = new GitPanel
        {
            ListMode = Enum.TryParse<FileListMode>(_settings.GitListMode, out var gitMode) ? gitMode : FileListMode.Folders,
            ListsSplit = _settings.GitListsSplit,
        };
        panel.ListModeChanged += mode => _settings.GitListMode = mode.ToString();
        panel.ListsSplitChanged += split => _settings.GitListsSplit = split;
        panel.RescanRequested += () => UpdateGitPanel(rescan: true);
        panel.CloneRequested += () => CloneAsync().Watch();
        panel.InitRequested += () => InitRepositoryAsync().Watch();
        panel.RepositorySelected += root =>
        {
            _selectedGitRoot = root;
            if (_gitWindow) { _launchedGitRoot = root; UpdateRepositoryMode(); ShowFilesTree(root); }
            UpdateGitPanel(rescan: true);
        };
        panel.StageRequested += rows => (panel.Root is { } root && Repositories.IsSvn(root) ? SvnOnFilesAsync(rows, SvnService.AddAsync) : StageRowsAsync(rows)).Watch();
        panel.UnstageRequested += rows => GitOnRowsAsync(rows, GitService.UnstageAsync, row => row.Entry.StagedPaths).Watch();
        panel.DiscardRequested += rows => DiscardRowsAsync(rows).Watch();
        panel.DeleteRequested += rows => DeleteFilesAsync(rows.Select(r => r.Entry.FullPath).ToList()).Watch();
        panel.ShowChangesRequested += row => ShowGitChangesAsync(row).Watch();
        panel.OpenRequested += row => OpenGitFileAsync(row).Watch();
        panel.KeepRequested += row => KeepGitFileAsync(row).Watch();
        panel.CommitRequested += (message, amend) => CommitAsync(message, amend).Watch();
        panel.AmendRequested += () => PrepareAmendAsync().Watch();
        panel.PushRequested += () => PushAsync().Watch();
        panel.PullRequested += () => PullAsync().Watch();
        panel.BranchMenuRequested += anchor => ShowBranchMenuAsync(anchor).Watch();
        panel.MoreMenuRequested += anchor => ShowGitMoreMenuAsync(anchor).Watch();
        panel.LogRequested += () => { if (panel.Root is { } root) ShowLog(root); };
        panel.PathLogRequested += path => { if (panel.Root is { } root) ShowLog(root, path); };
        panel.BlameRequested += row => BlameFileAsync(row.Entry.FullPath).Watch();
        panel.ConsoleRequested += ShowGitConsole;
        // Static events: this window stops listening when it closes.
        Action<GitService.Command> started = c => Dispatcher.UIThread.Post(() => OnGitCommand(c, finished: false));
        Action<GitService.Command> finished = c => Dispatcher.UIThread.Post(() => OnGitCommand(c, finished: true));
        GitService.CommandStarted += started;
        GitService.CommandFinished += finished;
        _gitStateMonitor.Changed += file => Dispatcher.UIThread.Post(() => OnGitStateChanged(file));
        Closed += (_, _) => { _gitStateMonitor.Dispose(); GitService.CommandStarted -= started; GitService.CommandFinished -= finished; _gitConsole?.Close(); };
        SetupSvn(panel);
        GitHost.Child = panel;
        // SelectionChanged bubbles: a click in a list inside a tab (e.g. the Git panel) must not count as a tab change.
        SideTabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, SideTabs) && ReferenceEquals(SideTabs.SelectedItem, GitTab)) UpdateGitPanel(rescan: true); };
        SideTabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, SideTabs)) OnSideTabShown(SideTabs.SelectedItem); };
    }

    private readonly List<(RadioButton Button, FileListMode Mode)> _fileListModeButtons = [];

    /// <summary>The options of the list modes (Folders, Name, Date, Recent).</summary>
    internal WrapPanel FileListModes { get; } = new();

    /// <summary>
    /// The options at the top of the open files (as of the Git tab's lists): grouped by folder, or one list by name, by
    /// modification time or by order of opening.
    /// </summary>
    private void SetupFileListModes()
    {
        foreach (var (mode, label) in new[] { (FileListMode.Folders, "Panel.ByFolder"), (FileListMode.Name, "Panel.ByName"), (FileListMode.Modified, "Panel.ByDate"), (FileListMode.Opened, "Panel.ByRecent") })
        {
            var b = new RadioButton { Content = Loc.T(label) };
            ToolTip.SetTip(b, Loc.T(label + "Tip"));
            b.Click += (_, _) => SetFileListMode(mode);
            _fileListModeButtons.Add((b, mode));
        }
        FileListModesHost.Child = OptionBar.Row(_fileListModeButtons.Select(x => x.Button).ToList(), FileListModes);
        SetFileListMode(Enum.TryParse<FileListMode>(_settings.FileListMode, out var saved) ? saved : FileListMode.Folders);
    }

    internal void SetFileListMode(FileListMode mode)
    {
        _files.Mode = mode;
        _settings.FileListMode = mode.ToString();
        foreach (var (button, m) in _fileListModeButtons) button.IsChecked = m == mode;
    }

    /// <summary>Shows a sidebar tab (and the sidebar itself if it is hidden).</summary>
    private void ShowSideTab(TabItem tab)
    {
        if (MainGrid.ColumnDefinitions[0].Width.Value == 0) ToggleSidebar();
        SideTabs.SelectedItem = tab;
    }

    /// <summary>The cached status of the repository containing <paramref name="path"/> (innermost repository wins).</summary>
    private GitStatus? StatusFor(string path) =>
        _gitStatus.Values.Where(s => path.StartsWith(s.Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar, RepositoryComparison))
            .OrderByDescending(s => s.Root.Length).FirstOrDefault();

    private async Task RefreshGitAsync(string root)
    {
        int version = _gitScans[root] = ++_gitScanVersion;
        GitStatus? status;
        try { status = await ReadStatusAsync(root); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { status = null; }
        if (_gitScans[root] != version) return;
        _gitScans[root] = 0;
        if (status is null) _gitStatus.Remove(root);
        else { _gitStatus[root] = status; WatchGitState(root); }
        ApplyGitStatus();
    }

    /// <summary>Follows the active file until a repository is selected explicitly.</summary>
    private void UpdateGitPanel(bool rescan = false)
    {
        UpdateModeText();
        if (_gitPanel is null || !ReferenceEquals(SideTabs.SelectedItem, GitTab)) return;
        string? activeRoot = _active?.FilePath is { } p ? Repositories.FindRoot(p) : null;
        string[] roots = _files.Documents.Where(doc => doc.FilePath is not null).Select(doc => doc.DirectoryPath)
            .Distinct(RepositoryComparer).Select(Repositories.FindRoot)
            .Append(_launchedGitRoot).Append(FolderRepository).Concat(_clonedRoots).OfType<string>().Distinct(RepositoryComparer).Order(RepositoryComparer).ToArray();
        if (_selectedGitRoot is not null && !roots.Contains(_selectedGitRoot, RepositoryComparer)) _selectedGitRoot = null;
        string? root = roots.FirstOrDefault(candidate => RepositoryComparer.Equals(candidate, _selectedGitRoot ?? activeRoot))
            ?? roots.FirstOrDefault();
        _gitPanel.SetRepositories(roots, root);
        if (root is null)
        {
            _gitPanel.Show(null, GitService.KnownAvailable ? Loc.T("Git.NoRepositoryHint") : Loc.T("Git.NotAvailable"));
            return;
        }
        if (!Repositories.KnownAvailable(root))
        {
            _gitPanel.Show(null, Loc.T(Repositories.IsSvn(root) ? "Svn.NotAvailable" : "Git.NotAvailable"));
            return;
        }
        bool scanned = _gitScans.TryGetValue(root, out int scan);
        if (_gitStatus.TryGetValue(root, out var status))
        {
            _gitPanel.Show(status);
            ReadLineCountsAsync(status).Watch();
        }
        else _gitPanel.Show(null, rescan || !scanned || scan != 0 ? Loc.T("Git.LogLoading") : _svnErrors.GetValueOrDefault(root) ?? Loc.T("Git.Failed"));
        if (rescan || !scanned) RefreshGitAsync(root).Watch();
    }

    private GitStatus? _countedStatus;
    private CancellationTokenSource? _counting;

    /// <summary>The lines added and removed in the files listed: read after the list is shown, as it can take longer.</summary>
    private async Task ReadLineCountsAsync(GitStatus status)
    {
        if (ReferenceEquals(_countedStatus, status) || !_settings.ShowChangedLines) return;
        _countedStatus = status;
        _counting?.Cancel();
        var cts = _counting = new CancellationTokenSource();
        LineCounts counts;
        try { counts = await LineCounts.ReadAsync(status, cts.Token); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { return; }
        if (!cts.IsCancellationRequested) _gitPanel?.ShowLines(status.Root, counts);
    }

    private void ToggleFileSizes()
    {
        _settings.ShowFileSizes = EditorDocument.ShowSizes = !_settings.ShowFileSizes;
        foreach (var d in _files.Documents) d.SizeTextChanged();
        RefreshCommandStates();
    }

    private void ToggleChangedLines()
    {
        _settings.ShowChangedLines = !_settings.ShowChangedLines;
        _countedStatus = null;
        _counting?.Cancel();
        _gitPanel?.ShowLines(null, null);
        UpdateGitPanel();
        RefreshCommandStates();
    }

    // ---------------------------------------------------------------- operations

    private async Task GitOnRowsAsync(IReadOnlyList<GitRow> rows, Func<string, IEnumerable<string>, Task<GitService.Result>> op,
        Func<GitRow, IEnumerable<string>>? paths = null)
    {
        if (rows.Count == 0 || _gitPanel?.Root is not { } root) return;
        await op(root, rows.SelectMany(paths ?? (row => [row.Entry.RelativePath]))); // a failure opens the git console
        await RefreshAfterStagingAsync(root);
    }

    /// <summary>The lists, and the comparison shown: its side of the index is another one now.</summary>
    private Task RefreshAfterStagingAsync(string root) => Task.WhenAll(RefreshGitAsync(root), RefreshHeadDiffAsync(root));

    private async Task StageRowsAsync(IReadOnlyList<GitRow> rows)
    {
        if (await SavedForStagingAsync(rows.Select(r => r.Entry.FullPath))) await GitOnRowsAsync(rows, GitService.StageAsync);
    }

    /// <summary>
    /// Git takes a file's text from the disk: unsaved changes would stay out of what is staged without a word. They are saved
    /// first, or nothing is staged (as with a part of a file). A file that is gone is staged as deleted: saving would make it again.
    /// </summary>
    private async Task<bool> SavedForStagingAsync(IEnumerable<string> paths)
    {
        foreach (var doc in paths.Where(File.Exists).Select(_files.FindByPath).OfType<EditorDocument>().Where(d => d.IsDirty).ToList())
        {
            if (await Dialogs.Ask(this, "git", Loc.T("Git.PartUnsaved", doc.FileName), Loc.T("Git.PartSave"), Loc.T("Button.Cancel")) != 0) return false;
            if (!await SaveAsync(doc) || doc.IsDirty) return false;
        }
        return true;
    }

    /// <summary>
    /// The files in which git writes what is staged and committed (see <see cref="GitService.StateFiles"/>), of the repositories
    /// shown: a command typed in a console beside the window is seen at once, not when the user comes back to the window and
    /// perhaps clicks a list that is no longer true.
    /// </summary>
    private readonly FileMonitor _gitStateMonitor = new();
    private readonly Dictionary<string, string> _gitStateFiles = new(FileMonitor.PathComparer);

    private void WatchGitState(string root)
    {
        if (Repositories.IsSvn(root)) return;
        foreach (string file in GitService.StateFiles(root))
        {
            _gitStateFiles[file] = root;
            _gitStateMonitor.Watch(file);
        }
    }

    private void OnGitStateChanged(string file)
    {
        if (!_gitStateFiles.TryGetValue(file, out var root)) return;
        RequestGitRefresh(root);
        RefreshHeadDiffAsync(root).Watch();
    }

    private async Task DiscardRowsAsync(IReadOnlyList<GitRow> rows)
    {
        if (rows.Count == 0 || _gitPanel?.Root is not { } root) return;
        string names = string.Join(Environment.NewLine, rows.Take(10).Select(r => r.Entry.RelativePath)) + (rows.Count > 10 ? Environment.NewLine + "…" : "");
        bool svn = Repositories.IsSvn(root);
        if (await Dialogs.Ask(this, svn ? "svn revert" : "git", Loc.T("Git.ConfirmDiscard", names), Loc.T("Git.Discard"), Loc.T("Button.Cancel")) != 0) return;
        if (svn) await SvnService.RevertAsync(root, rows.SelectMany(row => new[] { row.Entry.RelativePath, row.Entry.OriginalPath }).OfType<string>().ToList());
        else await GitService.DiscardAsync(root, rows.Select(row => row.Entry.RelativePath));
        await RefreshAfterStagingAsync(root);
        PollFilesOnDisk(); // reload open files that git just changed
    }

    /// <summary>The commit "Amend" was ticked for: amending another one (HEAD moved meanwhile) would be a surprise.</summary>
    private (string Root, string Head)? _amending;

    private async Task PrepareAmendAsync()
    {
        _amending = null;
        if (_gitPanel?.Root is not { } root) return;
        if (await GitService.ResolveCommitAsync(root, "HEAD") is not { } head)
        {
            _gitPanel.Amend = false; // no commit yet
            return;
        }
        string message = await GitService.LastMessageAsync(root);
        if (!RepositoryComparer.Equals(_gitPanel.Root, root)) return;
        _amending = (root, head);
        _gitPanel.FillAmendMessage(message);
    }

    private async Task CommitAsync(string message, bool amend)
    {
        if (_gitPanel?.Root is not { } root) return;
        if (Repositories.IsSvn(root)) { await SvnCommitAsync(root, message); return; }
        if (HasUnsavedIn(root)
            && await Dialogs.Ask(this, "git", Loc.T("Git.UnsavedBeforeCommit"), Loc.T("Git.Commit"), Loc.T("Button.Cancel")) != 0)
            return;
        if (amend)
        {
            if (_amending is not { } a || !RepositoryComparer.Equals(a.Root, root)
                || await GitService.ResolveCommitAsync(root, "HEAD") != a.Head)
            {
                _gitPanel.Amend = false;
                _gitPanel.SetInfo(root, Loc.T("Git.AmendMoved"));
                return;
            }
            if (await GitService.StatusAsync(root) is { HasUpstream: true, Ahead: 0 }
                && await Dialogs.Ask(this, "git commit --amend", Loc.T("Git.AmendPushed"), "Amend", Loc.T("Button.Cancel")) != 0)
                return;
        }
        _gitPanel.SetInfo(root, Loc.T("Git.Committing"));
        // The console shows what git said (the commit's hash, its files, a hook's output): the line under the panel
        // alone went unnoticed.
        ShowGitConsole();
        var r = amend ? await GitService.AmendAsync(root, message) : await GitService.CommitAsync(root, message);
        if (r.ExitCode != 0) _gitPanel.SetInfo(root, Loc.T("Git.Failed")); // the git console shows why
        else
        {
            _gitPanel.ClearCommitMessage(root, message);
            _gitPanel.Amend = false;
            string head = await GitService.ResolveCommitAsync(root, "HEAD") is { } hash ? hash[..Math.Min(8, hash.Length)] : "";
            _gitPanel.SetInfo(root, Loc.T("Git.Committed", head));
            await RefreshHeadDiffAsync(root);
        }
        await RefreshGitAsync(root);
    }

    /// <summary>
    /// Push: the git console opens and shows what git says. A branch that tracks none yet is offered
    /// <c>--set-upstream</c>; a push refused because the remote has other commits is followed by what can be done.
    /// </summary>
    private async Task PushAsync()
    {
        if (_gitPanel?.Root is not { } root) return;
        string? branch = await GitService.CurrentBranchAsync(root);
        GitService.Result r;
        // A new repository (git init): where to is asked, instead of git's "No configured push destination".
        if (branch is not null && (await GitService.RemotesAsync(root)).Count == 0
            && await AddRemoteAsync(root, "origin", Loc.T("Git.PushNoRemote")) is null) return;
        if (branch is not null && await GitService.UpstreamNameAsync(root, branch) is null
            && await GitService.RemotesAsync(root) is { Count: > 0 } remotes)
        {
            string usual = remotes.Contains("origin") ? "origin" : remotes[0];
            if ((remotes.Count > 1 ? await ChooseRemoteAsync(branch, remotes, usual) : usual) is not { } remote) return;
            _gitPanel.SetInfo(root, Loc.T("Git.Pushing"));
            // One of this name may be there already (a colleague's, or pushed from another computer).
            bool exists = await GitService.RemoteHasBranchAsync(root, remote, branch) == true;
            // Where to was just chosen: only a branch that exists is asked about again.
            if ((exists || remotes.Count == 1)
                && await Dialogs.Ask(this, "git push", Loc.T(exists ? "Git.PushTrackExisting" : "Git.PushSetUpstream", branch, remote), "Push", Loc.T("Button.Cancel")) != 0)
            {
                _gitPanel.SetInfo(root, "");
                return;
            }
            ShowGitConsole();
            if (!exists) r = await GitService.PushSetUpstreamAsync(root, remote, branch);
            // Tracked first: when the server's branch has other commits, the refused push is followed by what can be done (below).
            else if ((r = await GitService.FetchRemoteAsync(root, remote)).ExitCode == 0
                && (r = await GitService.SetUpstreamAsync(root, remote, branch)).ExitCode == 0)
                r = await GitService.PushAsync(root);
        }
        else
        {
            _gitPanel.SetInfo(root, Loc.T("Git.Pushing"));
            ShowGitConsole();
            r = await GitService.PushAsync(root);
        }
        _gitPanel.SetInfo(root, Loc.T(r.ExitCode == 0 ? "Git.Pushed" : "Git.Failed"));
        await RefreshGitAsync(root);
        if (branch is not null && GitService.IsPushBehindRemote(r)) await OfferAfterRejectedPushAsync(root, branch);
    }

    /// <summary>Which of several remotes a branch that tracks none goes to; null: cancelled.</summary>
    private async Task<string?> ChooseRemoteAsync(string branch, IReadOnlyList<string> remotes, string usual)
    {
        var list = new ComboBox { Name = "PushRemote", ItemsSource = remotes, SelectedItem = usual, MinWidth = 300 };
        return await Dialogs.Form(this, "git push", "Push", list,
            new TextBlock { Text = Loc.T("Git.PushWhere", branch), TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 460 }, list) ? list.SelectedItem as string : null;
    }

    /// <summary>
    /// The remote has commits the branch does not. If they are only the branch's own earlier ones (amend, rebase),
    /// overwriting them is offered; if somebody else's, only a pull is: forcing would throw their work away.
    /// </summary>
    private async Task OfferAfterRejectedPushAsync(string root, string branch)
    {
        if ((await GitService.FetchAsync(root)).ExitCode != 0) return;
        await RefreshGitAsync(root);
        if (await GitService.UpstreamNameAsync(root, branch) is not { } remoteBranch
            || await GitService.ResolveCommitAsync(root, "@{u}") is not { } upstream
            || await GitService.ForeignUpstreamCommitsAsync(root, branch) is not { } foreign) return;
        string commits = FileList(await GitService.SubjectsAsync(root, "HEAD.." + upstream));
        if (foreign > 0)
        {
            if (await Dialogs.Ask(this, "git push", Loc.T("Git.PushBehind", commits), Loc.T("Git.Pull"), Loc.T("Button.Cancel")) == 0)
                await PullAsync();
            return;
        }
        if (await Dialogs.Ask(this, "git push", Loc.T("Git.PushRewritten", commits), "Force push", Loc.T("Button.Cancel")) != 0) return;
        var r = await GitService.ForcePushAsync(root, remoteBranch, upstream);
        _gitPanel?.SetInfo(root, Loc.T(r.ExitCode == 0 ? "Git.Pushed" : "Git.Failed"));
        await RefreshGitAsync(root);
    }

    private bool _pulling;

    private bool HasUnsavedIn(string root) =>
        _files.Documents.Any(d => d.IsDirty && d.FilePath is { } path && RepositoryComparer.Equals(root, Repositories.FindRoot(path)));

    private Task PullAsync() => _gitPanel?.Root is not { } root ? Task.CompletedTask : Repositories.IsSvn(root) ? SvnUpdateAsync(root) : PullAsync(this, root);

    /// <summary>Pull of a repository, asked for in <paramref name="owner"/> (the main window or the repository log), which owns its questions.</summary>
    internal async Task PullAsync(Window owner, string root)
    {
        if (_pulling) return;
        _pulling = true;
        try { await PullCoreAsync(owner, root); }
        finally { _pulling = false; }
    }

    /// <summary>
    /// Fetch, then take the new commits. A fast-forward that touches no uncommitted change happens at once; anything
    /// more (stashing local changes, a merge or a rebase of diverged branches) is asked about first.
    /// </summary>
    private async Task PullCoreAsync(Window owner, string root)
    {
        void Info(string key) => _gitPanel?.SetInfo(root, Loc.T(key));
        Info("Git.Pulling");
        ShowGitConsole();
        if ((await GitService.FetchAsync(root)).ExitCode != 0) { Info("Git.Failed"); return; }
        var status = await GitService.StatusAsync(root);
        if (status is null) { Info("Git.Failed"); return; }
        if (status.InProgress != GitOperation.None) { Info("Git.PullInProgress"); await RefreshGitAsync(root); return; }
        if (await GitService.ResolveCommitAsync(root, "@{u}") is null) { Info("Git.PullNoUpstream"); await RefreshGitAsync(root); return; }
        if (status.Behind == 0) { Info("Git.PullUpToDate"); await RefreshGitAsync(root); return; }

        // Uncommitted changes of tracked files (a submodule's state does not stand in the way of git).
        var submodules = (await GitService.SubmodulesAsync(root)).Select(s => s.Path).ToHashSet(StringComparer.Ordinal);
        var local = status.Entries.Where(e => !e.IsUntracked && !submodules.Contains(e.RelativePath))
            .Select(e => e.RelativePath).ToList();
        var overlap = local.Intersect(await GitService.ChangedPathsAsync(root, "HEAD...@{u}"), StringComparer.Ordinal).ToList();

        var mode = GitPullMode.FastForward;
        bool autostash = overlap.Count > 0;
        var question = new List<string>();
        if (status.Ahead > 0)
        {
            autostash = local.Count > 0;
            question.Add(Loc.T("Git.PullDiverged", status.Ahead, status.Behind));
            if (autostash) question.Add(Loc.T("Git.PullAutostash"));
        }
        else if (autostash) question.Add(Loc.T("Git.PullStash", FileList(overlap)));
        if (HasUnsavedIn(root)) question.Add(Loc.T("Git.UnsavedBeforePull"));

        if (question.Count > 0)
        {
            string[] buttons = status.Ahead > 0 ? ["Rebase", "Merge", Loc.T("Button.Cancel")]
                : [autostash ? "Stash + Pull" : Loc.T("Git.Pull"), Loc.T("Button.Cancel")];
            int choice = await Dialogs.Ask(owner, "git pull", string.Join(Environment.NewLine + Environment.NewLine, question), buttons);
            if (choice < 0 || choice == buttons.Length - 1) { Info("Git.PullCancelled"); await RefreshGitAsync(root); return; }
            if (status.Ahead > 0) mode = choice == 0 ? GitPullMode.Rebase : GitPullMode.Merge;
        }

        string? before = await GitService.ResolveCommitAsync(root, "HEAD");
        var result = await GitService.IntegrateUpstreamAsync(root, mode, autostash);
        if (!await FinishIntegrationAsync(root, "git pull", result, owner)) return;
        Info("Git.Pulled");
        await OfferSubmoduleUpdateAsync(root, before, owner);
    }

    /// <summary>
    /// After a command that brings commits in (pull, merge): reloads what it changed and deals with conflicts. True
    /// when everything went through.
    /// </summary>
    private async Task<bool> FinishIntegrationAsync(string root, string title, GitService.Result result, Window? owner = null)
    {
        owner ??= this;
        void Info(string key) => _gitPanel?.SetInfo(root, Loc.T(key));
        await AfterFilesChangedByGitAsync(root);
        var after = await GitService.StatusAsync(root);
        if (after is { InProgress: not GitOperation.None })
        {
            ShowGitConsole();
            Info("Git.PullConflicts");
            if (await Dialogs.Ask(owner, title, Loc.T("Git.PullConflictsAsk"), Loc.T("Git.PullResolve"), "Abort") == 1)
            {
                await GitService.AbortAsync(root, after.InProgress);
                await AfterFilesChangedByGitAsync(root);
                Info("Git.PullAborted");
            }
            return false;
        }
        if (result.ExitCode != 0) { Info("Git.Failed"); return false; }
        if (after?.Entries.Any(e => e.IsConflict) == true)
        {
            // git reports success: the commits arrived, only the stashed changes did not apply cleanly.
            ShowGitConsole();
            Info("Git.PullConflicts");
            await Dialogs.Info(owner, title, Loc.T("Git.PullStashConflicts"));
            return false;
        }
        return true;
    }

    private static string FileList(IReadOnlyList<string> paths) =>
        string.Join(Environment.NewLine, paths.Take(10)) + (paths.Count > 10 ? Environment.NewLine + "…" : "");

    private async Task AfterFilesChangedByGitAsync(string root)
    {
        PollFilesOnDisk();
        await RefreshGitAsync(root);
        await RefreshHeadDiffAsync(root);
    }

    /// <summary>
    /// After a pull moved HEAD from <paramref name="before"/>: submodules the new commits changed (or added) are not
    /// where the repository now expects them. Updating them is offered; others are left alone.
    /// </summary>
    private async Task OfferSubmoduleUpdateAsync(string root, string? before, Window? owner = null)
    {
        if (before is null || !GitService.HasSubmodules(root)) return;
        var changed = (await GitService.ChangedPathsAsync(root, before + "..HEAD")).ToHashSet(StringComparer.Ordinal);
        var stale = (await GitService.SubmodulesAsync(root)).Where(s => s.Mark is '-' or '+' && changed.Contains(s.Path))
            .Select(s => s.Path).ToList();
        if (stale.Count == 0) return;
        if (await Dialogs.Ask(owner ?? this, "git submodule", Loc.T("Git.SubmodulesChanged", FileList(stale)),
                Loc.T("Git.SubmodulesUpdate"), Loc.T("Button.Cancel")) != 0) return;
        ShowGitConsole();
        await GitService.UpdateSubmodulesAsync(root, stale);
        await AfterFilesChangedByGitAsync(root);
    }

    // ---------------------------------------------------------------- branches and the "…" menu

    private static MenuItem GitMenuItem(string text, Func<Task> action)
    {
        // A TextBlock: an underscore in a branch name is not an access key.
        var item = new MenuItem { Header = new TextBlock { Text = text } };
        item.Click += (_, _) => action().Watch();
        return item;
    }

    private async Task ShowBranchMenuAsync(Control anchor)
    {
        if (_gitPanel?.Root is not { } root) return;
        var menu = await BuildBranchMenuAsync(root);
        if (RepositoryComparer.Equals(_gitPanel?.Root, root)) menu.ShowAt(anchor);
    }

    /// <summary>The local branches (the current one ticked), the remote ones that have no local branch, and a new one.</summary>
    internal async Task<MenuFlyout> BuildBranchMenuAsync(string root)
    {
        var refs = await GitService.RefsAsync(root);
        string? current = await GitService.CurrentBranchAsync(root);
        var menu = new MenuFlyout();
        var local = refs.Where(r => r.Kind == GitRefKind.Branch).Select(r => r.Name).ToList();
        foreach (string name in local)
        {
            var item = GitMenuItem(name, () => SwitchBranchAsync(root, () => GitService.SwitchAsync(root, name)));
            if (name == current) { item.Icon = new TextBlock { Text = "✓" }; item.IsEnabled = false; }
            menu.Items.Add(item);
        }
        // "origin/feature" is checked out as "feature", tracking it.
        var remote = refs.Where(r => r.Kind == GitRefKind.Remote && !local.Contains(r.Name[(r.Name.IndexOf('/') + 1)..]))
            .Select(r => r.Name).ToList();
        if (remote.Count > 0)
        {
            var sub = new MenuItem { Header = Loc.T("Git.RemoteBranches") };
            foreach (string name in remote)
                sub.Items.Add(GitMenuItem(name, () => SwitchBranchAsync(root, () => GitService.SwitchTrackingAsync(root, name))));
            menu.Items.Add(sub);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(GitMenuItem(Loc.T("Git.NewBranch"), async () =>
        {
            string? name = (await Dialogs.Input(this, "git switch -c", Loc.T("Git.NewBranchPrompt")))?.Trim();
            if (!string.IsNullOrEmpty(name))
                await SwitchBranchAsync(root, () => GitService.CreateBranchAsync(root, name, "HEAD", switchTo: true));
        }));
        return menu;
    }

    private async Task SwitchBranchAsync(string root, Func<Task<GitService.Result>> command)
    {
        if (await RunRepositoryCommandAsync(this, root, "switch", command)) _gitPanel?.SetInfo(root, Loc.T("Git.Switched"));
        else _gitPanel?.SetInfo(root, Loc.T("Git.Failed"));
    }

    private async Task ShowGitMoreMenuAsync(Control anchor)
    {
        if (_gitPanel?.Root is not { } root) return;
        var menu = Repositories.IsSvn(root) ? BuildSvnMoreMenu(root) : await BuildGitMoreMenuAsync(root);
        if (RepositoryComparer.Equals(_gitPanel?.Root, root)) menu.ShowAt(anchor);
    }

    /// <summary>
    /// Commands without a button: finishing a stopped merge, rebase, cherry-pick or revert, fetch, merging, rebasing, renaming and
    /// deleting branches, remotes, stashes and submodules.
    /// </summary>
    internal async Task<MenuFlyout> BuildGitMoreMenuAsync(string root)
    {
        var refs = await GitService.RefsAsync(root);
        string? current = await GitService.CurrentBranchAsync(root);
        var stashes = await GitService.StashesAsync(root);
        var operation = GitService.OperationInProgress(root);
        var menu = new MenuFlyout();

        // A command with the git console open, so that what it did can be read.
        Task Run(string name, Func<Task<GitService.Result>> command)
        {
            ShowGitConsole();
            return RunRepositoryCommandAsync(this, root, name, command);
        }
        MenuItem Sub(string key, IEnumerable<MenuItem> items)
        {
            var sub = new MenuItem { Header = Loc.T(key) };
            foreach (var item in items) sub.Items.Add(item);
            sub.IsEnabled = sub.Items.Count > 0;
            return sub;
        }

        if (operation != GitOperation.None)
        {
            string name = GitService.CommandOf(operation);
            menu.Items.Add(GitMenuItem(Loc.T("Git.ContinueOperation", name), () => GoOnAsync(root, operation, GitService.ContinueAsync)));
            if (operation != GitOperation.Merge)
                menu.Items.Add(GitMenuItem(Loc.T("Git.SkipOperation", name), () => GoOnAsync(root, operation, GitService.SkipAsync)));
            menu.Items.Add(GitMenuItem(Loc.T("Git.AbortOperation", name), () => GoOnAsync(root, operation, GitService.AbortAsync)));
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(GitMenuItem(Loc.T("Git.Fetch"), async () =>
        {
            ShowGitConsole();
            var r = await GitService.FetchPruneAsync(root);
            _gitPanel?.SetInfo(root, Loc.T(r.ExitCode == 0 ? "Git.Fetched" : "Git.Failed"));
            await RefreshGitAsync(root);
        }));
        var others = refs.Where(r => r.Kind is GitRefKind.Branch or GitRefKind.Remote && r.Name != current).ToList();
        var merge = Sub("Git.MergeBranch", others.Select(r => GitMenuItem(r.Name, () => MergeBranchAsync(root, r.Name, current))));
        merge.IsEnabled &= operation == GitOperation.None && current is not null;
        menu.Items.Add(merge);
        var rebase = Sub("Git.RebaseBranch", others.Select(r => GitMenuItem(r.Name, () => RebaseBranchAsync(root, r.Name, current ?? "HEAD"))));
        rebase.IsEnabled &= operation == GitOperation.None && current is not null;
        menu.Items.Add(rebase);
        // The current branch first: the one most often renamed.
        var rename = Sub("Git.RenameBranch", refs.Where(r => r.Kind == GitRefKind.Branch).OrderByDescending(r => r.Name == current)
            .Select(r => GitMenuItem(r.Name, () => RenameBranchAsync(root, r.Name))));
        rename.IsEnabled &= operation == GitOperation.None;
        menu.Items.Add(rename);
        menu.Items.Add(Sub("Git.DeleteBranch", others.Where(r => r.Kind == GitRefKind.Branch)
            .Select(r => GitMenuItem(r.Name, () => DeleteBranchAsync(root, r.Name)))));
        menu.Items.Add(RemotesMenu(root, await GitService.RemoteAddressesAsync(root)));
        menu.Items.Add(new Separator());

        menu.Items.Add(GitMenuItem(Loc.T("Git.StashPush"), async () =>
        {
            if (await Dialogs.Input(this, "git stash", Loc.T("Git.StashPrompt")) is { } message)
                await Run("stash", () => GitService.StashPushAsync(root, message.Trim()));
        }));
        var pop = GitMenuItem(Loc.T("Git.StashPop"), () => Run("stash pop", () => GitService.StashPopAsync(root, stashes[0].Name)));
        pop.IsEnabled = stashes.Count > 0;
        menu.Items.Add(pop);
        menu.Items.Add(Sub("Git.Stashes", stashes.Select(stash =>
        {
            var item = new MenuItem { Header = new TextBlock { Text = $"{stash.Name}  {stash.Description}" } };
            item.Items.Add(GitMenuItem(Loc.T("Git.StashApply"), () => Run("stash apply", () => GitService.StashApplyAsync(root, stash.Name))));
            item.Items.Add(GitMenuItem(Loc.T("Git.StashPopOne"), () => Run("stash pop", () => GitService.StashPopAsync(root, stash.Name))));
            item.Items.Add(GitMenuItem(Loc.T("Git.StashDrop"), async () =>
            {
                if (await Dialogs.Ask(this, "git stash drop", Loc.T("Git.StashDropAsk", $"{stash.Name}  {stash.Description}"),
                        Loc.T("Git.StashDrop"), Loc.T("Button.Cancel")) == 0)
                    await Run("stash drop", () => GitService.StashDropAsync(root, stash.Name));
            }));
            return item;
        })));
        menu.Items.Add(new Separator());

        var update = GitMenuItem(Loc.T("Git.SubmodulesUpdateAll"), () => Run("submodule update", () => GitService.UpdateSubmodulesAsync(root)));
        var sync = GitMenuItem(Loc.T("Git.SubmodulesSync"), () => Run("submodule sync", () => GitService.SyncSubmodulesAsync(root)));
        update.IsEnabled = sync.IsEnabled = GitService.HasSubmodules(root);
        menu.Items.Add(update);
        menu.Items.Add(sync);
        return menu;
    }

    /// <summary>Merges another branch into the current one; uncommitted changes are stashed around it.</summary>
    private async Task MergeBranchAsync(string root, string branch, string? current)
    {
        var status = await GitService.StatusAsync(root);
        if (status is null) return;
        bool autostash = status.Entries.Any(e => !e.IsUntracked);
        var question = new List<string> { Loc.T("Git.MergeAsk", branch, current ?? "HEAD") };
        if (autostash) question.Add(Loc.T("Git.PullAutostash"));
        if (HasUnsavedIn(root)) question.Add(Loc.T("Git.UnsavedBeforeCommand", "merge"));
        if (await Dialogs.Ask(this, "git merge", string.Join(Environment.NewLine + Environment.NewLine, question),
                "Merge", Loc.T("Button.Cancel")) != 0) return;
        string? before = await GitService.ResolveCommitAsync(root, "HEAD");
        ShowGitConsole();
        var result = await GitService.MergeAsync(root, branch, autostash);
        if (!await FinishIntegrationAsync(root, "git merge", result)) return;
        _gitPanel?.SetInfo(root, Loc.T("Git.Merged"));
        await OfferSubmoduleUpdateAsync(root, before);
    }

    private async Task DeleteBranchAsync(string root, string branch)
    {
        if (await Dialogs.Ask(this, "git branch -d", Loc.T("Git.DeleteBranchAsk", branch), Loc.T("Git.Delete"), Loc.T("Button.Cancel")) != 0) return;
        ShowGitConsole();
        var r = await GitService.DeleteBranchAsync(root, branch, force: false);
        if (r.ExitCode != 0 && r.Error.Contains("not fully merged", StringComparison.Ordinal)
            && await Dialogs.Ask(this, "git branch -D", Loc.T("Git.DeleteUnmergedAsk", branch), Loc.T("Git.Delete"), Loc.T("Button.Cancel")) == 0)
            r = await GitService.DeleteBranchAsync(root, branch, force: true);
        _gitPanel?.SetInfo(root, Loc.T(r.ExitCode == 0 ? "Git.BranchDeleted" : "Git.Failed"));
        await RefreshGitAsync(root);
    }

    // ---------------------------------------------------------------- git console

    private readonly List<GitService.Command> _gitCommands = [];
    private GitConsoleWindow? _gitConsole;

    /// <summary>The git console window, when open (tests).</summary>
    internal GitConsoleWindow? GitConsole => _gitConsole;

    private void OnGitCommand(GitService.Command command, bool finished)
    {
        // Only commands for this window's repositories (the event is static: every window hears every command).
        if (!IsVisible || !ShowsRepository(command.Root)) return;
        if (!finished) _gitCommands.Add(command);
        if (_gitCommands.Count > 200) _gitCommands.RemoveRange(0, _gitCommands.Count - 200);
        // A command that failed always shows why.
        // A password is asked for instead (svn).
        if (finished && command.Result is { ExitCode: not 0 } failed && !SvnService.NeedsLogin(failed)) ShowGitConsole();
        _gitConsole?.Refresh();
    }

    /// <summary>Whether the Git tab shows this repository or one of the open files is in it.</summary>
    private bool ShowsRepository(string root)
    {
        static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        string r = Norm(root);
        return _clonedRoots.Contains(root, RepositoryComparer) || (_cloning is { } target && RepositoryComparer.Equals(target, root))
            || (_gitPanel?.Root is { } shown && RepositoryComparer.Equals(Norm(shown), r))
            || (_launchedGitRoot is { } launched && RepositoryComparer.Equals(Norm(launched), r))
            || _files.Documents.Any(d => d.FilePath is { } path && RepositoryComparer.Equals(Repositories.FindRoot(path), root));
    }

    /// <summary>
    /// A hint under a failed command: the usual reason a pull's second step changes nothing; a
    /// revert or cherry-pick that stopped on a conflict waits for it to be resolved, continued or aborted.
    /// </summary>
    private static string? GitNote(GitService.Command command)
    {
        if (command.Result is not { ExitCode: not 0 }) return null;
        string line = command.CommandLine;
        if (line.EndsWith(" @{u}", StringComparison.Ordinal)) return Loc.T("Git.PullHint");
        if (line.StartsWith("git revert ", StringComparison.Ordinal)) return Loc.T("Git.SequenceHint", "revert");
        if (line.StartsWith("git cherry-pick ", StringComparison.Ordinal)) return Loc.T("Git.SequenceHint", "cherry-pick");
        return null;
    }

    private void ShowGitConsole()
    {
        if (!IsVisible) return;
        if (_gitConsole is { } open) { open.Refresh(); open.Activate(); return; }
        var window = _gitConsole = new GitConsoleWindow(_gitCommands, GitNote, () => _gitCommands.Clear(), _settings, url => OpenLinkAsync(url, (string?)null).Watch());
        window.Closed += (_, _) => _gitConsole = null;
        window.Show(this);
    }

    /// <param name="path">The file or directory (relative to the root) whose history to show; null: keep the filters.</param>
    internal GitLogWindow ShowGitLog(string root, string? path = null)
    {
        if (_gitLog is { } open && RepositoryComparer.Equals(open.Root, root))
        {
            if (path is not null) open.ShowPathAsync(path).Watch();
            open.Activate();
            return open;
        }
        _gitLog?.Close();
        var window = _gitLog = new GitLogWindow(root, this, path);
        window.Closed += (_, _) => _gitLog = null;
        window.Show(this);
        return window;
    }

    /// <summary>
    /// Shows a change from the git tab in the comparison view: unstaged = index ↔ work tree, staged = HEAD ↔ index.
    /// The work tree is the live document, opened when it is not: its side is editable, so a change can be taken
    /// back from the index (Alt+Right) or edited there; two read-only snapshots left nothing to do but look.
    /// </summary>
    private async Task ShowGitChangesAsync(GitRow row)
    {
        if (_gitPanel?.Root is not { } root) return;
        using var busy = Busy();
        int request = ++_gitShowRequest;
        bool Current() => request == _gitShowRequest && RepositoryComparer.Equals(_gitPanel?.Root, root);
        var e = row.Entry;
        if (e.IsConflict)
        {
            var doc = _files.FindByPath(e.FullPath) ?? await OpenFileAsync(e.FullPath, temporary: true);
            if (doc is not null) await CompareConflictSidesAsync(doc);
            return;
        }
        if (e.IsDirectory || e.OnlyProperties)
        {
            CloseDiff();
            _gitPanel?.SetInfo(root, Loc.T(e.IsDirectory ? "Svn.IsFolder" : "Svn.OnlyProperties", e.RelativePath));
            return;
        }
        string left = Repositories.IsSvn(root) ? "BASE" : Loc.T("Git.Index");
        if (KeepsComparison(root, row, left)) return;
        string Decode(byte[]? bytes) => bytes is null ? "" : TextFile.Decode(bytes).Text;
        string rel = e.RelativePath;
        if (row.Staged)
        {
            string head = Decode(await GitService.ShowAsync(root, "HEAD", e.OriginalPath ?? rel));
            string index = Decode(await GitService.ShowAsync(root, ":", rel));
            if (!Current()) return;
            // The compared file is the active document (opened when it is not), as for an unstaged change: the
            // commands that act on "the file" ("Diff vs version on disk", save, close) act on this one.
            var shown = _files.FindByPath(e.FullPath) ?? await OpenToCompareAsync(e.FullPath);
            if (!Current()) return;
            if (shown is not null) Activate(shown);
            else SetActiveDocumentAside(); // deleted: no other file is the active one under its comparison
            if (shown is { IsHex: true }) { CloseDiff(); SetStatusMessage(Loc.T("Hex.NoCompare")); return; }
            OpenDiff($"HEAD: {rel}", DiffView.ReadOnlyDocument(head), false, $"{Loc.T("Git.Index")}: {rel}", DiffView.ReadOnlyDocument(index), false, e.FullPath);
            _headComparison = new(root, rel, null, e.OriginalPath);
            if (e.Index != 'D' && _diffView is { } staged) StartPartialStaging(staged, DiffStaging.Unstage);
            RefreshCommandStates();
            return;
        }
        byte[]? baseBytes = e.IsUntracked ? null : await RevisionAsync(root, ":", rel) ?? await RevisionAsync(root, "HEAD", rel);
        if (!Current()) return;
        var open = _files.FindByPath(e.FullPath) ?? await OpenToCompareAsync(e.FullPath);
        if (!Current()) return;
        string? baseRevision = e.IsUntracked ? null : ":";
        if (open is not null)
        {
            Activate(open);
            if (open.IsHex) { CloseDiff(); SetStatusMessage(Loc.T("Hex.NoCompare")); return; }
            OpenDiff($"{left}: {rel}", baseBytes is null ? "" : DecodeFor(open, baseBytes),
                Loc.T("Diff.Working", open.FileName), open.Document, true, e.FullPath);
            _headComparison = new(root, rel, open, e.OriginalPath, baseRevision);
            if (_diffView is { } unstaged && !Repositories.IsSvn(root)) StartPartialStaging(unstaged, DiffStaging.Stage);
            RefreshCommandStates();
            return;
        }
        // Deleted from the work tree: nothing to edit on the right, no document of it.
        SetActiveDocumentAside();
        OpenDiff($"{left}: {rel}", DiffView.ReadOnlyDocument(Decode(baseBytes)), false,
            Loc.T("Diff.Working", Path.GetFileName(rel)), DiffView.ReadOnlyDocument(""), false, e.FullPath);
        _headComparison = new(root, rel, null, e.OriginalPath, baseRevision, Right: null);
        RefreshCommandStates();
    }

    /// <summary>
    /// The row's comparison is on screen already: chosen again, or shown from Open files (with HEAD, which is the same as with the
    /// index while nothing of the file is staged). It stays as it is, with its place and the caret, and only becomes the Git tab's;
    /// it was made anew, for seconds in a big file (user's report). What git says now is still read beside it, and taken when it differs.
    /// </summary>
    private bool KeepsComparison(string root, GitRow row, string left)
    {
        var e = row.Entry;
        if (_diffView is not { } view || _headComparison is not { } shown
            || !RepositoryComparer.Equals(shown.Root, root) || shown.Path != e.RelativePath) return false;
        if (row.Staged)
        {
            if (shown is not { Document: null, Base: "HEAD", Right: ":" }) return false;
        }
        else
        {
            string? baseRevision = e.IsUntracked ? null : ":";
            if (shown.Document is not { IsClosed: false } doc || !ReferenceEquals(doc, _files.FindByPath(e.FullPath))) return false;
            if (shown.Base != baseRevision && !(shown.Base == "HEAD" && baseRevision == ":" && !e.HasStaged && e.OriginalPath is null)) return false;
            _headComparison = shown with { Base = baseRevision };
            view.LeftTitle = $"{left}: {e.RelativePath}";
            if (view.Staging == DiffStaging.None && !Repositories.IsSvn(root)) StartPartialStaging(view, DiffStaging.Stage);
        }
        view.ActiveEditor.Focus();
        RefreshCommandStates();
        RefreshHeadDiffAsync(root).Watch();
        return true;
    }

    /// <summary>
    /// Counts the requests for a comparison (the git tab, the git log) and for opening a file: a comparison still being
    /// read gives way to a later click or "Open file".
    /// </summary>
    private int _gitShowRequest;

    /// <summary>
    /// "Open file" (or a double click) in the git tab: the file in the editor, not the comparison that selecting its
    /// row showed (both used to end in the same comparison). Opened for a look, as for the comparison: it is not added
    /// to Open files (user's request) until it is edited or added with <see cref="KeepGitFileAsync"/>.
    /// </summary>
    private async Task OpenGitFileAsync(GitRow row)
    {
        int request = ++_gitShowRequest;
        // The comparison stays until the file is read: the file under it was seen for a moment.
        if (File.Exists(row.Entry.FullPath)) await OpenFileAsync(row.Entry.FullPath, temporary: true);
        if (request == _gitShowRequest) CloseDiff();
    }

    /// <summary>"Add to Open files" in the git tab: the file opened (shown) as one of the open files.</summary>
    private async Task KeepGitFileAsync(GitRow row)
    {
        ++_gitShowRequest;
        if (!File.Exists(row.Entry.FullPath)) return;
        bool compared = _diffView is not null && _active is { } shown && FolderFiles.PathComparer.Equals(shown.FilePath, row.Entry.FullPath);
        int request = _gitShowRequest;
        // Shown when it was not: the comparison of it stays when it was being compared.
        if (await OpenFileAsync(row.Entry.FullPath, activate: !compared) is { } doc) KeepDocument(doc);
        if (!compared && request == _gitShowRequest) CloseDiff();
    }

    /// <summary>A file opened from the Git tab only to compare it (see <see cref="EditorDocument.Temporary"/>).</summary>
    private Task<EditorDocument?> OpenToCompareAsync(string path) =>
        File.Exists(path) ? OpenFileAsync(path, temporary: true) : Task.FromResult<EditorDocument?>(null);

    // ---------------------------------------------------------------- file context menu: Git ›

    private MenuItem BuildGitMenu(EditorDocument doc)
    {
        var menu = new MenuItem { Header = "Git" };
        string? path = doc.FilePath;
        string? root = path is not null ? Repositories.FindRoot(path) : null;
        if (root is not null && Repositories.IsSvn(root) && SvnService.IsAvailable) return BuildSvnMenu(doc, root);
        if (root is null || !Repositories.KnownAvailable(root)) root = null;
        if (path is null || root is null)
        {
            menu.IsEnabled = false;
            return menu;
        }
        string rel = GitService.RelativePath(root, path);
        string letter = doc.GitStatus;
        MenuItem M(string key, Func<Task> action, bool enabled = true)
        {
            var mi = new MenuItem { Header = Loc.T(key), IsEnabled = enabled };
            mi.Click += async (_, _) => { await action(); await RefreshAfterStagingAsync(root); };
            return mi;
        }
        static async Task Run(Task<GitService.Result> op) => await op; // a failure opens the git console
        async Task Stage() { if (await SavedForStagingAsync([path])) await Run(GitService.StageAsync(root, [rel])); }
        var entry = _gitStatus.GetValueOrDefault(root)?.Entries.FirstOrDefault(e => string.Equals(e.FullPath, path, StringComparison.OrdinalIgnoreCase));
        bool untracked = letter == "?";
        bool tracked = !untracked;

        menu.Items.Add(M("Menu.Compare.History", () => ShowHistoryAsync(doc)));
        menu.Items.Add(M("Menu.Compare.WithHead", () => CompareWithHeadAsync(doc), tracked));
        AddLogAndBlame(menu, doc, root, tracked);
        menu.Items.Add(new Separator());
        if (untracked) menu.Items.Add(M("Git.Add", Stage));
        else menu.Items.Add(M("Git.Stage", Stage, entry?.HasUnstaged == true));
        menu.Items.Add(M("Git.Unstage", () => Run(GitService.UnstageAsync(root, entry?.StagedPaths ?? [rel])), entry?.HasStaged == true));
        menu.Items.Add(M("Git.Revert", async () =>
        {
            if (doc.IsDirty && await Dialogs.Ask(this, "git", Loc.T("Git.RevertDiscardsEditor"), Loc.T("Git.Revert"), Loc.T("Button.Cancel")) != 0) return;
            if (await Dialogs.Ask(this, "git", Loc.T("Git.ConfirmDiscard", rel), Loc.T("Git.Revert"), Loc.T("Button.Cancel")) != 0) return;
            await Run(GitService.DiscardAsync(root, [rel]));
            await ReloadAsync(doc, doc.Encoding);
        }, tracked && entry?.CanDiscard == true));
        menu.Items.Add(new Separator());
        menu.Items.Add(M("Git.Untrack", async () =>
        {
            if (await Dialogs.Ask(this, "git", Loc.T("Git.ConfirmUntrack", rel), Loc.T("Git.Untrack"), Loc.T("Button.Cancel")) != 0) return;
            await Run(GitService.UntrackAsync(root, [rel]));
        }, tracked && letter != "A"));
        menu.Items.Add(new Separator());
        var showTab = new MenuItem { Header = Loc.T("Git.ShowPanel") };
        showTab.Click += (_, _) => { Activate(doc); SideTabs.SelectedItem = GitTab; };
        menu.Items.Add(showTab);
        return menu;
    }

    // ---------------------------------------------------------------- console

    /// <summary>Opens a terminal in <paramref name="directory"/> (Windows Terminal, else PowerShell; Terminal on macOS; the default terminal on Linux).</summary>
    private void OpenConsole(string? directory)
    {
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) return;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (FindOnPath("wt.exe") is { } wt)
                    Process.Start(new ProcessStartInfo(wt) { ArgumentList = { "-d", directory }, UseShellExecute = false });
                else
                    Process.Start(new ProcessStartInfo(EelDitor.Core.Files.Executables.System(Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe")))
                        { WorkingDirectory = directory, UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
                Process.Start(new ProcessStartInfo("open") { ArgumentList = { "-a", "Terminal", directory } });
            else
                Process.Start(new ProcessStartInfo("x-terminal-emulator") { WorkingDirectory = directory, UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            SetStatusMessage(ex.Message);
        }
    }

    private static string? FindOnPath(string exe)
    {
        if (EelDitor.Core.Files.Executables.Find(exe) is { } found) return found;
        string apps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", exe);
        return File.Exists(apps) ? apps : null;
    }

    // ---------------------------------------------------------------- editor context menu

    /// <summary>Right-click menu of the editor: clipboard commands, and table operations inside a Markdown table.</summary>
    private void SetupEditorContextMenu()
    {
        var menu = new ContextMenu();
        menu.Opening += (_, _) =>
        {
            menu.Items.Clear();
            if (ConflictAtCaret() is not null)
            {
                foreach (var id in new[] { "conflict.current", "conflict.incoming", "conflict.both" }) menu.Items.Add(Item(id, track: false));
                menu.Items.Add(new Separator());
            }
            foreach (var id in new[] { "edit.cut", "edit.copy", "edit.paste", "edit.selectAll" }) menu.Items.Add(Item(id, track: false));
            if (InTable)
            {
                menu.Items.Add(new Separator());
                foreach (var id in new[] { "md.table.rowAbove", "md.table.rowBelow", "md.table.colLeft", "md.table.colRight" }) menu.Items.Add(Item(id, track: false));
                menu.Items.Add(new Separator());
                foreach (var id in new[] { "md.table.delRow", "md.table.delCol", "md.table.delTable" }) menu.Items.Add(Item(id, track: false));
                menu.Items.Add(new Separator());
                menu.Items.Add(Item("md.table.editCell", track: false));
                menu.Items.Add(new Separator());
                // Styles act on the selected cells (or the current one).
                var styles = Sub("Menu.Md.Style");
                foreach (var id in new[] { "md.bold", "md.italic", "md.strike", "md.code", "md.highlight", "md.sub", "md.sup" }) styles.Items.Add(Item(id, track: false));
                menu.Items.Add(styles);
                menu.Items.Add(Item("md.clearFormat", track: false));
                menu.Items.Add(new Separator());
                foreach (var id in new[] { "md.table.rowUp", "md.table.rowDown", "md.table.colMoveLeft", "md.table.colMoveRight" }) menu.Items.Add(Item(id, track: false));
                menu.Items.Add(new Separator());
                foreach (var id in new[] { "md.table.selRow", "md.table.selCol", "md.table.copyCol", "md.table.split", "md.table.format" }) menu.Items.Add(Item(id, track: false));
            }
            else if (InMarkdown)
            {
                menu.Items.Add(new Separator());
                foreach (var id in new[] { "md.bold", "md.italic", "md.strike", "md.code", "md.highlight", "md.sub", "md.sup", "md.clearFormat" }) menu.Items.Add(Item(id, track: false));
                var heading = Sub("Menu.Md.Heading");
                foreach (var id in new[] { "md.h0", "md.h1", "md.h2", "md.h3", "md.h4", "md.h5", "md.h6" }) heading.Items.Add(Item(id, track: false));
                menu.Items.Add(heading);
                menu.Items.Add(new Separator());
                if (MarkdownCommands.InList(Editor, _markdown!))
                {
                    foreach (var id in new[] { "md.list.itemAbove", "md.list.itemBelow" }) menu.Items.Add(Item(id, track: false));
                    if (MarkdownCommands.InOrderedList(Editor, _markdown!)) menu.Items.Add(Item("md.list.renumber", track: false));
                }
                foreach (var id in new[] { "md.task", "md.image", "md.table.insert" }) menu.Items.Add(Item(id, track: false));
            }
        };
        Editor.ContextMenu = menu;

        // A right click outside the selection moves the caret first, so table commands act on the clicked cell.
        Editor.TextArea.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (!e.GetCurrentPoint(Editor.TextArea).Properties.IsRightButtonPressed) return;
            // A table drawn as a grid is one element per row: the clicked cell comes from the grid, not the text.
            if (_markdown?.GridSelection.OnContextClick(e) == true) return;
            var pos = Editor.GetPositionFromPoint(e.GetPosition(Editor));
            if (pos is not { } p) return;
            int offset = Editor.Document.GetOffset(p.Location);
            var sel = Editor.TextArea.Selection;
            if (sel.IsEmpty || !sel.Contains(offset)) Editor.TextArea.Caret.Position = p;
        }, RoutingStrategies.Tunnel);
    }
}
