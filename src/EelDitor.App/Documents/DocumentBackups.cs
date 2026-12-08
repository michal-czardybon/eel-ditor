using System.ComponentModel;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using EelDitor.App.Services;
using EelDitor.Core.Files;

namespace EelDitor.App.Documents;

/// <summary>
/// Keeps a backup of every document with unsaved work (Notepad++ style), so closing the window, a Windows restart, a
/// crash or a power cut loses at most the last few seconds. A backup is written <see cref="IdleDelay"/> after typing
/// stops, at the latest <see cref="MaxDelay"/> after the first unsaved change, from a snapshot of the text on a
/// background thread (typing never waits), and is deleted as soon as the document has nothing unsaved (saved,
/// closed without saving, undone back to the file). One instance per window, owning its backups through a
/// <see cref="BackupInstanceLock"/>.
/// </summary>
internal sealed class DocumentBackups : IDisposable
{
    private readonly string _directory;
    private readonly BackupInstanceLock? _lock;
    private readonly Dictionary<EditorDocument, State> _states = new(ReferenceEqualityComparer.Instance);
    private readonly object _queueGate = new();
    private Task _queue = Task.CompletedTask;
    private bool _disposed;

    private sealed class State
    {
        public required EventHandler<DocumentChangeEventArgs> OnChanged;
        public required PropertyChangedEventHandler OnProperty;
        public CancellationTokenSource? Timer;
        public DateTime? PendingSince;
        /// <summary>What the last backup holds; null when it must be written again.</summary>
        public WrittenState? Written;
        public volatile bool WriteFailed;
    }

    private sealed record WrittenState(ITextSourceVersion? Version, string Header);

    public DocumentBackups(string directory)
    {
        _directory = directory;
        try
        {
            _lock = BackupInstanceLock.Acquire(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // No backups this time: closing asks about unsaved documents as it used to.
            ErrorLog.Write(ex);
        }
    }

    internal TimeSpan IdleDelay { get; set; } = TimeSpan.FromSeconds(10);
    internal TimeSpan MaxDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Documents this long (several MB) are backed up less often.</summary>
    private const int LargeDocumentChars = 4_000_000;

    public string Directory => _directory;

    public string? InstanceId => _lock?.Id;

    public bool Enabled => _lock is not null && !_disposed;

    /// <summary>A document got its first backup or lost its last one: the session should list it (or stop listing it).</summary>
    public event Action? BackupsChanged;

    public void Track(EditorDocument doc)
    {
        if (_states.ContainsKey(doc)) return;
        var state = new State
        {
            OnChanged = (_, _) => Schedule(doc),
            OnProperty = (_, e) =>
            {
                if (e.PropertyName is nameof(EditorDocument.IsDirty) or nameof(EditorDocument.Encoding)
                    or nameof(EditorDocument.DiskState) or nameof(EditorDocument.FilePath))
                    Schedule(doc);
            },
        };
        _states[doc] = state;
        doc.Document.Changed += state.OnChanged;
        doc.PropertyChanged += state.OnProperty;
        if (doc.NeedsBackup) Schedule(doc);
    }

    /// <summary>The document is closed: no more backups, and the one it has is deleted (it was saved or discarded).</summary>
    public void Forget(EditorDocument doc)
    {
        if (!_states.Remove(doc, out var state)) return;
        doc.Document.Changed -= state.OnChanged;
        doc.PropertyChanged -= state.OnProperty;
        state.Timer?.Cancel();
        DeleteBackup(doc, state);
    }

    /// <summary>A document restored from a backup keeps that backup's id: the next write replaces it.</summary>
    public void Adopt(EditorDocument doc, string backupId) => doc.BackupId = backupId;

    private void Schedule(EditorDocument doc)
    {
        if (!Enabled || !_states.TryGetValue(doc, out var state)) return;
        if (!doc.NeedsBackup)
        {
            // Nothing unsaved any more (saved, undone to the file's text): the backup goes at once.
            state.Timer?.Cancel();
            state.PendingSince = null;
            DeleteBackup(doc, state);
            return;
        }
        var now = DateTime.UtcNow;
        state.PendingSince ??= now;
        bool large = doc.Document.TextLength > LargeDocumentChars;
        var idle = large ? IdleDelay * 6 : IdleDelay;
        var max = large ? MaxDelay * 4 : MaxDelay;
        var due = now + idle < state.PendingSince.Value + max ? now + idle : state.PendingSince.Value + max;
        var delay = due - now;
        state.Timer?.Cancel();
        var cts = state.Timer = new CancellationTokenSource();
        _ = Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            Dispatcher.UIThread.Post(() => { if (!cts.IsCancellationRequested) WriteInBackground(doc); }, DispatcherPriority.Background);
        }, TaskScheduler.Default);
    }

    /// <summary>Writes the pending backups now, in the background (the window lost the focus).</summary>
    public void WritePending()
    {
        foreach (var (doc, state) in _states.ToList())
            if (state.PendingSince is not null) WriteInBackground(doc);
    }

    /// <summary>Writes the document's backup now, in the background (used after restoring it, to own it).</summary>
    public void WriteInBackground(EditorDocument doc)
    {
        if (!Enabled || !_states.TryGetValue(doc, out var state)) return;
        state.Timer?.Cancel();
        state.PendingSince = null;
        if (!doc.NeedsBackup) { DeleteBackup(doc, state); return; }
        var (header, written) = Describe(doc);
        if (!state.WriteFailed && state.Written == written) return;
        bool created = doc.BackupId is null;
        doc.BackupId ??= BackupFile.NewId();
        header.Id = doc.BackupId;
        // Taken here, on the UI thread; turned into the backup's text in the background.
        var bytes = doc.Bytes?.ToArray();
        var snapshot = bytes is null ? doc.Document.CreateSnapshot() : null;
        state.Written = written;
        state.WriteFailed = false;
        Enqueue(() =>
        {
            try { BackupFile.Write(_directory, header, snapshot?.Text ?? Convert.ToBase64String(bytes!)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                state.WriteFailed = true;
                ErrorLog.Write(ex);
            }
        });
        if (created) BackupsChanged?.Invoke();
    }

    /// <summary>
    /// Writes every document's backup before the window closes (or the program goes down), on the calling thread, and
    /// returns the documents with unsaved work that could not be backed up — those still have to be asked about.
    /// </summary>
    public List<EditorDocument> WriteAllNow(IEnumerable<EditorDocument> documents)
    {
        var unprotected = new List<EditorDocument>();
        WaitForQueue(TimeSpan.FromSeconds(10));
        foreach (var doc in documents)
        {
            _states.TryGetValue(doc, out var state);
            if (!doc.NeedsBackup)
            {
                if (state is not null) { state.Timer?.Cancel(); DeleteBackupNow(doc); }
                continue;
            }
            if (!Enabled || state is null) { unprotected.Add(doc); continue; }
            state.Timer?.Cancel();
            state.PendingSince = null;
            var (header, written) = Describe(doc);
            doc.BackupId ??= BackupFile.NewId();
            header.Id = doc.BackupId;
            if (!state.WriteFailed && state.Written == written && File.Exists(BackupFile.PathOf(_directory, doc.BackupId))) continue;
            try
            {
                BackupFile.Write(_directory, header, doc.Bytes is { } buffer ? Convert.ToBase64String(buffer.Span) : doc.Document.Text);
                state.Written = written;
                state.WriteFailed = false;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
            {
                ErrorLog.Write(ex);
                state.Written = null;
                unprotected.Add(doc);
            }
        }
        return unprotected;
    }

    /// <summary>
    /// Backups left by windows that are no longer running (closed, crashed, killed), to be restored. A backup that
    /// cannot be read (damaged, or encrypted with a key that is gone after a password reset) is renamed to
    /// ".unreadable", logged and left alone.
    /// </summary>
    public List<Backup> Claimable()
    {
        var result = new List<Backup>();
        if (!Enabled) return result;
        var alive = new Dictionary<string, bool>();
        foreach (string path in BackupFile.List(_directory).ToList())
        {
            Backup backup;
            try
            {
                backup = BackupFile.Read(path);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Security.Cryptography.CryptographicException)
            {
                ErrorLog.Write(ex);
                try { File.Move(path, path + ".unreadable", overwrite: true); }
                catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException) { }
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            string owner = backup.Header.Instance;
            if (owner == InstanceId) continue;
            if (!alive.TryGetValue(owner, out bool running)) alive[owner] = running = BackupInstanceLock.IsAlive(_directory, owner);
            if (!running) result.Add(backup);
        }
        return result;
    }

    private (Core.Files.BackupHeader Header, WrittenState Written) Describe(EditorDocument doc)
    {
        var header = new Core.Files.BackupHeader
        {
            Instance = InstanceId ?? "",
            Path = doc.FilePath,
            UntitledNumber = doc.IsUntitled ? doc.UntitledNumber : 0,
            CodePage = doc.Encoding.CodePage,
            Bom = doc.Encoding.HasBom,
            Eol = doc.Eol,
            MetadataDirty = doc.MetadataDirty,
            BaseHash = doc.LastKnownHash,
            ChangedOnDisk = doc.DiskState == DiskState.ChangedOnDisk,
            Syntax = doc.SyntaxOverride,
            Binary = doc.IsHex,
            RevisionPath = doc.RevisionPath,
        };
        // Everything but the time and the caret decides whether the backup is out of date.
        string key = string.Join("|", header.Path, header.CodePage, header.Bom, header.Eol, header.MetadataDirty,
            header.BaseHash, header.ChangedOnDisk, header.Syntax, doc.Bytes?.Version);
        header.CaretOffset = doc.CaretOffset;
        header.SavedUtc = DateTime.UtcNow;
        return (header, new WrittenState(doc.Document.Version, key));
    }

    private void DeleteBackup(EditorDocument doc, State state)
    {
        state.Written = null;
        if (doc.BackupId is not { } id) return;
        doc.BackupId = null;
        Enqueue(() =>
        {
            try { BackupFile.Delete(_directory, id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write(ex); }
        });
        BackupsChanged?.Invoke();
    }

    /// <summary>Deletes a backup no document uses any more, after the writes already queued.</summary>
    public void Discard(string id) => Enqueue(() =>
    {
        try { BackupFile.Delete(_directory, id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { ErrorLog.Write(ex); }
    });

    private void DeleteBackupNow(EditorDocument doc)
    {
        if (_states.TryGetValue(doc, out var state)) state.Written = null;
        if (doc.BackupId is not { } id) return;
        doc.BackupId = null;
        try { BackupFile.Delete(_directory, id); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { ErrorLog.Write(ex); }
    }

    /// <summary>Writes and deletes run one after another, in order, off the UI thread.</summary>
    private void Enqueue(Action work)
    {
        lock (_queueGate) _queue = _queue.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    internal bool WaitForQueue(TimeSpan timeout)
    {
        Task queue;
        lock (_queueGate) queue = _queue;
        try { return queue.Wait(timeout); }
        catch (AggregateException) { return true; }
    }

    /// <summary>The window is closing: pending writes finish, the backups stay for the next start, the lock is released.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        foreach (var state in _states.Values) state.Timer?.Cancel();
        WaitForQueue(TimeSpan.FromSeconds(10));
        _disposed = true;
        _lock?.Dispose();
    }

    /// <summary>Tests: the window "crashes": nothing more is written or deleted, and its backups are free to take.</summary>
    internal void SimulateCrash()
    {
        foreach (var state in _states.Values) state.Timer?.Cancel();
        WaitForQueue(TimeSpan.FromSeconds(10));
        _disposed = true;
        _lock?.Dispose();
    }
}
