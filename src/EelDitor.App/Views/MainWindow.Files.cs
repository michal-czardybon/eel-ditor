using EelDitor.App.Editor;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Files;
using EelDitor.Core.Git;
using EelDitor.Core.Svn;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

public partial class MainWindow
{
    /// <summary>For new documents and files without a single line end (Settings → Indentation and line endings).</summary>
    private EolKind NewLineEndings => _settings.NewLineEndings ?? EolConverter.PlatformDefault;

    internal void NewDocument()
    {
        var doc = new EditorDocument(new TextDocument(), null)
        {
            Eol = NewLineEndings,
            Encoding = TextEncoding.Utf8,
        };
        doc.PropertyChanged += OnDocumentPropertyChanged;
        WatchDirtyState(doc);
        _files.Add(doc);
        _backups?.Track(doc);
        Activate(doc);
    }

    private void OnDocumentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is EditorDocument doc && ReferenceEquals(doc, _secondaryDocument))
        {
            if (e.PropertyName is nameof(EditorDocument.Title)) UpdateSecondaryTitle();
            if (e.PropertyName is nameof(EditorDocument.FilePath)) RefreshSecondarySyntax();
        }
        if (e.PropertyName is nameof(EditorDocument.IsDirty) or nameof(EditorDocument.DiskState)) RefreshToolbarStates();
        // A document opened for a look and then edited is the user's: it is listed (and backed up, saved in the session).
        if (e.PropertyName is nameof(EditorDocument.IsDirty) && sender is EditorDocument { Temporary: true, IsDirty: true } edited)
            KeepDocument(edited);
        if (!ReferenceEquals(sender, _active)) return;
        if (e.PropertyName is nameof(EditorDocument.IsDirty) or nameof(EditorDocument.Title)) UpdateTitle();
        if (e.PropertyName is nameof(EditorDocument.DiskState) or nameof(EditorDocument.EolMixed)) UpdateInfoBar();
    }

    private async Task OpenFilesDialogAsync()
    {
        var start = _active?.DirectoryPath is { Length: > 0 } dir
            ? await StorageProvider.TryGetFolderFromPathAsync(dir) : null;
        var result = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Menu.File.Open"),
            AllowMultiple = true,
            SuggestedStartLocation = start,
        });
        foreach (var f in result)
            if (f.TryGetLocalPath() is { } path) await OpenFileByUserAsync(path);
    }

    /// <summary>
    /// A file the user asked for (Explorer's "Open with", File → Open, Recent, a drop, a link): it is shown to be edited.
    /// A comparison shown over it ends (a later file was already shown without one, see <see cref="Activate"/>), a
    /// comparison the Git tab is still reading gives way, and a file opened only to be compared becomes the user's own.
    /// </summary>
    internal async Task<EditorDocument?> OpenFileByUserAsync(string path)
    {
        ++_gitShowRequest;
        string? full = null;
        try { full = Path.GetFullPath(path); }
        catch (Exception) { }
        if (_diffView is not null && full is not null && _files.FindByPath(full) is { } existing && ReferenceEquals(existing, _active))
            CloseDiff();
        var doc = await OpenFileAsync(path);
        if (doc is not null) KeepDocument(doc);
        return doc;
    }

    /// <summary>A document opened for a look (<see cref="EditorDocument.Temporary"/>) becomes one of the open files.</summary>
    internal void KeepDocument(EditorDocument doc)
    {
        if (!doc.Temporary || doc.IsClosed) return;
        doc.Temporary = false;
        if (doc.FilePath is { } path) AddRecent(path);
        _files.Rebuild();
        SyncTreeSelection();
        ScheduleSessionSave();
    }

    private bool _temporaryReleasePosted;

    /// <summary>
    /// Closes the documents opened for a look that are no longer shown (another document is): unchanged, so nothing
    /// is asked. Posted, so that what is being shown (a comparison being opened) is in place first.
    /// </summary>
    private void ReleaseTemporaryDocuments()
    {
        if (_temporaryReleasePosted || !_files.Documents.Any(d => d.Temporary)) return;
        _temporaryReleasePosted = true;
        Dispatcher.UIThread.Post(() =>
        {
            _temporaryReleasePosted = false;
            foreach (var doc in _files.Documents.Where(d => d.Temporary).ToList())
            {
                if (doc.IsDirty || doc.IsClosed || ReferenceEquals(doc, _active) || ReferenceEquals(doc, _documentBeforeDiff)
                    || ReferenceEquals(doc, _secondaryDocument)
                    || _diffView is { } diff && (diff.LeftEditor.Document == doc.Document || diff.RightEditor.Document == doc.Document))
                    continue;
                CloseDocumentAsync(doc, force: true).Watch();
            }
        }, DispatcherPriority.Background);
    }

    /// <summary>Files being read, so a file asked for again meanwhile (by the user, by the session) is read once.</summary>
    private readonly Dictionary<string, Task<EditorDocument?>> _reading = new(FolderFiles.PathComparer);

    /// <param name="temporary">Opened for a look from the Git tab (<see cref="EditorDocument.Temporary"/>) when it is not open yet.</param>
    public async Task<EditorDocument?> OpenFileAsync(string path, TextEncoding? encoding = null, bool activate = true, bool temporary = false)
    {
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception) { return null; }

        var doc = _files.FindByPath(full);
        if (doc is null)
        {
            var reading = _reading.GetValueOrDefault(full) ?? (_reading[full] = ReadFileAsync(full, encoding, temporary));
            try { doc = await reading; }
            finally { if (_reading.GetValueOrDefault(full) == reading) _reading.Remove(full); }
        }
        if (doc is not null && activate) Activate(doc);
        return doc;
    }

    /// <summary>The document to show for <paramref name="doc"/>: itself while it is open, else its file opened again (none for an untitled one).</summary>
    private async Task<EditorDocument?> StillOpenAsync(EditorDocument doc) =>
        !doc.IsClosed ? doc : doc.FilePath is { } path ? await OpenFileAsync(path, activate: false) : null;

    /// <summary>Reads a file into a new document of the open files.</summary>
    private async Task<EditorDocument?> ReadFileAsync(string full, TextEncoding? encoding, bool temporary = false)
    {
        if (!File.Exists(full))
        {
            await Dialogs.Info(this, AppInfo.Name, Loc.T("Error.FileNotFound", full));
            return null;
        }

        long size = new FileInfo(full).Length;
        bool large = size > (long)_settings.LargeFileThresholdMb * 1024 * 1024;
        if (large)
        {
            _largeReads++;
            LoadingText.Text = Loc.T("Status.Loading", Path.GetFileName(full), (size / (1024.0 * 1024)).ToString("N1"));
            LoadingText.IsVisible = true;
        }

        LoadedText loaded;
        string hash;
        byte[]? binary;
        using var busy = Busy();
        try
        {
            // Read and decode off the UI thread so large files never freeze the window.
            (loaded, hash, binary) = await Task.Run(async () =>
            {
                var bytes = await File.ReadAllBytesAsync(full);
                // A binary file is shown as its bytes: there is no text to decode.
                bool asBytes = encoding is null && bytes.LongLength <= HexSizeLimit && TextFile.LooksBinary(bytes);
                var decoded = asBytes
                    ? new LoadedText { Text = "", Encoding = TextEncoding.Utf8, Eol = EolStats.Analyze(""), LooksBinary = true, FileSize = bytes.LongLength }
                    : TextFile.Decode(bytes, encoding);
                return (decoded, Convert.ToHexString(SHA1.HashData(bytes)), asBytes ? bytes : null);
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            busy.Dispose();
            EndLargeRead(large);
            await Dialogs.Info(this, AppInfo.Name, Loc.T("Error.Open", full, ex.Message));
            return null;
        }

        // Building the rope also happens off-thread; the document is handed to the UI thread afterwards.
        var textDocument = await Task.Run(() =>
        {
            var d = new TextDocument(loaded.Text);
            d.SetOwnerThread(null);
            return d;
        });
        textDocument.SetOwnerThread(Thread.CurrentThread);
        textDocument.UndoStack.ClearAll();
        textDocument.FileName = full;
        EndLargeRead(large);

        var info = new FileInfo(full);
        var doc = new EditorDocument(textDocument, full)
        {
            Encoding = loaded.Encoding,
            Eol = loaded.Eol.Dominant(NewLineEndings),
            EolMixed = loaded.Eol.IsMixed,
            IsLossyDecode = loaded.IsLossy,
            LooksBinary = loaded.LooksBinary,
            IsLarge = large,
            FileSize = loaded.FileSize,
            LastWriteTimeUtc = info.LastWriteTimeUtc,
            LastKnownHash = hash,
            Temporary = temporary,
        };
        if (binary is not null) doc.SetBytes(new Core.Files.ByteBuffer(binary));
        else doc.BaseText = textDocument.CreateSnapshot();
        if (binary is null && !doc.IsMarkdown && !doc.IsCsv && GrammarScope(doc) is { } scope)
            await Syntax.Grammars.Prepare(scope, loaded.Text); // so that the file is shown with its colours
        else if (binary is null && doc.IsMarkdown && !large)
            Syntax.Grammars.PrepareLaterAsync(MarkdownScope, loaded.Text).Watch();
        doc.PropertyChanged += OnDocumentPropertyChanged;
        WatchDirtyState(doc);
        _files.Add(doc);
        _results?.NoteOpened(full, textDocument);
        _backups?.Track(doc);
        _monitor.Watch(full);
        if (!temporary) AddRecent(full);
        RequestGitRefresh(doc);
        return doc;
    }

    /// <summary>The grammar of a comparison of Markdown files.</summary>
    private const string MarkdownScope = "text.html.markdown";

    /// <summary>Large files being read: "Loading…" stays while any of them is.</summary>
    private int _largeReads;

    private void EndLargeRead(bool large)
    {
        if (large && --_largeReads == 0) LoadingText.IsVisible = false;
    }

    private void AddRecent(string path)
    {
        if (_waitMode) return; // COMMIT_EDITMSG and the like are not files the user opened
        _settings.RecentFiles.RemoveAll(p => FolderFiles.PathComparer.Equals(p, path));
        _settings.RecentFiles.Insert(0, path);
        if (_settings.RecentFiles.Count > AppSettings.MaxRecentFiles) _settings.RecentFiles.RemoveRange(AppSettings.MaxRecentFiles, _settings.RecentFiles.Count - AppSettings.MaxRecentFiles);
        RebuildRecentMenu();
    }

    /// <summary>Reloads from disk, optionally reinterpreting the bytes with another encoding.</summary>
    private async Task ReloadAsync(EditorDocument doc, TextEncoding? encoding)
    {
        if (doc.FilePath is null) return;
        if (!File.Exists(doc.FilePath)) { doc.DiskState = DiskState.Deleted; return; }
        // Edited while the file was being read: the edits stay, and the bar offers to reload or compare.
        var before = doc.State;
        bool EditedMeanwhile(string hash)
        {
            if (doc.State == before) return false;
            doc.LastKnownHash = hash;
            doc.DiskState = DiskState.ChangedOnDisk;
            if (ReferenceEquals(doc, _active)) UpdateInfoBar();
            return true;
        }
        if (doc.Bytes is { } buffer)
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(doc.FilePath);
                string bytesHash = Convert.ToHexString(SHA1.HashData(bytes));
                if (EditedMeanwhile(bytesHash)) return;
                buffer.Reload(bytes);
                doc.LastKnownHash = bytesHash;
                doc.FileSize = bytes.LongLength;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SetStatusMessage(Loc.T("Error.Open", doc.FilePath, ex.Message));
                return;
            }
            doc.LastWriteTimeUtc = File.GetLastWriteTimeUtc(doc.FilePath);
            ResortByDate();
            doc.DiskState = DiskState.Normal;
            doc.MarkSaved();
            doc.RaiseDirtyChanged();
            if (ReferenceEquals(doc, _active)) { UpdateStatus(); UpdateInfoBar(); UpdateTitle(); }
            RequestGitRefresh(doc);
            return;
        }
        LoadedText loaded;
        string hash;
        try
        {
            (loaded, hash) = await Task.Run(async () =>
            {
                var bytes = await File.ReadAllBytesAsync(doc.FilePath);
                return (TextFile.Decode(bytes, encoding), Convert.ToHexString(SHA1.HashData(bytes)));
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SetStatusMessage(Loc.T("Error.Open", doc.FilePath, ex.Message));
            return;
        }
        // A cell being edited is part of the text: it goes into its row before the reload is decided (the edit wrote
        // into the row at its line number, whatever line that was after the reload).
        if (ReferenceEquals(doc, _active)) CloseCellEditor();
        if (EditedMeanwhile(hash)) return;

        int caret = ReferenceEquals(doc, _active) ? Editor.CaretOffset : doc.CaretOffset;
        double scroll = ReferenceEquals(doc, _active) ? Editor.VerticalOffset : doc.VerticalOffset;
        // Replace the text as one undoable edit, so a reload can be undone.
        doc.Document.Replace(0, doc.Document.TextLength, loaded.Text);
        doc.Encoding = loaded.Encoding;
        doc.Eol = loaded.Eol.Dominant(NewLineEndings);
        doc.EolMixed = loaded.Eol.IsMixed;
        doc.IsLossyDecode = loaded.IsLossy;
        doc.LastKnownHash = hash;
        doc.LastWriteTimeUtc = File.GetLastWriteTimeUtc(doc.FilePath);
        ResortByDate();
        doc.FileSize = loaded.FileSize;
        doc.DiskState = DiskState.Normal;
        doc.BaseText = doc.Document.CreateSnapshot();
        doc.MergeUndo = null;
        doc.MergeConflicts = false;
        doc.MarkSaved();
        if (ReferenceEquals(doc, _active))
        {
            Editor.CaretOffset = Math.Min(caret, doc.Document.TextLength);
            Dispatcher.UIThread.Post(() => Editor.SetVerticalOffset(scroll), DispatcherPriority.Background);
            UpdateStatus();
            UpdateInfoBar();
        }
        RequestGitRefresh(doc);
    }

    /// <summary>Why a file could not be written, in the user's language where the program knows the reason.</summary>
    private static string SaveErrorText(Exception ex) => ex is ReadOnlyFileException ? Loc.T("Error.ReadOnly") : ex.Message;

    internal async Task<bool> SaveAsync(EditorDocument doc, bool saveAs = false)
    {
        string? path = doc.FilePath;
        if (path is null || saveAs)
        {
            string? folder = doc.Version is { } old ? Path.GetDirectoryName(old.FullPath) : doc.DirectoryPath;
            var start = folder is { Length: > 0 } dir ? await StorageProvider.TryGetFolderFromPathAsync(dir) : null;
            bool newMarkdown = doc.IsUntitled && doc.RevisionPath is null && doc.IsMarkdown;
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = Loc.T("Menu.File.SaveAs"),
                SuggestedFileName = newMarkdown ? doc.FileName + ".md"
                    : doc.Version is { } v ? $"{Path.GetFileNameWithoutExtension(v.FullPath)} ({v.Commit.ShortHash}){Path.GetExtension(v.FullPath)}"
                    : doc.FileName,
                FileTypeChoices = newMarkdown
                    ? [new FilePickerFileType("Markdown") { Patterns = ["*.md", "*.markdown"] },
                        new FilePickerFileType(Loc.T("Syntax.PlainText")) { Patterns = ["*.txt"] }, FilePickerFileTypes.All]
                    : null,
                SuggestedStartLocation = start,
                ShowOverwritePrompt = true,
            });
            path = file?.TryGetLocalPath();
            if (path is null) return false;
        }
        return doc.Version is null ? await SaveToAsync(doc, path) : await SaveVersionAsAsync(doc, path);
    }

    /// <summary>
    /// Saving a document into its own file after another program changed the file, before the editor noticed (no
    /// "changed on disk" bar yet): the change would be lost without a word, so it is asked about first. Cancel brings
    /// up the bar (reload, compare, merge). A change the bar already announced was seen: saving then is the user's choice.
    /// </summary>
    private async Task<bool> ConfirmWritingOverOutsideChangeAsync(EditorDocument doc, string path)
    {
        if (doc.FilePath is not { } own || doc.LastKnownHash is null || !FolderFiles.PathComparer.Equals(own, Path.GetFullPath(path))) return true;
        var stamp = FileMonitor.GetStamp(own);
        if (!stamp.Exists || stamp.LastWriteUtc == doc.LastWriteTimeUtc && stamp.Length == doc.FileSize) return true;
        string? hash = await Task.Run(() =>
        {
            try { return Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(own))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        });
        if (hash is null || hash == doc.LastKnownHash) return true;
        if (await Dialogs.Ask(this, AppInfo.Name, Loc.T("Save.ChangedElsewhere", doc.FileName), Loc.T("Save.Mine"), Loc.T("Button.Cancel")) == 0)
            return true;
        await CheckDiskStateAsync(doc);
        return false;
    }

    /// <summary>
    /// Writes the document to <paramref name="path"/> (its own file, or another for "Save as"), after the document's
    /// saves already under way. Two at once (Ctrl+S pressed again while a large file was written) replaced the file at
    /// the same moment: the second took the first one's write for another program's change and asked about it, or
    /// failed to save under load.
    /// </summary>
    internal async Task<bool> SaveToAsync(EditorDocument doc, string path)
    {
        await doc.SaveGate.WaitAsync();
        try { return await WriteToAsync(doc, path); }
        finally { doc.SaveGate.Release(); }
    }

    private async Task<bool> WriteToAsync(EditorDocument doc, string path)
    {
        // A file open in another document: writing over it would leave two documents of one file, as renaming would.
        if (_files.FindByPath(path) is { } open && !ReferenceEquals(open, doc))
        {
            await Dialogs.Info(this, Loc.T("Menu.File.SaveAs"), Loc.T("Panel.FileAlreadyOpen"));
            return false;
        }
        if (!await ConfirmWritingOverOutsideChangeAsync(doc, path)) return false;
        if (doc.IsHex) return await SaveBytesAsync(doc, path);

        if (!await ConfirmSavingConflictsAsync(doc)) return false;
        var encoding = doc.Encoding;
        string text = doc.Document.Text;
        var saved = doc.Document.CreateSnapshot();
        var state = doc.State;
        try
        {
            TextFile.Encode(text, encoding);
        }
        catch (UnencodableCharactersException ex)
        {
            int choice = await Dialogs.Ask(this, AppInfo.Name,
                Loc.T("Save.Unencodable", encoding.DisplayName, string.Join(", ", ex.Lines)),
                Loc.T("Save.UseUtf8"), Loc.T("Button.Cancel"));
            if (choice != 0) return false;
            encoding = TextEncoding.Utf8;
        }

        string? knownHash = doc.LastKnownHash;
        try
        {
            if (doc.FilePath is not null && FolderFiles.PathComparer.Equals(doc.FilePath, Path.GetFullPath(path))) _monitor.Unwatch(doc.FilePath); // its own write
            var bytes = TextFile.Encode(text, encoding);
            // Known before the write ends, so that a check of the disk meanwhile takes the write for our own.
            doc.LastKnownHash = Convert.ToHexString(SHA1.HashData(bytes));
            doc.LastWriteTimeUtc = await TextFile.SaveAsync(path, text, encoding);
            ResortByDate();
            doc.FileSize = bytes.LongLength;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            doc.LastKnownHash = knownHash; // the disk still holds what it held
            await Dialogs.Info(this, AppInfo.Name, Loc.T("Error.Save", path, SaveErrorText(ex)));
            if (doc.FilePath is not null) _monitor.Watch(doc.FilePath);
            return false;
        }

        bool renamed = !FolderFiles.PathComparer.Equals(doc.FilePath, Path.GetFullPath(path)); // case counts where the file system tells it
        if (renamed && doc.FilePath is not null) _monitor.Unwatch(doc.FilePath);
        doc.FilePath = Path.GetFullPath(path);
        doc.Document.FileName = doc.FilePath;
        _monitor.Watch(doc.FilePath);
        doc.Encoding = encoding;
        doc.DiskState = DiskState.Normal;
        doc.BaseText = saved;
        doc.MergeUndo = null;
        doc.MarkSaved(state);
        if (renamed)
        {
            AddRecent(doc.FilePath);
            if (ReferenceEquals(doc, _active))
            {
                _markdown?.Dispose();
                _markdown = null;
                ApplySyntax(doc);
                SchedulePreview();
            }
        }
        if (ReferenceEquals(doc, _active)) { UpdateStatus(); UpdateInfoBar(); UpdateTitle(); RefreshCommandStates(); }
        SetStatusMessage(Loc.T("Status.Saved", doc.FileName));
        RequestGitRefresh(doc);
        return true;
    }

    private async Task RenameFileFromPanelAsync(EditorDocument doc)
    {
        var name = await Dialogs.Input(this, Loc.T("Panel.RenameFile"), Loc.T("Panel.NewFileName"), doc.FileName);
        if (name is not null) await RenameOpenFileAsync(doc, name);
    }

    /// <summary>
    /// Deletes files from disk after a question (into the Recycle Bin or the Trash where there is one): the open files' and the Git
    /// tab's menu. An open one is closed first, its unsaved changes with it (the question says so).
    /// </summary>
    internal async Task<bool> DeleteFilesAsync(IReadOnlyList<string> paths)
    {
        paths = paths.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count == 0) return false;
        string names = string.Join(Environment.NewLine, paths.Take(10).Select(Path.GetFileName)) + (paths.Count > 10 ? Environment.NewLine + "…" : "");
        bool unsaved = paths.Any(p => _files.FindByPath(p) is { IsDirty: true });
        string question = Loc.T(!RecycleBin.Available ? "Panel.DeleteForGoodAsk" : OperatingSystem.IsWindows() ? "Panel.DeleteAsk" : "Panel.DeleteAskTrash", names)
            + (unsaved ? Environment.NewLine + Environment.NewLine + Loc.T("Panel.DeleteUnsaved") : "");
        if (await Dialogs.Ask(this, Loc.T("Panel.DeleteFile"), question, Loc.T("Panel.Delete"), Loc.T("Button.Cancel")) != 0) return false;
        bool any = false;
        foreach (string path in paths)
            if (_files.FindByPath(path) is { } doc)
            {
                if (_diffView is not null && ReferenceEquals(doc, _active)) CloseDiff();
                await CloseDocumentAsync(doc, force: true);
            }
        ShowDeletedInGit(paths);
        using var busy = Busy();
        foreach (string path in paths)
        {
            try
            {
                await RecycleBin.DeleteAsync(path);
                any = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                await Dialogs.Info(this, Loc.T("Panel.DeleteFile"), ex.Message);
            }
        }
        if (any) SetStatusMessage(Loc.T("Panel.Deleted", paths.Count == 1 ? Path.GetFileName(paths[0]) : paths.Count.ToString()));
        // Also when it failed: the file is listed again.
        foreach (string root in paths.Select(Repositories.FindRoot).OfType<string>().Distinct(RepositoryComparer)) await RefreshGitAsync(root);
        return any;
    }

    /// <summary>
    /// The Git tab lists the files as deleted at once (a new one goes from the list); the Recycle Bin and then git took so long that
    /// the command seemed not to work (user's report). What git says comes after.
    /// </summary>
    private void ShowDeletedInGit(IReadOnlyList<string> paths)
    {
        var gone = paths.ToHashSet(RepositoryComparer);
        bool changed = false;
        foreach (var (root, status) in _gitStatus.ToList())
        {
            if (!status.Entries.Any(e => gone.Contains(e.FullPath))) continue;
            var files = new Dictionary<string, string>(status.Files, RepositoryComparer);
            var entries = new List<GitEntry>();
            foreach (var e in status.Entries.Where(e => e.IsUntracked && gone.Contains(e.FullPath))) files.Remove(e.FullPath);
            foreach (var e in status.Entries)
            {
                if (!gone.Contains(e.FullPath) || e.IsConflict) entries.Add(e);
                else if (e.IsUntracked) continue;
                else if (e.Index == 'D' && !status.IsSvn) // taken out of git before, the file kept: a deletion of it is staged already
                {
                    entries.Add(e);
                    files[e.FullPath] = "D";
                }
                else
                {
                    entries.Add(e with { WorkTree = 'D', IsMissing = status.IsSvn });
                    files[e.FullPath] = "D";
                }
            }
            _gitStatus[root] = status with { Files = files, Entries = entries };
            _gitScans[root] = ++_gitScanVersion; // a scan from before the deletion would bring them back
            changed = true;
        }
        if (changed) ApplyGitStatus();
    }

    private async Task NewFileInFolderAsync(string directory)
    {
        const string title = "Panel.NewFile";
        string? name = await Dialogs.Input(this, Loc.T(title), Loc.T("Panel.NewFileName"));
        if (name is null) return;
        if (!IsValidFileName(name))
        {
            await Dialogs.Info(this, Loc.T(title), Loc.T("Panel.InvalidFileName"));
            return;
        }

        string path = Path.Combine(directory, name);
        try
        {
            using var file = File.Open(path, FileMode.CreateNew, FileAccess.Write);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await Dialogs.Info(this, Loc.T(title), Loc.T("Error.Save", path, SaveErrorText(ex)));
            return;
        }
        if (await OpenFileAsync(path) is not null) Editor.TextArea.Focus();
    }

    private static bool IsValidFileName(string name) =>
        !string.IsNullOrWhiteSpace(name) && name is not ("." or "..")
        && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !name.Contains('/') && !name.Contains('\\')
        && !(OperatingSystem.IsWindows() && (name.EndsWith('.') || name.EndsWith(' ')));

    internal async Task<bool> RenameOpenFileAsync(EditorDocument doc, string name)
    {
        if (doc.FilePath is not { } oldPath || !_files.Documents.Contains(doc)) return false;
        if (!IsValidFileName(name))
        {
            await Dialogs.Info(this, Loc.T("Panel.RenameFile"), Loc.T("Panel.InvalidFileName"));
            return false;
        }
        string newPath = Path.Combine(doc.DirectoryPath, name);
        if (string.Equals(oldPath, newPath, StringComparison.Ordinal)) return true;

        try
        {
            if (_files.FindByPath(newPath) is { } open && !ReferenceEquals(open, doc))
                throw new IOException(Loc.T("Panel.FileAlreadyOpen"));
            File.Move(oldPath, newPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            await Dialogs.Info(this, Loc.T("Panel.RenameFile"), ex.Message);
            return false;
        }

        _monitor.Unwatch(oldPath);
        doc.FilePath = newPath;
        doc.Document.FileName = newPath;
        _monitor.Watch(newPath);
        _settings.RecentFiles.RemoveAll(p => FolderFiles.PathComparer.Equals(p, oldPath));
        AddRecent(newPath);
        if (ReferenceEquals(doc, _active))
        {
            _markdown?.Dispose();
            _markdown = null;
            ApplySyntax(doc);
            UpdateStatus();
            UpdateInfoBar();
            UpdateTitle();
            RefreshCommandStates();
            SchedulePreview();
        }
        ScheduleSessionSave();
        RequestGitRefresh(doc);
        return true;
    }

    private async Task SaveAllAsync()
    {
        foreach (var d in _files.Documents.Where(d => d.IsDirty).ToList())
            if (!await SaveAsync(d)) return;
    }

    /// <summary>Asks to save a modified document. Returns false if the user cancelled.</summary>
    private async Task<bool> ConfirmCloseAsync(EditorDocument doc)
    {
        if (!doc.IsDirty) return true;
        int choice = await Dialogs.Ask(this, AppInfo.Name, Loc.T("Close.SaveChanges", doc.FileName),
            Loc.T("Button.Save"), Loc.T("Button.DontSave"), Loc.T("Button.Cancel"));
        return choice switch
        {
            0 => await SaveAsync(doc),
            1 => true,
            _ => false,
        };
    }

    /// <summary>
    /// Closing a file by hand (Ctrl+W, ✕, the file's menu, a middle click): when the file is being compared, the first
    /// close ends the comparison and only the next one closes the file, so closing the diff never closes the file.
    /// </summary>
    internal void CloseByUser(EditorDocument doc)
    {
        if (_diffView is not null && ReferenceEquals(doc, _active))
        {
            CloseDiff();
            return;
        }
        CloseDocumentAsync(doc).Watch();
    }

    private async Task CloseDocumentAsync(EditorDocument doc, bool force = false)
    {
        if (!force && !await ConfirmCloseAsync(doc)) return;
        // The next document is the tab to the left, or to the right of the first one.
        UpdateTabRow();
        var next = NeighbourTab(doc)
            ?? _files.MostRecentlyUsed().FirstOrDefault(d => !ReferenceEquals(d, doc));
        if (doc.FilePath is not null) _monitor.Unwatch(doc.FilePath);
        // Saved or discarded by the user: its backup goes.
        _backups?.Forget(doc);
        doc.PropertyChanged -= OnDocumentPropertyChanged;
        doc.MarkClosed();
        // A comparison showing it (the other side of "Compare with an open file") ends with it.
        if (_diffView is { } diff && (diff.LeftEditor.Document == doc.Document || diff.RightEditor.Document == doc.Document)) CloseDiff();
        if (ReferenceEquals(doc, _secondaryDocument))
        {
            CloseSecondaryPane();
            _secondaryDocument = null;
        }
        if (ReferenceEquals(doc, _active))
        {
            Activate(next);
        }
        _files.Remove(doc);
        _history.Remove(doc);
        UpdateNavigationButtons();
        if (WaitIsOver)
        {
            Close(); // the waiting program goes on (other unsaved documents are asked about)
            return;
        }
        if (_files.Documents.Count == 0) NewDocument();
        if (doc.Document.TextLength > LargeDocumentChars) Dispatcher.UIThread.Post(GiveMemoryBack, DispatcherPriority.Background);
    }

    /// <summary>A document this long holds a few hundred megabytes (text, lines, display), worth giving back on close.</summary>
    private const int LargeDocumentChars = 4_000_000;

    /// <summary>
    /// After a large document is closed: one full, compacting collection, so the memory goes back to the system at once
    /// (otherwise the process kept its peak, e.g. 700 MB after closing a 30 MB file, until the runtime decided to collect).
    /// </summary>
    private static void GiveMemoryBack()
    {
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private async Task CloseManyAsync(IEnumerable<EditorDocument> docs)
    {
        foreach (var d in docs.ToList())
        {
            if (d.IsDirty) Activate(d);
            if (!await ConfirmCloseAsync(d)) return;
            await CloseDocumentAsync(d, force: true);
        }
    }

    // ---------------------------------------------------------------- external changes

    private void OnFileChangedOnDisk(string path)
    {
        var doc = _files.FindByPath(path);
        if (doc is null) return;
        CheckDiskStateAsync(doc).Watch();
        RequestGitRefresh(doc); // also when it is not reloaded: deleted, or edited here too
    }

    private void PollFilesOnDisk()
    {
        _monitor.WatchFoldersBack(); // a folder that was missing when a file was opened may be back
        foreach (var d in _files.Documents.Where(d => d.FilePath is not null).ToList())
            CheckDiskStateAsync(d).Watch();
        RequestGitRefreshAll();
    }

    private readonly HashSet<EditorDocument> _checking = [];

    /// <summary>
    /// Documents asked to be checked while a check of theirs was running: checked once more when it ends. Dropped,
    /// a change written while the file was being read (a log written twice in a row) waited for the next activation.
    /// </summary>
    private readonly HashSet<EditorDocument> _checkAgain = [];

    /// <summary>Reads a file for the content check (tests hold it to change the file while it runs).</summary>
    internal Func<string, byte[]> ReadForDiskCheck { get; set; } = File.ReadAllBytes;

    internal async Task CheckDiskStateAsync(EditorDocument doc)
    {
        if (doc.FilePath is null) return;
        if (!_checking.Add(doc)) { _checkAgain.Add(doc); return; }
        try
        {
            var stamp = FileMonitor.GetStamp(doc.FilePath);
            if (!stamp.Exists)
            {
                if (doc.DiskState != DiskState.Deleted)
                {
                    doc.StateBeforeDeletion = doc.DiskState;
                    doc.DiskState = DiskState.Deleted;
                }
                return;
            }
            // Back again: as before the deletion if the content is the same, else changed.
            bool cameBack = doc.DiskState == DiskState.Deleted;
            if (cameBack) doc.DiskState = DiskState.ChangedOnDisk;
            if (stamp.LastWriteUtc == doc.LastWriteTimeUtc && stamp.Length == doc.FileSize)
            {
                if (cameBack) doc.DiskState = doc.StateBeforeDeletion;
                return;
            }

            // Ignore our own writes and touch-only changes: compare content hashes.
            string? hash = await Task.Run(() =>
            {
                try { return Convert.ToHexString(SHA1.HashData(ReadForDiskCheck(doc.FilePath))); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
            });
            if (hash is null) return;
            doc.LastWriteTimeUtc = stamp.LastWriteUtc;
            ResortByDate();
            doc.FileSize = stamp.Length;
            if (hash == doc.LastKnownHash)
            {
                if (cameBack) doc.DiskState = doc.StateBeforeDeletion;
                return;
            }

            if (!doc.IsDirty && _settings.AutoReloadUnmodified)
            {
                await ReloadAsync(doc, doc.Encoding.IsUnicode ? null : doc.Encoding);
                if (ReferenceEquals(doc, _active)) SetStatusMessage(Loc.T("Status.Reloaded", doc.FileName));
            }
            else
            {
                doc.LastKnownHash = hash;
                doc.DiskState = DiskState.ChangedOnDisk;
            }
        }
        finally
        {
            _checking.Remove(doc);
            if (ReferenceEquals(doc, _active)) UpdateInfoBar();
            if (_checkAgain.Remove(doc) && _files.Documents.Contains(doc)) await CheckDiskStateAsync(doc);
        }
    }

    // ---------------------------------------------------------------- session

    /// <summary>Re-checks "changed?" against the file a moment after the last edit (see <see cref="EditorDocument.ClearDirtyIfSameAsDisk"/>).</summary>
    private static void WatchDirtyState(EditorDocument doc)
    {
        CancellationTokenSource? pending = null;
        doc.Document.Changed += (_, _) =>
        {
            pending?.Cancel();
            var cts = pending = new CancellationTokenSource();
            _ = Task.Delay(400, cts.Token).ContinueWith(t =>
            {
                if (!t.IsCanceled) Dispatcher.UIThread.Post(() => { if (!cts.IsCancellationRequested) doc.ClearDirtyIfSameAsDisk(); });
            }, TaskScheduler.Default);
        };
    }

    private CancellationTokenSource? _sessionSaveDelay;

    /// <summary>The settings folder when the window was created: its session is read from and written to it only.</summary>
    /// <summary>Where the session is kept: a solution window keeps its own (see <see cref="SetupSolutionMode"/>).</summary>
    private string _sessionDirectory = SettingsStore.Directory;
    private bool _sessionRestored;

    /// <summary>Started with <c>--new-window</c>: an extra window beside the main one.</summary>
    private readonly bool _newWindow;

    /// <summary>
    /// Whether this window reads and writes the session: a <c>--new-window</c> window only while no main window runs
    /// (it is then the only one). Each window wrote its own list of files into the same session.json, and the last
    /// to write decided which files came back at the next start (user's decision; a solution window has its own).
    /// </summary>
    private bool OwnsSession => !_waitMode && !_remembersNothing && (!_newWindow || _solutionPath is not null || !SingleInstance.AnotherMainWindowRuns());

    /// <summary>
    /// Started with <c>--wait</c> by a program that waits for the editor to end (git's <c>core.editor</c>): a window of
    /// its own, without the session and without backups, that closes (ending the process) when its files are closed.
    /// </summary>
    private readonly bool _waitMode;

    /// <summary>The files a <c>--wait</c> start was given: when all of them are closed, the window closes.</summary>
    private List<EditorDocument> _waitedDocuments = [];

    private bool WaitIsOver => _waitMode && _waitedDocuments.Count > 0 && _waitedDocuments.All(d => d.IsClosed);

    private void StartWaiting(IReadOnlyList<string> args)
    {
        _waitedDocuments = LaunchFiles(args).Select(_files.FindByPath).OfType<EditorDocument>().ToList();
        if (_waitedDocuments.Count == 0) return; // nothing to wait for: the process ends with the window
        Activate(_waitedDocuments[0]);
        SetStatusMessage(Loc.T("Status.WaitMode"));
    }

    /// <summary>True once the previous session and the command-line files have been opened.</summary>
    internal bool StartupCompleted => _sessionRestored;

    /// <summary>
    /// Saves the open files shortly after they change, not only on exit, so the list survives a crash or a killed process.
    /// Nothing is written before the previous session has been restored (it would overwrite it).
    /// </summary>
    private void ScheduleSessionSave()
    {
        if (!_sessionRestored || _closingConfirmed) return;
        _sessionSaveDelay?.Cancel();
        var cts = _sessionSaveDelay = new CancellationTokenSource();
        _ = Task.Delay(TimeSpan.FromSeconds(1), cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested || _closingConfirmed) return;
                SaveSession();
                SettingsStore.Save(_settings); // recent files
            }, DispatcherPriority.Background);
        }, TaskScheduler.Default);
    }

    private void SaveSession()
    {
        // Closed while the session was still being read: the files not read yet must not drop out of it.
        if (!_sessionRestored) return;
        if (!OwnsSession) return;
        if (_active is not null)
        {
            _active.CaretOffset = Editor.CaretOffset;
            _active.VerticalOffset = Editor.VerticalOffset;
            RememberHexPosition(_active);
        }
        SettingsStore.SaveSession(CurrentSession(), _sessionDirectory);
    }

    /// <summary>The paths of the files the session would keep now (tests).</summary>
    internal IReadOnlyList<string> SessionFilesForTests() => CurrentSession().Files.Select(f => f.Path).ToList();

    private Session CurrentSession()
    {
        // A document opened for a look is not in the session: the last of the open files shown is the active one.
        var shown = _active ?? _documentBeforeDiff;
        if (shown is { Temporary: true }) shown = _files.MostRecentlyUsed().FirstOrDefault();
        UpdateTabRow();
        var places = _tabs.Select((d, i) => (d, i)).ToDictionary(x => x.d, x => x.i);
        var viewed = _history.Items.Select((d, i) => (d, i)).ToDictionary(x => x.d, x => x.i);
        var session = new Session
        {
            ActivePath = shown?.FilePath,
            ActiveBackup = shown is { IsUntitled: true } ? shown.BackupId : null,
            // Untitled documents are listed while they have a backup (they come back from it).
            Files = _files.Documents.Where(d => !d.Temporary && (d.FilePath is not null || d.BackupId is not null)).Select(d => new SessionFile
            {
                Path = d.FilePath ?? "",
                Backup = d.BackupId,
                CaretOffset = d.CaretOffset,
                VerticalOffset = d.VerticalOffset,
                EncodingCodePage = d.Encoding.IsUnicode ? null : d.Encoding.CodePage,
                Pinned = d.Pinned,
                Confidential = d.Confidential,
                CsvHeader = d.CsvHeader,
                Syntax = d.SyntaxOverride,
                Place = places.TryGetValue(d, out int place) ? place : null,
                Viewed = viewed.TryGetValue(d, out int turn) ? turn : null,
            }).ToList(),
        };
        return session;
    }

    /// <summary>
    /// Opens the last session's files. The files the user is opening (<paramref name="launchFiles"/>, opened by
    /// <paramref name="openLaunchFiles"/>) or else the session's active file are read first and shown at once; the other
    /// files are read after them, while the shown one can be edited.
    /// </summary>
    private async Task RestoreSessionAsync(Func<Task> openLaunchFiles, IReadOnlySet<string> launchFiles)
    {
        // An extra window beside the main one shows only its own files: the session's are open there already.
        var session = OwnsSession ? SettingsStore.LoadSession(_sessionDirectory) : new Session();
        bool launching = launchFiles.Count > 0;
        int restored = await RestoreSessionDocumentsAsync(session, async f =>
            {
                if (!File.Exists(f.Path)) return null;
                var enc = f.EncodingCodePage is int cp ? new TextEncoding(cp, false) : null;
                return await OpenFileAsync(f.Path, enc, activate: false);
            },
            first: (path, backupId) => launching ? path.Length > 0 && launchFiles.Contains(path) : IsSessionActive(session, path, backupId),
            afterFirst: async () =>
            {
                if (launching) await openLaunchFiles();
                else if (SessionActive(session) is { } active) Activate(active);
                if (_active is not null) Editor.Focus();
            });
        if (!launching) await openLaunchFiles(); // a repository to show in the Git tab
        if (_active is null) Activate(SessionActive(session) ?? _files.Documents.FirstOrDefault());
        RestoreTabsAndHistory(shownBySession: !launching);
        if (restored > 0) SetStatusMessage(Loc.T("Status.BackupsRestored", restored));
    }

    private static bool IsSessionActive(Session session, string path, string? backupId) =>
        session.ActiveBackup is { } id ? backupId == id
        : session.ActivePath is { } active && string.Equals(path, active, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private EditorDocument? SessionActive(Session session)
    {
        var active = session.ActiveBackup is { } id ? _files.Documents.FirstOrDefault(d => d.BackupId == id) : null;
        return active ?? (session.ActivePath is not null ? _files.FindByPath(session.ActivePath) : null);
    }

    // ---------------------------------------------------------------- encoding / EOL

    private void ConvertEol(EolKind target)
    {
        if (_active is null || RefusedInOldVersion()) return;
        var doc = _active.Document;
        string text = doc.Text;
        string converted = EolConverter.Convert(text, target);
        int caretLine = Editor.TextArea.Caret.Line, caretCol = Editor.TextArea.Caret.Column;
        if (converted != text) doc.Replace(0, doc.TextLength, converted);
        _active.Eol = target;
        _active.EolMixed = false;
        Editor.TextArea.Caret.Position = new AvaloniaEdit.TextViewPosition(Math.Min(caretLine, doc.LineCount), caretCol);
        UpdateStatus();
        UpdateInfoBar();
    }

    private void ConvertEncoding(TextEncoding target)
    {
        if (_active is null || _active.Encoding == target || RefusedInOldVersion()) return;
        _active.Encoding = target;
        _active.MetadataDirty = true;
        _active.IsLossyDecode = false;
        UpdateStatus();
        UpdateInfoBar();
    }

    private async Task ReopenWithEncodingAsync(TextEncoding encoding)
    {
        if (_active is null || _active.FilePath is null) return;
        if (_active.IsDirty)
        {
            int choice = await Dialogs.Ask(this, AppInfo.Name, Loc.T("Encoding.ReopenDiscard"), Loc.T("Button.Continue"), Loc.T("Button.Cancel"));
            if (choice != 0) return;
        }
        await ReloadAsync(_active, encoding);
    }

    private void ShowEolMenu(Control anchor) => EolMenu().Open(anchor);

    internal ContextMenu EolMenu()
    {
        var menu = new ContextMenu();
        foreach (var item in EolItems(track: false)) menu.Items.Add(item);
        return menu;
    }

    private void ShowEncodingMenu(Control anchor, bool reopen = false)
    {
        var menu = new ContextMenu();
        foreach (var item in BuildEncodingItems(reopen)) menu.Items.Add(item);
        menu.Open(anchor);
    }

    private IEnumerable<object> BuildEncodingItems(bool reopen)
    {
        var header = new MenuItem { Header = Loc.T(reopen ? "Encoding.ReopenAs" : "Encoding.ConvertTo"), IsEnabled = false };
        yield return header;
        string? lastGroup = null;
        MenuItem? groupItem = null;
        foreach (var (group, enc) in TextEncoding.MenuEncodings)
        {
            var e = enc;
            var item = new MenuItem
            {
                Header = enc.DisplayName,
                Icon = _active?.Encoding == enc ? new TextBlock { Text = "✓" } : null,
            };
            item.Click += (_, _) => { if (reopen) ReopenWithEncodingAsync(e).Watch(); else ConvertEncoding(e); };
            if (group == "Unicode") { yield return item; continue; }
            if (group != lastGroup)
            {
                if (groupItem is not null) yield return groupItem;
                groupItem = new MenuItem { Header = Loc.T("Encoding.Group." + group) };
                lastGroup = group;
            }
            groupItem!.Items.Add(item);
        }
        if (groupItem is not null) yield return groupItem;
        if (!reopen)
        {
            yield return new Separator();
            var other = new MenuItem { Header = Loc.T("Encoding.ReopenAs") };
            foreach (var i in BuildEncodingItems(reopen: true).Skip(1)) other.Items.Add(i);
            yield return other;
        }
    }

    private void ShowIndentMenu(Control anchor)
    {
        var menu = new ContextMenu();
        foreach (var item in BuildIndentItems()) menu.Items.Add(item);
        menu.Open(anchor);
    }

    private IEnumerable<object> BuildIndentItems()
    {
        var spaces = new MenuItem { Header = Loc.T("Indent.UseSpaces"), Icon = Editor.Options.ConvertTabsToSpaces ? new TextBlock { Text = "✓" } : null };
        spaces.Click += (_, _) => SetIndentation(true, Editor.Options.IndentationSize);
        var tabs = new MenuItem { Header = Loc.T("Indent.UseTabs"), Icon = !Editor.Options.ConvertTabsToSpaces ? new TextBlock { Text = "✓" } : null };
        tabs.Click += (_, _) => SetIndentation(false, Editor.Options.IndentationSize);
        yield return spaces;
        yield return tabs;
        yield return new Separator();
        foreach (int size in new[] { 2, 3, 4, 8 }.Append(Editor.Options.IndentationSize).Distinct().Order())
        {
            int s = size;
            var item = new MenuItem { Header = Loc.T("Indent.Width", size), Icon = Editor.Options.IndentationSize == size ? new TextBlock { Text = "✓" } : null };
            item.Click += (_, _) => SetIndentation(Editor.Options.ConvertTabsToSpaces, s);
            yield return item;
        }
        yield return new Separator();
        var tabsToSpaces = new MenuItem { Header = Loc.T("Indent.ConvertToSpaces") };
        tabsToSpaces.Click += (_, _) => ConvertIndentationAsync(toSpaces: true).Watch();
        var spacesToTabs = new MenuItem { Header = Loc.T("Indent.ConvertToTabs") };
        spacesToTabs.Click += (_, _) => ConvertIndentationAsync(toSpaces: false).Watch();
        yield return tabsToSpaces;
        yield return spacesToTabs;
        yield return new Separator();
        var settings = new MenuItem { Header = Loc.T("Menu.Settings.Indent") };
        settings.Click += (_, _) => ShowIndentationSettingsAsync().Watch();
        yield return settings;
    }

    private void SetIndentation(bool spaces, int size)
    {
        Editor.Options.ConvertTabsToSpaces = spaces;
        Editor.Options.IndentationSize = size;
        _settings.UseSpaces = spaces;
        _settings.TabSize = size;
        SyncSecondaryOptions();
        UpdateStatus();
    }

    /// <summary>
    /// Converts the indentation of the selected lines, or of the whole document. Tabs become as many spaces as they take on the screen.
    /// How many spaces make a tab is found in the document, whatever the width of a tab is; when it is indented unevenly, the user is asked.
    /// </summary>
    private async Task ConvertIndentationAsync(bool toSpaces)
    {
        var doc = Editor.Document;
        int width = Editor.Options.IndentationSize, unit = width;
        if (!toSpaces)
        {
            var found = Indentation.Analyze(doc.Text);
            if (found.Unit is { } clear) unit = clear;
            else if (found.SpaceLines > 0)
            {
                var choices = found.Steps.Select(s => s.Width).Concat([width, 4, 2]).Where(w => w is >= 2 and <= 8).Distinct().Take(3).ToList();
                string steps = string.Join(", ", found.Steps.Take(5).Select(s => $"{s.Width} ({s.Count}×)"));
                int answer = await Dialogs.Ask(this, Loc.T("Indent.ConvertToTabs"), Loc.T("Indent.UnevenAsk", steps),
                    [.. choices.Select(c => c.ToString()), Loc.T("Button.Cancel")]);
                if (answer < 0 || answer >= choices.Count || !ReferenceEquals(doc, Editor.Document) || !CanEditMain) return;
                unit = choices[answer];
            }
        }
        var (first, last) = Editor.SelectionLength == 0 ? (1, doc.LineCount) : SelectedLineRange();
        var edits = new List<(int Offset, int Length, string Text)>();
        foreach (var line in doc.Lines.Skip(first - 1).Take(last - first + 1))
        {
            int length = 0;
            while (length < line.Length && doc.GetCharAt(line.Offset + length) is ' ' or '\t') length++;
            if (length == 0) continue;
            string old = doc.GetText(line.Offset, length);
            string indent = toSpaces ? Indentation.ToSpaces(old, width) : Indentation.ToTabs(old, unit, width);
            if (indent != old) edits.Add((line.Offset, length, indent));
        }
        ReplaceAtOnce(doc, edits);
        int changed = edits.Count;
        SetStatusMessage(changed == 0 ? Loc.T("Indent.NothingToConvert") : toSpaces ? Loc.T("Indent.ConvertedToSpaces", changed) : Loc.T("Indent.ConvertedToTabs", changed, unit));
    }

    /// <summary>
    /// Many small replacements (in the order of the text) as one change: made one by one, 4000 lines took 7 s. The caret and other places
    /// in the text move as if each had been made alone.
    /// </summary>
    internal static void ReplaceAtOnce(TextDocument doc, IReadOnlyList<(int Offset, int Length, string Text)> edits)
    {
        if (edits.Count == 0) return;
        int start = edits[0].Offset, end = edits[^1].Offset + edits[^1].Length, at = start;
        string old = doc.GetText(start, end - start);
        var text = new System.Text.StringBuilder(old.Length);
        foreach (var (offset, length, replacement) in edits)
        {
            text.Append(old, at - start, offset - at).Append(replacement);
            at = offset + length;
        }
        // The last one first: the offsets of the others are still those of the old text.
        var map = new OffsetChangeMap();
        foreach (var (offset, length, replacement) in edits.Reverse()) map.Add(new OffsetChangeMapEntry(offset, length, replacement.Length));
        doc.Replace(start, end - start, text.ToString(), map);
    }

    /// <summary>A flat list by modification time follows saves and reloads.</summary>
    private void ResortByDate()
    {
        if (_files.Mode == FileListMode.Modified) _files.Rebuild();
    }
}
