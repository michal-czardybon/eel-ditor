using Avalonia.Threading;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Files;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

/// <summary>
/// Unsaved work survives closing the window, a Windows restart, a crash and a power cut (as in Notepad++): see
/// <see cref="DocumentBackups"/>. Closing the window does not ask; the next start brings every unsaved document back,
/// still unsaved, and Ctrl+Z goes back to the file on disk.
/// </summary>
public partial class MainWindow
{
    private DocumentBackups? _backups;

    internal DocumentBackups? BackupsForTests => _backups;

    private void SetupBackups()
    {
        _backups = new DocumentBackups(SettingsStore.BackupDirectory);
        _backups.BackupsChanged += ScheduleSessionSave;
        // Leaving the window is a natural pause: write what is pending.
        Deactivated += (_, _) => _backups?.WritePending();
    }

    /// <summary>
    /// Opens the previous session's documents with their backups (and any backups left by a window that crashed);
    /// returns how many documents came back with unsaved work. The documents <paramref name="first"/> picks (by path
    /// and backup id) are opened before the others and <paramref name="afterFirst"/> runs then, so the file the user is
    /// waiting for can be shown and edited while the rest is read; the documents keep the session's order.
    /// </summary>
    private async Task<int> RestoreSessionDocumentsAsync(Session session, Func<SessionFile, Task<EditorDocument?>> openFile,
        Func<string, string?, bool>? first = null, Func<Task>? afterFirst = null)
    {
        List<Backup> claimable = [];
        // Reading (and decrypting) happens in the background, but only when there is something to read: without
        // backups the start stays as fast as before.
        if (_backups is { Enabled: true } backups && HasBackupFiles(backups.Directory))
        {
            try { claimable = await Task.Run(backups.Claimable); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write(ex); }
        }
        var byId = claimable.ToDictionary(b => b.Header.Id);
        var restored = new List<EditorDocument>();
        var restoredAt = new SortedDictionary<int, EditorDocument>();

        // Backups the session does not list (a crash before the session was written, another window's backups).
        var listed = session.Files.Select(f => f.Backup).OfType<string>().ToHashSet();
        var unlisted = byId.Values.Where(b => !listed.Contains(b.Header.Id)).OrderBy(b => b.Header.SavedUtc).ToList();
        foreach (var b in unlisted) byId.Remove(b.Header.Id);
        bool IsFirst(SessionFile f) => first?.Invoke(f.Path, f.Backup) == true;
        bool IsFirstBackup(Backup b) => first?.Invoke(b.Header.Path ?? "", b.Header.Id) == true;

        // In the session's order: files with their unsaved changes, untitled documents, files gone from the disk.
        async Task RestoreEntries(bool firstOnes)
        {
            for (int index = 0; index < session.Files.Count; index++)
            {
                var entry = session.Files[index];
                if (IsFirst(entry) != firstOnes) continue;
                Backup? backup = entry.Backup is { } id && byId.Remove(id, out var found) ? found : null;
                EditorDocument? doc;
                if (entry.Path.Length == 0)
                {
                    if (backup is null) continue;
                    doc = RestoreUntitled(backup);
                }
                else if (backup is not null && !File.Exists(entry.Path))
                {
                    doc = RestoreMissingFile(backup, entry.Path);
                }
                else
                {
                    doc = await openFile(entry);
                    if (doc is null) continue;
                    if (backup is not null) doc = ApplyBackup(doc, backup);
                }
                ApplySessionEntry(doc, entry);
                restoredAt.TryAdd(index, doc);
                if (backup is not null) restored.Add(doc);
            }
        }

        async Task RestoreUnlisted(bool firstOnes)
        {
            foreach (var backup in unlisted.Where(b => IsFirstBackup(b) == firstOnes))
            {
                EditorDocument? doc = null;
                if (backup.Header.Path is { } path)
                {
                    if (_files.FindByPath(path) is { } open) doc = ApplyBackup(open, backup);
                    else if (File.Exists(path))
                    {
                        var enc = backup.Header.MetadataDirty || backup.Header.Encoding.IsUnicode ? null : backup.Header.Encoding;
                        if (await OpenFileAsync(path, enc, activate: false) is { } opened) doc = ApplyBackup(opened, backup);
                    }
                    else doc = RestoreMissingFile(backup, path);
                }
                doc ??= RestoreUntitled(backup);
                doc.CaretOffset = backup.Header.CaretOffset;
                restored.Add(doc);
            }
        }

        // What the user waits for comes back whole (with its backups) before it is shown; the rest follows.
        await RestoreEntries(firstOnes: true);
        await RestoreUnlisted(firstOnes: true);
        if (afterFirst is not null) await afterFirst();
        using (_files.DeferRebuild())
        {
            await RestoreEntries(firstOnes: false);
            _files.Reorder(restoredAt.Values.Distinct().ToList());
            await RestoreUnlisted(firstOnes: false);
        }

        // Rewritten at once under this window's name, so no other window takes them too.
        foreach (var doc in restored) _backups?.WriteInBackground(doc);
        foreach (string id in _replacedBackups) _backups?.Discard(id);
        _replacedBackups.Clear();
        return restored.Count;
    }

    private static bool HasBackupFiles(string directory)
    {
        try { return BackupFile.List(directory).Any(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    private static void ApplySessionEntry(EditorDocument doc, SessionFile entry)
    {
        doc.CaretOffset = entry.CaretOffset;
        doc.VerticalOffset = entry.VerticalOffset;
        doc.Pinned = entry.Pinned;
        doc.RestoredPlace = entry.Place;
        doc.RestoredViewed = entry.Viewed;
        // A confidential document comes back hidden: the window may open with someone watching.
        doc.Confidential = entry.Confidential;
        doc.CsvHeader = entry.CsvHeader;
        doc.ConfidentialHidden = entry.Confidential;
        if (entry.Syntax is not null) doc.SyntaxOverride = entry.Syntax;
    }

    /// <summary>
    /// Puts the backed-up text over the file's text as one edit: the document is unsaved, and Ctrl+Z shows the file as
    /// it is on disk. When the file changed on disk since the backup, the usual bar offers to compare or reload.
    /// A file that already has unsaved changes of its own keeps them; the backup comes back as an untitled copy.
    /// </summary>
    private EditorDocument ApplyBackup(EditorDocument doc, Backup backup)
    {
        if (backup.Header.Binary) return ApplyBinaryBackup(doc, backup);
        if (doc.IsDirty) return RestoreUntitled(backup);
        if (doc.IsHex) ConvertView(doc, toHex: false);
        var header = backup.Header;
        _backups?.Adopt(doc, header.Id);
        if (doc.Document.Text != backup.Text) doc.Document.Replace(0, doc.Document.TextLength, backup.Text);
        if (header.MetadataDirty)
        {
            doc.Encoding = header.Encoding;
            doc.MetadataDirty = true;
        }
        doc.Eol = header.Eol;
        doc.EolMixed = EolStats.Analyze(backup.Text).IsMixed;
        if (header.Syntax is not null) doc.SyntaxOverride = header.Syntax;
        if (header.ChangedOnDisk || header.BaseHash is not null && header.BaseHash != doc.LastKnownHash)
        {
            doc.DiskState = DiskState.ChangedOnDisk;
            doc.BaseText = null; // the file is no longer the one the backed-up changes were made to
        }
        if (!doc.IsDirty)
        {
            // The file on disk already holds exactly this: the backup goes, the document is tracked as usual.
            _backups?.Forget(doc);
            _backups?.Track(doc);
        }
        return doc;
    }

    /// <summary>The same for a file edited in the hex view. A file with changes of its own keeps them.</summary>
    private EditorDocument ApplyBinaryBackup(EditorDocument doc, Backup backup)
    {
        var header = backup.Header;
        if (doc.IsDirty || !doc.IsHex && !ConvertView(doc, toHex: true)) return doc;
        byte[] data = Convert.FromBase64String(backup.Text);
        _backups?.Adopt(doc, header.Id);
        if (header.Syntax is not null) doc.SyntaxOverride = header.Syntax;
        if (!doc.Bytes!.Span.SequenceEqual(data)) doc.Bytes.Replace(0, doc.Bytes.Length, data);
        if (header.ChangedOnDisk || header.BaseHash is not null && header.BaseHash != doc.LastKnownHash)
            doc.DiskState = DiskState.ChangedOnDisk;
        if (!doc.IsDirty)
        {
            _backups?.Forget(doc);
            _backups?.Track(doc);
        }
        return doc;
    }

    /// <summary>An untitled document comes back with its number and its text (undoable back to empty).</summary>
    private EditorDocument RestoreUntitled(Backup backup)
    {
        var header = backup.Header;
        int? number = header.UntitledNumber > 0 && !_files.Documents.Any(d => d.IsUntitled && d.UntitledNumber == header.UntitledNumber)
            ? header.UntitledNumber : null;
        var textDocument = new TextDocument();
        textDocument.Insert(0, backup.Text);
        var doc = new EditorDocument(textDocument, null, number)
        {
            Encoding = header.Encoding,
            Eol = header.Eol,
            EolMixed = EolStats.Analyze(backup.Text).IsMixed,
            SyntaxOverride = header.Syntax,
            RevisionPath = header.RevisionPath,
        };
        // A copy of a file's changes (the file had its own) must not take that file's backup over.
        if (header.Path is null) _backups?.Adopt(doc, header.Id);
        else _replacedBackups.Add(header.Id);
        AddRestoredDocument(doc);
        return doc;
    }

    /// <summary>The file is gone from the disk: the document keeps its path, its text, and the "deleted" bar.</summary>
    private EditorDocument RestoreMissingFile(Backup backup, string path)
    {
        var header = backup.Header;
        var textDocument = new TextDocument(header.Binary ? "" : backup.Text) { FileName = Path.GetFullPath(path) };
        var doc = new EditorDocument(textDocument, path)
        {
            Encoding = header.Encoding,
            Eol = header.Eol,
            EolMixed = EolStats.Analyze(backup.Text).IsMixed,
            SyntaxOverride = header.Syntax,
            LastKnownHash = header.BaseHash,
            DiskState = DiskState.Deleted,
            MetadataDirty = true,
        };
        if (header.Binary)
        {
            doc.LooksBinary = header.Syntax is null;
            doc.SetBytes(new ByteBuffer(Convert.FromBase64String(backup.Text)));
        }
        _backups?.Adopt(doc, header.Id);
        AddRestoredDocument(doc);
        _monitor.Watch(doc.FilePath!);
        return doc;
    }

    private void AddRestoredDocument(EditorDocument doc)
    {
        doc.PropertyChanged += OnDocumentPropertyChanged;
        WatchDirtyState(doc);
        _files.Add(doc);
        _backups?.Track(doc);
    }

    /// <summary>Backups restored under a new id (as an untitled copy): deleted once the new ones are written.</summary>
    private readonly List<string> _replacedBackups = [];

    /// <summary>
    /// The program is going down after an error nothing caught: a last attempt to back up every document. On the UI
    /// thread it is direct; from another thread it waits for the UI thread a few seconds at most.
    /// </summary>
    internal void BackUpBeforeCrash()
    {
        try
        {
            if (_backups is null) return;
            if (Dispatcher.UIThread.CheckAccess()) _backups.WriteAllNow(_files.Documents.ToList());
            else Dispatcher.UIThread.InvokeAsync(() => _backups.WriteAllNow(_files.Documents.ToList())).GetTask().Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception)
        {
            // Nothing more can be done; the periodic backups are on disk already.
        }
    }

    /// <summary>Tests: what a crash leaves behind (backups on disk, no closing), so another window can restore it.</summary>
    internal void SimulateCrashForTests()
    {
        _backups?.SimulateCrash();
        _closingConfirmed = true;
        _monitor.Dispose();
    }
}
