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
using EelDitor.Core.Git;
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
    private bool _gitOnlyStartup;

    private static string? RequestedGitRoot(IEnumerable<string> targets)
    {
        string? target = targets.LastOrDefault(arg => arg.StartsWith(SingleInstance.GitArgumentPrefix, StringComparison.Ordinal));
        if (target is null) return null;
        string directory = target[SingleInstance.GitArgumentPrefix.Length..];
        return Directory.Exists(directory) ? GitService.FindRoot(directory) : null;
    }

    /// <summary>Creates the sidebar tabs' content: the document map under the file tree and the git panel.</summary>
    private void SetupSidebar()
    {
        SetupFileListModes();
        _documentMap = new DocumentMap(Editor);
        _documentMap.ApplyPalette(Palette);
        MapHost.Child = _documentMap;

        var panel = _gitPanel = new GitPanel();
        panel.RescanRequested += () => UpdateGitPanel(rescan: true);
        panel.RepositorySelected += root =>
        {
            _selectedGitRoot = root;
            UpdateGitPanel(rescan: true);
        };
        panel.StageRequested += rows => _ = GitOnRowsAsync(rows, GitService.StageAsync);
        panel.UnstageRequested += rows => _ = GitOnRowsAsync(rows, GitService.UnstageAsync);
        panel.DiscardRequested += rows => _ = DiscardRowsAsync(rows);
        panel.ShowChangesRequested += row => _ = ShowGitChangesAsync(row);
        panel.OpenRequested += row => _ = OpenGitFileAsync(row);
        panel.CommitRequested += message => _ = CommitAsync(message);
        panel.PushRequested += () => _ = PushAsync();
        panel.PullRequested += () => _ = PullAsync();
        panel.LogRequested += () => { if (panel.Root is { } root) ShowGitLog(root); };
        panel.ConsoleRequested += ShowGitConsole;
        // Static events: this window stops listening when it closes.
        Action<GitService.Command> started = c => Dispatcher.UIThread.Post(() => OnGitCommand(c, finished: false));
        Action<GitService.Command> finished = c => Dispatcher.UIThread.Post(() => OnGitCommand(c, finished: true));
        GitService.CommandStarted += started;
        GitService.CommandFinished += finished;
        Closed += (_, _) => { GitService.CommandStarted -= started; GitService.CommandFinished -= finished; _gitConsole?.Close(); };
        GitHost.Child = panel;
        // SelectionChanged bubbles: a click in a list inside a tab (e.g. the Git panel) must not count as a tab change.
        SideTabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, SideTabs) && ReferenceEquals(SideTabs.SelectedItem, GitTab)) UpdateGitPanel(rescan: true); };
    }

    private readonly List<(ToggleButton Button, FileListMode Mode)> _fileListModeButtons = [];

    /// <summary>The buttons of the list modes (Folders, Name, Date, Recent).</summary>
    internal StackPanel FileListModes { get; } = new();

    /// <summary>
    /// The buttons above the open files, a mini toolbar like the Git tab's: grouped by folder, or one list by name, by
    /// modification time or by order of opening.
    /// </summary>
    private void SetupFileListModes()
    {
        foreach (var (mode, label) in new[] { (FileListMode.Folders, "Panel.ByFolder"), (FileListMode.Name, "Panel.ByName"), (FileListMode.Modified, "Panel.ByDate"), (FileListMode.Opened, "Panel.ByRecent") })
        {
            var b = new ToggleButton { Content = Loc.T(label), Focusable = false };
            ToolTip.SetTip(b, Loc.T(label + "Tip"));
            b.Click += (_, _) => SetFileListMode(mode);
            _fileListModeButtons.Add((b, mode));
        }
        FileListModesHost.Child = ButtonBar.Strip(_fileListModeButtons.Select(x => (Button)x.Button).ToList(), FileListModes);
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
        try { status = await GitService.StatusAsync(root); }
        catch (Exception ex) when (ex is IOException or System.ComponentModel.Win32Exception) { status = null; }
        if (_gitScans[root] != version) return;
        _gitScans[root] = 0;
        if (status is null) _gitStatus.Remove(root);
        else _gitStatus[root] = status;
        ApplyGitStatus();
    }

    /// <summary>Follows the active file until a repository is selected explicitly.</summary>
    private void UpdateGitPanel(bool rescan = false)
    {
        if (_gitPanel is null || !ReferenceEquals(SideTabs.SelectedItem, GitTab)) return;
        string? activeRoot = _active?.FilePath is { } p ? GitService.FindRoot(p) : null;
        string[] roots = _files.Documents.Where(doc => doc.FilePath is not null).Select(doc => doc.DirectoryPath)
            .Distinct(RepositoryComparer).Select(GitService.FindRoot)
            .Append(_launchedGitRoot).OfType<string>().Distinct(RepositoryComparer).Order(RepositoryComparer).ToArray();
        if (_selectedGitRoot is not null && !roots.Contains(_selectedGitRoot, RepositoryComparer)) _selectedGitRoot = null;
        string? root = roots.FirstOrDefault(candidate => RepositoryComparer.Equals(candidate, _selectedGitRoot ?? activeRoot))
            ?? roots.FirstOrDefault();
        _gitPanel.SetRepositories(roots, root);
        if (root is null)
        {
            _gitPanel.Show(null, GitService.KnownAvailable ? Loc.T("Git.NoRepositoryHint") : Loc.T("Git.NotAvailable"));
            return;
        }
        if (!GitService.KnownAvailable)
        {
            _gitPanel.Show(null, Loc.T("Git.NotAvailable"));
            return;
        }
        bool scanned = _gitScans.TryGetValue(root, out int scan);
        if (_gitStatus.TryGetValue(root, out var status)) _gitPanel.Show(status);
        else _gitPanel.Show(null, rescan || !scanned || scan != 0 ? Loc.T("Git.LogLoading") : Loc.T("Git.Failed"));
        if (rescan || !scanned) _ = RefreshGitAsync(root);
    }

    // ---------------------------------------------------------------- operations

    private async Task GitOnRowsAsync(IReadOnlyList<GitRow> rows, Func<string, IEnumerable<string>, Task<GitService.Result>> op)
    {
        if (rows.Count == 0 || _gitPanel?.Root is not { } root) return;
        await op(root, rows.Select(x => x.Entry.RelativePath)); // a failure opens the git console
        await RefreshGitAsync(root);
    }

    private async Task DiscardRowsAsync(IReadOnlyList<GitRow> rows)
    {
        if (rows.Count == 0 || _gitPanel?.Root is not { } root) return;
        string names = string.Join(Environment.NewLine, rows.Take(10).Select(r => r.Entry.RelativePath)) + (rows.Count > 10 ? Environment.NewLine + "…" : "");
        if (await Dialogs.Ask(this, "git", Loc.T("Git.ConfirmDiscard", names), Loc.T("Git.Discard"), Loc.T("Button.Cancel")) != 0) return;
        await GitService.DiscardAsync(root, rows.Select(row => row.Entry.RelativePath));
        await RefreshGitAsync(root);
        PollFilesOnDisk(); // reload open files that git just changed
    }

    private async Task CommitAsync(string message)
    {
        if (_gitPanel?.Root is not { } root) return;
        if (_files.Documents.Any(d => d.IsDirty && d.FilePath is { } path && RepositoryComparer.Equals(root, GitService.FindRoot(path)))
            && await Dialogs.Ask(this, "git", Loc.T("Git.UnsavedBeforeCommit"), Loc.T("Git.Commit"), Loc.T("Button.Cancel")) != 0)
            return;
        _gitPanel.SetInfo(root, Loc.T("Git.Committing"));
        var r = await GitService.CommitAsync(root, message);
        if (r.ExitCode != 0) _gitPanel.SetInfo(root, Loc.T("Git.Failed")); // the git console shows why
        else
        {
            _gitPanel.ClearCommitMessage(root, message);
            _gitPanel.SetInfo(root, Loc.T("Git.Committed"));
            await RefreshHeadDiffAsync(root);
        }
        await RefreshGitAsync(root);
    }

    /// <summary>Push: the git console opens and shows what git says (where it went, or why it failed).</summary>
    private async Task PushAsync()
    {
        if (_gitPanel?.Root is not { } root) return;
        _gitPanel.SetInfo(root, Loc.T("Git.Pushing"));
        ShowGitConsole();
        var r = await GitService.PushAsync(root);
        _gitPanel.SetInfo(root, Loc.T(r.ExitCode == 0 ? "Git.Pushed" : "Git.Failed"));
        await RefreshGitAsync(root);
    }

    /// <summary>
    /// Pull without merging (fast-forward only), so it never leaves conflicts in the files: when both sides have new
    /// commits, git changes nothing and the console says what to do. Files changed by the pull are reloaded (or, when
    /// they have unsaved changes, reported as changed on disk).
    /// </summary>
    private async Task PullAsync()
    {
        if (_gitPanel?.Root is not { } root) return;
        if (_files.Documents.Any(d => d.IsDirty && d.FilePath is { } path && RepositoryComparer.Equals(root, GitService.FindRoot(path)))
            && await Dialogs.Ask(this, "git pull", Loc.T("Git.UnsavedBeforePull"), Loc.T("Git.Pull"), Loc.T("Button.Cancel")) != 0)
            return;
        _gitPanel.SetInfo(root, Loc.T("Git.Pulling"));
        ShowGitConsole();
        var r = await GitService.PullAsync(root);
        _gitPanel.SetInfo(root, Loc.T(r.ExitCode == 0 ? "Git.Pulled" : "Git.Failed"));
        PollFilesOnDisk();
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
        if (finished && command.Result is { ExitCode: not 0 }) ShowGitConsole();
        _gitConsole?.Refresh();
    }

    /// <summary>Whether the Git tab shows this repository or one of the open files is in it.</summary>
    private bool ShowsRepository(string root)
    {
        static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        string r = Norm(root);
        return (_gitPanel?.Root is { } shown && RepositoryComparer.Equals(Norm(shown), r))
            || (_launchedGitRoot is { } launched && RepositoryComparer.Equals(Norm(launched), r))
            || _files.Documents.Any(d => d.FilePath is { } path && RepositoryComparer.Equals(GitService.FindRoot(path), root));
    }

    /// <summary>
    /// A hint under a failed command: a pull only fast-forwards, so diverged branches need the user's decision; a
    /// revert or cherry-pick that stopped on a conflict waits for it to be resolved, continued or aborted.
    /// </summary>
    private static string? GitNote(GitService.Command command)
    {
        if (command.Result is not { ExitCode: not 0 }) return null;
        string line = command.CommandLine;
        if (line.StartsWith("git pull", StringComparison.Ordinal)) return Loc.T("Git.PullHint");
        if (line.StartsWith("git revert ", StringComparison.Ordinal)) return Loc.T("Git.SequenceHint", "revert");
        if (line.StartsWith("git cherry-pick ", StringComparison.Ordinal)) return Loc.T("Git.SequenceHint", "cherry-pick");
        return null;
    }

    private void ShowGitConsole()
    {
        if (!IsVisible) return;
        if (_gitConsole is { } open) { open.Refresh(); open.Activate(); return; }
        var window = _gitConsole = new GitConsoleWindow(_gitCommands, GitNote, () => _gitCommands.Clear());
        window.Closed += (_, _) => _gitConsole = null;
        window.Show(this);
    }

    /// <param name="path">The file or directory (relative to the root) whose history to show; null: keep the filters.</param>
    internal GitLogWindow ShowGitLog(string root, string? path = null)
    {
        if (_gitLog is { } open && RepositoryComparer.Equals(open.Root, root))
        {
            if (path is not null) _ = open.ShowPathAsync(path);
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
        int request = ++_gitShowRequest;
        bool Current() => request == _gitShowRequest && RepositoryComparer.Equals(_gitPanel?.Root, root);
        var e = row.Entry;
        if (e.IsConflict)
        {
            var doc = _files.FindByPath(e.FullPath) ?? await OpenFileAsync(e.FullPath);
            if (doc is not null) await CompareConflictSidesAsync(doc);
            return;
        }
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
            if (shown is { IsHex: true }) { CloseDiff(); SetStatusMessage(Loc.T("Hex.NoCompare")); return; }
            OpenDiff($"HEAD: {rel}", DiffView.ReadOnlyDocument(head), false, $"{Loc.T("Git.Index")}: {rel}", DiffView.ReadOnlyDocument(index), false, e.FullPath);
            _headComparison = new(root, rel, null, e.OriginalPath);
            RefreshCommandStates();
            return;
        }
        byte[]? baseBytes = e.IsUntracked ? null : await GitService.ShowAsync(root, ":", rel) ?? await GitService.ShowAsync(root, "HEAD", rel);
        if (!Current()) return;
        var open = _files.FindByPath(e.FullPath) ?? await OpenToCompareAsync(e.FullPath);
        if (!Current()) return;
        string? baseRevision = e.IsUntracked ? null : ":";
        if (open is not null)
        {
            Activate(open);
            if (open.IsHex) { CloseDiff(); SetStatusMessage(Loc.T("Hex.NoCompare")); return; }
            OpenDiff($"{Loc.T("Git.Index")}: {rel}", baseBytes is null ? "" : DecodeFor(open, baseBytes),
                Loc.T("Diff.Working", open.FileName), open.Document, true, e.FullPath);
            _headComparison = new(root, rel, open, e.OriginalPath, baseRevision);
            RefreshCommandStates();
            return;
        }
        // Deleted from the work tree: nothing to edit on the right.
        OpenDiff($"{Loc.T("Git.Index")}: {rel}", DiffView.ReadOnlyDocument(Decode(baseBytes)), false,
            Loc.T("Diff.Working", Path.GetFileName(rel)), DiffView.ReadOnlyDocument(""), false, e.FullPath);
        _headComparison = new(root, rel, null, e.OriginalPath, baseRevision, Right: null);
        RefreshCommandStates();
    }

    /// <summary>Counts the git tab's requests: a comparison still being read gives way to a later click or "Open file".</summary>
    private int _gitShowRequest;

    /// <summary>
    /// "Open file" (or a double click) in the git tab: the file in the editor, to edit, not the comparison that
    /// selecting its row showed (both used to end in the same comparison).
    /// </summary>
    private async Task OpenGitFileAsync(GitRow row)
    {
        ++_gitShowRequest;
        CloseDiff();
        if (await OpenFileAsync(row.Entry.FullPath) is { } doc) doc.OpenedToCompare = false; // the user's own now
    }

    /// <summary>A file opened only to be compared from the Git tab (see <see cref="EditorDocument.OpenedToCompare"/>).</summary>
    private async Task<EditorDocument?> OpenToCompareAsync(string path)
    {
        if (!File.Exists(path)) return null;
        var doc = await OpenFileAsync(path);
        if (doc is not null) doc.OpenedToCompare = true;
        return doc;
    }

    // ---------------------------------------------------------------- file context menu: Git ›

    private MenuItem BuildGitMenu(EditorDocument doc)
    {
        var menu = new MenuItem { Header = "Git" };
        string? path = doc.FilePath;
        string? root = path is not null && GitService.KnownAvailable ? GitService.FindRoot(path) : null;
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
            mi.Click += async (_, _) => { await action(); await RefreshGitAsync(root); };
            return mi;
        }
        static async Task Run(Task<GitService.Result> op) => await op; // a failure opens the git console
        var entry = _gitStatus.GetValueOrDefault(root)?.Entries.FirstOrDefault(e => string.Equals(e.FullPath, path, StringComparison.OrdinalIgnoreCase));
        bool untracked = letter == "?";
        bool tracked = !untracked;

        menu.Items.Add(M("Menu.Compare.History", () => ShowHistoryAsync(doc)));
        menu.Items.Add(M("Menu.Compare.WithHead", () => CompareWithHeadAsync(doc), tracked));
        menu.Items.Add(new Separator());
        if (untracked) menu.Items.Add(M("Git.Add", () => Run(GitService.StageAsync(root, [rel]))));
        else menu.Items.Add(M("Git.Stage", () => Run(GitService.StageAsync(root, [rel])), entry?.HasUnstaged == true));
        menu.Items.Add(M("Git.Unstage", () => Run(GitService.UnstageAsync(root, [rel])), entry?.HasStaged == true));
        menu.Items.Add(M("Git.Revert", async () =>
        {
            if (doc.IsDirty && await Dialogs.Ask(this, "git", Loc.T("Git.RevertDiscardsEditor"), Loc.T("Git.Revert"), Loc.T("Button.Cancel")) != 0) return;
            if (await Dialogs.Ask(this, "git", Loc.T("Git.ConfirmDiscard", rel), Loc.T("Git.Revert"), Loc.T("Button.Cancel")) != 0) return;
            await Run(GitService.DiscardAsync(root, [rel]));
            await ReloadAsync(doc, doc.Encoding);
        }, tracked && entry?.WorkTree is not null and not ' '));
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
                    Process.Start(new ProcessStartInfo("powershell.exe") { WorkingDirectory = directory, UseShellExecute = true });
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
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                string candidate = Path.Combine(dir.Trim('"'), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch (ArgumentException) { }
        }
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
