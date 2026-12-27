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

    private async Task RefreshHeadDiffAsync(string root)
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

        // An editable working side stays attached to its live document. A staged comparison has two snapshots.
        var index = comparison is { Document: null, Right: { } rightRevision } ? await GitService.ShowAsync(root, rightRevision, comparison.Path) : null;
        if (!ReferenceEquals(view, _diffView) || version != _headRefreshVersion) return;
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

    private async Task ShowHistoryAsync(EditorDocument doc)
    {
        if (doc.FilePath is null) return;
        if (await RepositoryOfAsync(doc) is not { } root || doc.IsClosed) return;
        Activate(doc); // also from the menu of another file: the history is always of the file shown
        SetResultsVisible(true); // first: the first time it puts the search results there
        await LoadHistoryAsync(doc.FilePath, root, ask: true);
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
            LoadHistoryAsync(path, root, ask: false).Watch();
        }, DispatcherPriority.Background);
    }

    /// <summary>Fills the bottom panel; at once with an empty list, so that the last file's commits are not under this one.</summary>
    private async Task LoadHistoryAsync(string? path, string? root, bool ask)
    {
        int request = ++_historyRequest;
        _historyFile = path;
        if (path is null || root is null)
        {
            ResultsHost.Child = HistoryOf(null, "", path is null ? "" : Path.GetFileName(path), []);
            return;
        }
        string rel = GitService.RelativePath(root, path);
        ResultsHost.Child = HistoryOf(path, root, rel, null);
        var commits = await FileHistoryAsync(root, rel, ask);
        // Another file is shown by now, or the search results are.
        if (request == _historyRequest && ResultsHost.Child is HistoryPanel) ResultsHost.Child = HistoryOf(path, root, rel, commits);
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
        panel.CompareCommit += c => WithFile(doc => CompareCommitAsync(doc, root, c)).Watch();
        panel.CompareWithCurrent += c => WithFile(doc => CompareCommitWithCurrentAsync(doc, root, c)).Watch();
        panel.OpenRevision += c => ShowVersionAsync(root, c, path).Watch();
        panel.LogRequested += c => ShowLogAtAsync(root, name, c).Watch();
        return panel;
    }

    private async Task CompareCommitAsync(EditorDocument doc, string root, GitCommit commit)
    {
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
        string? root = Repositories.FindRoot(doc.FilePath);
        if (root is null || !Repositories.KnownAvailable(root)) return;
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

/// <summary>The history of the file shown, in the bottom panel: the table and the commands of the repository log.</summary>
public sealed class HistoryPanel : DockPanel
{
    private readonly ListBox _list = LogTable.TableList();
    private bool _commitDate;

    /// <param name="commits">Null while they are being read.</param>
    /// <param name="settings">The log's font size and choice of date; both are common to the log and the history.</param>
    /// <param name="svn">Revisions of svn: one date, and no number of changed lines.</param>
    internal HistoryPanel(string name, IReadOnlyList<GitCommit>? commits, AppSettings settings, FontFamily font, bool svn = false)
    {
        _commitDate = settings.GitLogCommitDate && !svn;
        double size = Math.Clamp(settings.GitLogFontSize, GitLogWindow.MinTextSize, GitLogWindow.MaxTextSize);
        var header = new DockPanel { Height = 26 }.Res(BackgroundProperty, "ChromeBrush");
        var close = new Button { Content = Glyph.Of("GlyphClose"), Padding = new Thickness(8, 0), Background = Brushes.Transparent };
        close.Click += (_, _) => CloseRequested?.Invoke();
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var menu = new ContextMenu();
        void Both(string key, Action action, bool enabled)
        {
            var b = new Button { Content = Loc.T(key), FontSize = 12, Padding = new Thickness(8, 1), Background = Brushes.Transparent, IsEnabled = enabled };
            b.Click += (_, _) => action();
            buttons.Children.Add(b);
            var item = new MenuItem { Header = Loc.T(key), IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        void OfCommit(string key, Action<GitCommit> action) =>
            Both(key, () => { if (_list.SelectedItem is GitCommit c) action(c); }, commits is { Count: > 0 });
        OfCommit("Git.LogShowChanges", c => CompareCommit?.Invoke(c));
        OfCommit("Git.LogOpenVersion", c => OpenRevision?.Invoke(c));
        OfCommit("Git.LogCompareWorking", c => CompareWithCurrent?.Invoke(c));
        Both("Git.FileRepoLog", () => LogRequested?.Invoke(_list.SelectedItem as GitCommit), commits is { Count: > 0 });
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        header.Children.Add(new TextBlock
        {
            Text = Loc.T("History.Title", name, commits?.Count.ToString() ?? "…"),
            FontWeight = FontWeight.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        DockPanel.SetDock(header, Dock.Top);
        Children.Add(header);

        if (commits is { Count: 0 })
        {
            Children.Add(new TextBlock { Text = Loc.T("History.Empty"), Margin = new Thickness(10) }.Res(TextBlock.ForegroundProperty, "DimTextBrush"));
            return;
        }
        string columns = LogTable.CommitColumns(font, size, withSize: !svn);
        var names = LogTable.Header(columns, LogTable.CommitHeaders(svn ? Loc.T("Git.LogDate") : LogTable.DateHeader(_commitDate), withSize: !svn));
        if (!svn)
        {
            var date = (TextBlock)names.Children[1];
            LogTable.MakeDateSwitch(date, () =>
            {
                settings.GitLogCommitDate = _commitDate = !_commitDate;
                SettingsStore.Save(settings);
                date.Text = LogTable.DateHeader(_commitDate);
                object? selected = _list.SelectedItem;
                _list.ItemsSource = commits?.ToList();
                _list.SelectedItem = selected;
            });
        }
        _list.Background = Brushes.Transparent;
        _list.ItemTemplate = new FuncDataTemplate<GitCommit?>((c, _) => c is null ? null // a container taken back while the list scrolls
            : LogTable.Row(columns, LogTable.CommitCells(c, _commitDate, size, withSize: !svn)));
        _list.ItemsSource = commits;
        _list.DoubleTapped += (_, _) => { if (_list.SelectedItem is GitCommit c) CompareCommit?.Invoke(c); };
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter && _list.SelectedItem is GitCommit c) { CompareCommit?.Invoke(c); e.Handled = true; } };
        var table = LogTable.Section(_list, LogTable.Status(), names);
        Avalonia.Controls.Documents.TextElement.SetFontFamily(table, font);
        Avalonia.Controls.Documents.TextElement.SetFontSize(table, size);
        // The menu is of the window's font, not the list's.
        menu[!TemplatedControl.FontFamilyProperty] = close[!TemplatedControl.FontFamilyProperty];
        menu.FontSize = 12;
        _list.ContextMenu = menu;
        Children.Add(table);
    }

    /// <summary>The commits listed (tests).</summary>
    internal ListBox List => _list;

    public event Action? CloseRequested;
    public event Action<GitCommit>? CompareCommit;
    public event Action<GitCommit>? CompareWithCurrent;
    public event Action<GitCommit>? OpenRevision;

    /// <summary>The file in the repository log, with the chosen commit (if any) selected: its message and other files.</summary>
    public event Action<GitCommit?>? LogRequested;
}
