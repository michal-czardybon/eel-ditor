using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Files;
using EelDitor.Core.Git;
using EelDitor.Core.Svn;
using EelDitor.Core.Text;
using TextMateSharp.Grammars;

namespace EelDitor.App.Views;

public partial class MainWindow
{
    private DiffView? _diffView;
    private HeadComparison? _headComparison;
    private bool _diskComparison;
    private int _headRefreshVersion;

    /// <summary>
    /// A comparison with git: <paramref name="Base"/> is the revision on the left ("HEAD", ":" the index, null nothing:
    /// an untracked file); the right is the live <paramref name="Document"/>, or without one the revision
    /// <paramref name="Right"/> (":" for a staged change; null: a deleted file, nothing to read).
    /// </summary>
    private sealed record HeadComparison(string Root, string Path, EditorDocument? Document, string? OriginalPath = null,
        string? Base = "HEAD", string? Right = ":");

    internal DiffView? CurrentDiffView => _diffView;

    /// <summary>
    /// The document that was shown before a comparison of no open document (<see cref="SetActiveDocumentAside"/>);
    /// it is shown again when the comparison ends.
    /// </summary>
    private EditorDocument? _documentBeforeDiff;

    /// <summary>
    /// Before a comparison of no open document (a file of a commit from the git log, a file deleted from the work tree):
    /// no document is active under it, so nothing (a command, the file's header, "with disk") is about a document not in
    /// sight. The document shown until now comes back when the comparison ends.
    /// </summary>
    internal void SetActiveDocumentAside()
    {
        var shown = _active ?? _documentBeforeDiff;
        _documentBeforeDiff = null; // the comparison this one replaces does not bring it back first
        CloseDiff();
        Activate(null);
        _documentBeforeDiff = shown;
    }
    private DiffLinePanel? _diffLinePanel;

    /// <summary>
    /// A comparison's left side read from a file (Compare with disk, with a file not open): Refresh reads it again.
    /// Open documents need nothing: the comparison follows their edits as they are made.
    /// </summary>
    private (string Path, EditorDocument? DecodeAs)? _diffLeftFile;

    /// <summary>
    /// F5 while comparing (WinMerge's Refresh): what the comparison was made of is read again (the file on disk, the
    /// commit, the index) and compared anew, e.g. after the file was changed by another program.
    /// </summary>
    internal async Task RefreshDiffAsync()
    {
        if (_diffView is not { } view) return;
        if (_headComparison is { } comparison) await RefreshHeadDiffAsync(comparison.Root);
        else if (_diffLeftFile is { } source && File.Exists(source.Path))
        {
            byte[] bytes;
            try { bytes = await File.ReadAllBytesAsync(source.Path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { SetStatusMessage(ex.Message); return; }
            if (!ReferenceEquals(view, _diffView)) return;
            await view.RefreshSnapshotsAsync(source.DecodeAs is { } doc ? DecodeFor(doc, bytes) : TextFile.Decode(bytes).Text, null);
        }
        if (!ReferenceEquals(view, _diffView)) return;
        await view.RecomputeNowAsync();
        SetStatusMessage(Loc.T("Diff.Refreshed"));
    }

    /// <summary>F7 / Shift+F7: the next or previous change; at the last or first one the status bar says so.</summary>
    private void GoToDiffChange(int direction)
    {
        if (_diffView is not { } view) return;
        if (!view.GoToChange(direction)) SetStatusMessage(Loc.T(direction > 0 ? "Diff.NoNextChange" : "Diff.NoPreviousChange"));
    }

    /// <summary>Opens a comparison with a read-only left side (HEAD, disk version, commit).</summary>
    internal void OpenDiff(string leftTitle, string leftText, string rightTitle, TextDocument right, bool rightEditable, string? path, bool onDisk = false) =>
        OpenDiff(leftTitle, DiffView.ReadOnlyDocument(leftText), false, rightTitle, right, rightEditable, path, onDisk);

    internal void OpenDiff(string leftTitle, TextDocument left, bool leftEditable, string rightTitle, TextDocument right, bool rightEditable, string? path, bool onDisk = false)
    {
        // Bytes are not compared as text.
        if (path is not null && _files.FindByPath(path) is { IsHex: true }) { SetStatusMessage(Loc.T("Hex.NoCompare")); return; }
        CloseSecondaryPane();
        SetPreviewVisible(false);
        CloseDiff();
        _diffLeftFile = null;
        if (_findBar?.IsVisible == true) CloseFindBar();
        var view = new DiffView(leftTitle, left, leftEditable, rightTitle, right, rightEditable, Palette, Editor.FontFamily, Editor.FontSize,
            path is null ? null : Path.GetExtension(path),
            Palette == EelDitor.App.Editor.EditorPalette.Light ? ThemeName.LightPlus : ThemeName.DarkPlus);
        view.CloseRequested += CloseDiff;
        _diffBrowsingSince = null;
        view.Browsed += NoteDiffBrowsing;
        view.SetWhitespace(ShowsSpaces, ShowsEndOfLine);
        view.ActiveEditorChanged += OnActiveDocumentChangedForSearch;
        view.SelectionChanged += RefreshToolbarStates;
        view.SyncScroll = _settings.DiffSyncScroll;
        view.SyncScrollChanged += on => { _settings.DiffSyncScroll = on; RefreshCommandStates(); };
        view.WordMode = _settings.DiffWordMode;
        // The word view shows both versions in one text: the panel with the current line of each side is not needed.
        view.WordModeChanged += on =>
        {
            _settings.DiffWordMode = on;
            UpdateConfidentialCover();
            FollowDiffInMap(view);
            OnActiveDocumentChangedForSearch();
            RefreshCommandStates();
        };
        // The map follows the comparison and marks its changed lines.
        view.CurrentLineChanged += () => _documentMap?.RefreshChanges();
        _diffView = view;
        _diskComparison = onDisk;
        if (onDisk) UpdateInfoBar();    // no "Compare" button while in the comparison
        view.CurrentLineChanged += RefreshToolbarStates;
        UpdateDocumentHeader();
        SetAsideSelection();
        Editor.IsVisible = false;
        // Under the cover of a hidden confidential document, as the editor.
        EditorHost.Children.Insert(EditorHost.Children.IndexOf(ConfidentialCover), view);

        var linePanel = new DiffLinePanel();
        linePanel.SetFont(Editor.FontFamily, Editor.FontSize);
        linePanel.PanelHeight = _settings.DiffLinePanelHeight;
        linePanel.PanelHeightChanged += h => _settings.DiffLinePanelHeight = h;
        view.CurrentLineChanged += () => linePanel.Show(view);
        _diffLinePanel = linePanel;
        DiffLineHost.Child = linePanel;
        linePanel.Show(view);
        FollowDiffInMap(view);
        UpdateConfidentialCover();
        UpdateDiffTools();
        UpdateConflictBar();
        RefreshCommandStates();
        ReleaseTemporaryDocuments(); // the comparison it replaced may have been the last to show one
        view.ShowFirstChange(ReferenceEquals(Editor.Document, right) ? _textMate : null);
    }

    /// <summary>The document map shows what the comparison shows (the working side or the word view), with its changes.</summary>
    private void FollowDiffInMap(DiffView view) => _documentMap?.Follow(view.VisibleEditor, view.ChangedLines);

    private (TextDocument Document, ITextSourceVersion Version, AvaloniaEdit.Editing.Selection Selection, int Caret)? _selectionAside;

    /// <summary>A hidden editor keeps no selection (<see cref="EelDitor.App.Editor.HiddenSelection"/>).</summary>
    private void SetAsideSelection()
    {
        _selectionAside = Editor.SelectionLength > 0 ? (Editor.Document, Editor.Document.Version, Editor.TextArea.Selection, Editor.CaretOffset) : null;
        Editor.TextArea.ClearSelection();
    }

    /// <summary>The selection comes back with the editor, unless the text changed meanwhile.</summary>
    private void RestoreSelection()
    {
        if (_selectionAside is { } aside && ReferenceEquals(aside.Document, Editor.Document) && aside.Version == Editor.Document.Version)
        {
            Editor.TextArea.Selection = aside.Selection;
            Editor.CaretOffset = aside.Caret;
        }
        _selectionAside = null;
    }

    internal void CloseDiff()
    {
        if (_diffView is null) return;
        if (_findBar?.IsVisible == true) CloseFindBar();
        int caret = _diffView.RightEditor.CaretOffset;
        bool sameDoc = ReferenceEquals(_diffView.RightEditor.Document, Editor.Document);
        EditorHost.Children.Remove(_diffView);
        _diffView = null;
        DetachSearchHighlighter();
        _headComparison = null;
        bool wasDisk = _diskComparison;
        _diskComparison = false;
        if (wasDisk) UpdateInfoBar();   // its "Compare" button is back
        _documentMap?.Follow(null);
        UpdateDocumentHeader();
        _diffLinePanel = null;
        DiffLineHost.Child = null;
        UpdateConfidentialCover();
        UpdateDiffTools();
        UpdateConflictBar();
        Editor.IsVisible = true;
        if (sameDoc) Editor.CaretOffset = Math.Min(caret, Editor.Document.TextLength);
        RestoreSelection();
        Editor.TextArea.Caret.BringCaretToView();
        Editor.Focus();
        RefreshCommandStates();
        if (_documentBeforeDiff is { } back)
        {
            _documentBeforeDiff = null;
            Activate(back.IsClosed ? _files.MostRecentlyUsed().FirstOrDefault() : back);
        }
        ReleaseTemporaryDocuments();
    }

    private static string DecodeFor(EditorDocument doc, byte[] bytes) =>
        TextFile.Decode(bytes, doc.Encoding.IsUnicode ? null : doc.Encoding).Text;

    /// <summary>The repository of a file, for a command on it; null after the reason was shown.</summary>
    private async Task<string?> RepositoryOfAsync(EditorDocument doc)
    {
        string? root = Repositories.FindRoot(doc.FilePath!);
        if (root is not null && Repositories.IsSvn(root))
        {
            if (SvnService.IsAvailable) return root;
            await Dialogs.Info(this, AppInfo.Name, Loc.T("Svn.NotAvailable"));
            return null;
        }
        if (!await GitService.AvailableAsync()) { await Dialogs.Info(this, AppInfo.Name, Loc.T("Git.NotAvailable")); return null; }
        if (root is null) await Dialogs.Info(this, AppInfo.Name, Loc.T("Git.NotInRepo", doc.FileName));
        return root;
    }

    internal async Task CompareWithHeadAsync(EditorDocument doc)
    {
        if (doc.FilePath is null) return;
        if (doc.IsHex) { SetStatusMessage(Loc.T("Hex.NoCompare")); return; }
        if (await RepositoryOfAsync(doc) is not { } root) return;
        using var busy = Busy();
        string rel = GitService.RelativePath(root, doc.FilePath);
        var bytes = await RevisionAsync(root, "HEAD", rel);
        if (doc.IsClosed) return; // closed while git was asked
        Activate(doc);
        OpenDiff($"{HeadName(root)}: {rel}", bytes is null ? "" : DecodeFor(doc, bytes),
            Loc.T("Diff.Working", doc.FileName), doc.Document, rightEditable: true, doc.FilePath);
        _headComparison = new(root, rel, doc);
        RefreshCommandStates();
        if (bytes is null) SetStatusMessage(Loc.T("Git.NotInHead", rel));
    }

    private Task _headRefresh = Task.CompletedTask;

    private Task RefreshHeadDiffAsync(string root)
    {
        var refresh = RefreshHeadDiffCoreAsync(root);
        if (!refresh.IsCompleted) _headRefresh = refresh;
        return refresh;
    }

    /// <summary>
    /// Until the comparison shows what git has now. A refresh overtaken by a newer one (the index is watched) ends at once,
    /// with the old texts still shown; the newer one puts the new texts in.
    /// </summary>
    private async Task HeadDiffRefreshedAsync()
    {
        while (_headRefresh is { IsCompleted: false } running) await running;
    }

    private async Task RefreshHeadDiffCoreAsync(string root)
    {
        if (_diffView is not { } view || _headComparison is not { } comparison
            || !RepositoryComparer.Equals(comparison.Root, root)) return;
        int version = ++_headRefreshVersion;
        byte[]? head = null;
        if (comparison.Base is { } baseRevision)
        {
            head = await RevisionAsync(root, baseRevision, comparison.Path);
            // A file not in the index (yet) is compared with HEAD, as when it was opened.
            if (head is null && baseRevision == ":") head = await RevisionAsync(root, "HEAD", comparison.Path);
            if (head is null && comparison.OriginalPath is { } original)
                head = await RevisionAsync(root, "HEAD", original);
        }
        // A new file, compared with nothing: once it is added (here or in a console) the index has it.
        else head = await RevisionAsync(root, ":", comparison.Path);

        // An editable working side stays attached to its live document. A staged comparison has two snapshots.
        var index = comparison is { Document: null, Right: { } rightRevision } ? await GitService.ShowAsync(root, rightRevision, comparison.Path) : null;
        if (!ReferenceEquals(view, _diffView) || version != _headRefreshVersion) return;
        if (comparison.Base is null && head is not null && ReferenceEquals(comparison, _headComparison)) _headComparison = comparison with { Base = ":" };
        string Decode(byte[]? bytes) => bytes is null ? ""
            : comparison.Document is { } doc ? DecodeFor(doc, bytes) : TextFile.Decode(bytes).Text;
        string left = Decode(head);
        string? right = comparison is { Document: null, Right: not null } ? Decode(index) : null;
        await view.RefreshSnapshotsAsync(left, right);
    }

    internal async Task CompareWithDiskAsync(EditorDocument doc)
    {
        if (doc.FilePath is null || !File.Exists(doc.FilePath)) return;
        if (doc.IsHex) { SetStatusMessage(Loc.T("Hex.NoCompare")); return; }
        var bytes = await File.ReadAllBytesAsync(doc.FilePath);
        if (doc.IsClosed) return; // closed while the file was read
        Activate(doc);
        OpenDiff(Loc.T("Diff.OnDisk", doc.FileName, DiskTime(doc.FilePath)), DecodeFor(doc, bytes),
            Loc.T(doc.IsDirty ? "Diff.EditorUnsaved" : "Diff.Editor", doc.FileName), doc.Document, true, doc.FilePath, onDisk: true);
        if (_diffView is not null) _diffLeftFile = (doc.FilePath, doc);
    }

    private async Task CompareWithFileAsync()
    {
        if (_active is null) return;
        var result = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Loc.T("Menu.Compare.WithFile"), AllowMultiple = false });
        if (result.FirstOrDefault()?.TryGetLocalPath() is not { } path) return;
        // A file that is already open is compared live, so changes can be copied into it too.
        if (_files.FindByPath(path) is { } open && !ReferenceEquals(open, _active))
        {
            OpenDiff(path, open.Document, true, _active.FilePath ?? _active.FileName, _active.Document, true, _active.FilePath ?? path);
            return;
        }
        string text = TextFile.Decode(await File.ReadAllBytesAsync(path)).Text;
        OpenDiff(path, text, _active.FilePath ?? _active.FileName, _active.Document, true, _active.FilePath ?? path);
        if (_diffView is not null) _diffLeftFile = (path, null);
    }

    private Task CompareDocumentsAsync(EditorDocument left, EditorDocument right)
    {
        Activate(right);
        OpenDiff(left.FilePath ?? left.FileName, left.Document, true, right.FilePath ?? right.FileName, right.Document, true, right.FilePath);
        return Task.CompletedTask;
    }

    // ---------------------------------------------------------------- history

    /// <summary>The file the history in the bottom panel is of; null: of none (a document without a file).</summary>
    private string? _historyFile;
    private int _historyRequest;
    private bool _historyPosted;

    /// <summary>The history was asked for and is being read: the button is on already; counted, as one can follow another.</summary>
    private int _historyOpening;

    /// <summary>The history is the bottom panel, or is about to be.</summary>
    private bool HistoryShown => _historyOpening > 0 || ResultsHost.IsVisible && ResultsHost.Child is HistoryPanel;

    /// <summary>
    /// The button, the menu and the keys turn the panel on and off: it follows the file shown, so it is a state of the window and
    /// not something done to a file (user's request).
    /// </summary>
    private void ToggleHistory()
    {
        if (!HistoryShown)
        {
            if (_active is not null) ShowHistoryAsync(_active).Watch();
            return;
        }
        ++_historyRequest; // one still being read does not come
        _historyOpening = 0;
        if (ResultsHost.Child is HistoryPanel) SetResultsVisible(false);
        else RefreshCommandStates();
    }

    /// <summary>The history of a file, from its menu too: it is shown whatever is there.</summary>
    private async Task ShowHistoryAsync(EditorDocument doc)
    {
        if (doc.FilePath is null) return;
        int request = ++_historyRequest;
        ++_historyOpening;
        try
        {
            if (await RepositoryOfAsync(doc) is not { } root || doc.IsClosed || request != _historyRequest) return;
            Activate(doc); // also from the menu of another file: the history is always of the file shown
            await LoadHistoryAsync(doc.FilePath, root, ask: true, open: true);
        }
        finally
        {
            if (_historyOpening > 0) _historyOpening--;
            RefreshCommandStates();
        }
    }

    /// <summary>
    /// The history in the bottom panel is of the document shown: with another one it is read anew (user's report: it stayed
    /// the history of the file it was opened for). An old version of a file has the file's history. Posted: a document can be
    /// shown for a moment on the way to another.
    /// </summary>
    private void FollowHistory()
    {
        if (_historyPosted || !ResultsHost.IsVisible || ResultsHost.Child is not HistoryPanel) return;
        _historyPosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _historyPosted = false;
            if (!ResultsHost.IsVisible || ResultsHost.Child is not HistoryPanel) return;
            string? path = _active?.Version?.FullPath ?? _active?.FilePath;
            if (path is null ? _historyFile is null : FolderFiles.PathComparer.Equals(path, _historyFile)) return;
            string? root = path is null ? null : Repositories.FindRoot(path);
            if (root is not null && !(Repositories.IsSvn(root) ? SvnService.IsAvailable : GitService.IsAvailable)) root = null;
            LoadHistoryAsync(path, root, ask: false, open: false).Watch();
        }, DispatcherPriority.Background);
    }

    /// <summary>
    /// Fills the bottom panel (and opens it). What it shows stays until the commits are read: an empty table in between was
    /// only a blink. When that takes longer, the panel says that it is reading, not under the commits of another file.
    /// </summary>
    private async Task LoadHistoryAsync(string? path, string? root, bool ask, bool open)
    {
        int request = ++_historyRequest;
        _historyFile = path;
        void Place(HistoryPanel panel)
        {
            if (request != _historyRequest) return;                              // another file is shown by now
            if (!open && ResultsHost.Child is not HistoryPanel) return;          // the search results are
            if (open) SetResultsVisible(true); // first: the first time it puts the search results there
            open = false;
            ResultsHost.Child = panel;
        }
        if (path is null || root is null)
        {
            Place(HistoryOf(null, "", path is null ? "" : Path.GetFileName(path), []));
            return;
        }
        string rel = GitService.RelativePath(root, path);
        var reading = FileHistoryAsync(root, rel, ask);
        if (await Task.WhenAny(reading, Task.Delay(BusyAfter)) != reading) Place(HistoryOf(path, root, rel, null));
        Place(HistoryOf(path, root, rel, await reading));
    }

    private HistoryPanel HistoryOf(string? path, string root, string name, IReadOnlyList<GitCommit>? commits)
    {
        var panel = new HistoryPanel(name, commits, _settings, Editor.FontFamily, svn: root.Length > 0 && Repositories.IsSvn(root));
        panel.CloseRequested += () => SetResultsVisible(false);
        if (path is null) return panel;
        // The file may have been closed meanwhile (an old version of it is shown): it is opened again.
        async Task WithFile(Func<EditorDocument, Task> action)
        {
            if (await OpenFileAsync(path, activate: false) is { } doc) await action(doc);
        }
        panel.TextSizeChanged += SaveLogTextSize;
        panel.CompareCommit += c => WithFile(doc => CompareCommitAsync(doc, root, c)).Watch();
        panel.CompareWithCurrent += c => WithFile(doc => CompareCommitWithCurrentAsync(doc, root, c)).Watch();
        panel.OpenRevision += c => ShowVersionAsync(root, c, path).Watch();
        panel.LogRequested += c => ShowLogAtAsync(root, name, c).Watch();
        return panel;
    }

    /// <summary>"Show changes" of an old version shown: what its commit changed, over the version, which is back when it is closed.</summary>
    private async Task ShowVersionChangesAsync(EditorDocument doc, OldVersion version)
    {
        using var busy = Busy();
        int request = ++_gitShowRequest;
        var commit = version.Commit;
        string? parent = await ParentRevisionAsync(version.Root, commit.Hash);
        var before = parent is null ? null : await RevisionAsync(version.Root, parent, commit.PathAtCommit);
        if (request != _gitShowRequest || !ReferenceEquals(doc, _active)) return;
        OpenDiff($"{(parent is null ? "∅" : Short(parent))}: {commit.PathAtCommit}", before is null ? "" : DecodeFor(doc, before),
            $"{commit.ShortHash}: {commit.Subject}", doc.Document, rightEditable: false, version.FullPath);
    }

    private async Task CompareCommitAsync(EditorDocument doc, string root, GitCommit commit)
    {
        using var busy = Busy();
        string? parent = await ParentRevisionAsync(root, commit.Hash);
        var after = await RevisionAsync(root, commit.Hash, commit.PathAtCommit) ?? [];
        byte[] before = [];
        if (parent is not null)
        {
            // The file may have had another name in the parent (renames are followed by git log --follow).
            before = await RevisionAsync(root, parent, commit.PathAtCommit) ?? [];
        }
        // The history stays shown after its file was closed: the comparison is of the file opened again, shown under it.
        if (await StillOpenAsync(doc) is not { } current) return;
        Activate(current);
        OpenDiff($"{(parent is null ? "∅" : Short(parent))}: {commit.PathAtCommit}", DecodeFor(current, before),
            $"{commit.ShortHash}: {commit.Subject}", new TextDocument(DecodeFor(current, after)), rightEditable: false, current.FilePath);
    }

    private async Task CompareCommitWithCurrentAsync(EditorDocument doc, string root, GitCommit commit)
    {
        using var busy = Busy();
        var bytes = await RevisionAsync(root, commit.Hash, commit.PathAtCommit) ?? [];
        // The history stays shown after its file was closed: the comparison is with the file opened again.
        if (await StillOpenAsync(doc) is not { } current) return;
        Activate(current);
        OpenDiff($"{commit.ShortHash}: {commit.Subject}", DecodeFor(current, bytes), Loc.T("Diff.Working", current.FileName), current.Document, true, current.FilePath);
    }

    // ---------------------------------------------------------------- status in the files panel

    private readonly Dictionary<string, GitStatus> _gitStatus = new(RepositoryComparer);
    private readonly Dictionary<string, DispatcherTimer> _gitTimers = new(RepositoryComparer);

    private void RequestGitRefresh(EditorDocument doc)
    {
        if (doc.FilePath is null) return;
        if (Repositories.FindRoot(doc.FilePath) is { } root) RequestGitRefresh(root);
    }

    private void RequestGitRefresh(string root)
    {
        if (!Repositories.KnownAvailable(root)) return;
        if (!_gitTimers.TryGetValue(root, out var timer))
        {
            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, async (s, _) =>
            {
                ((DispatcherTimer)s!).Stop();
                await RefreshGitAsync(root);
            });
            _gitTimers[root] = timer;
        }
        timer.Stop();
        timer.Start();
    }

    private void RequestGitRefreshAll()
    {
        foreach (var d in _files.Documents) RequestGitRefresh(d);
        // The repository in the Git tab may have no open file: one deleted there is closed, and when it was brought back
        // outside the editor (the Recycle Bin, a console) the tab went on listing it as deleted.
        if (_gitPanel?.Root is { } shown) RequestGitRefresh(shown);
    }

    private void ApplyGitStatus()
    {
        foreach (var d in _files.Documents)
        {
            if (d.FilePath is null) { d.GitStatus = ""; d.GitRoot = null; continue; }
            var st = StatusFor(d.FilePath);
            d.GitRoot = st?.Root;
            d.GitStatus = st is not null && st.Files.TryGetValue(d.FilePath, out var letter) ? letter : "";
        }
        foreach (var g in _files.AllGroups())
        {
            var st = g.Directory.Length == 0 ? null : StatusFor(Path.Combine(g.Directory, "x"));
            // The repository's sign once: on the top-most group inside it.
            if (st is not null && g.Parent is { } parent && StatusFor(Path.Combine(parent.Directory, "x"))?.Root == st.Root)
            {
                g.IsRepository = false;
                g.RepositoryInfo = null;
                continue;
            }
            g.IsRepository = st is not null;
            g.RepositoryInfo = st is null ? null : Loc.T("Git.BadgeTooltip", st.Root, st.Branch, st.ChangeCount);
        }
        UpdateGitPanel();
        UpdateConflictBar();
    }
}
