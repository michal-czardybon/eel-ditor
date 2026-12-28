using AvaloniaEdit.Document;
using EelDitor.App.Services;
using EelDitor.Core.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EelDitor.App.Documents;

public enum DiskState { Normal, ChangedOnDisk, Deleted }

/// <summary>A file as it was in a commit: <paramref name="FullPath"/> is the file's path now (its name in the commit may differ).</summary>
internal sealed record OldVersion(string Root, Core.Git.GitCommit Commit, string FullPath);

/// <summary>One open file (or untitled buffer) with everything needed to save it back byte-exactly.</summary>
public sealed partial class EditorDocument : ObservableObject
{
    private static int _untitledCounter;

    /// <param name="untitledNumber">An untitled document restored from a backup keeps its number ("Untitled 3").</param>
    /// <param name="version">An old version of a file, to look at (<see cref="Version"/>); it has no file and no number.</param>
    internal EditorDocument(TextDocument document, OldVersion version) : this(document, null, 0, version) { }

    public EditorDocument(TextDocument document, string? filePath, int? untitledNumber = null) : this(document, filePath, untitledNumber, null) { }

    private EditorDocument(TextDocument document, string? filePath, int? untitledNumber, OldVersion? version)
    {
        Version = version;
        if (version is not null) { Temporary = true; RevisionPath = version.Commit.PathAtCommit; }
        Document = document;
        _filePath = filePath is null ? null : Path.GetFullPath(filePath);
        if (filePath is null && version is null)
        {
            UntitledNumber = untitledNumber is > 0 and int n ? n : ++_untitledCounter;
            if (UntitledNumber > _untitledCounter) _untitledCounter = UntitledNumber;
        }
        Document.UndoStack.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(UndoStack.IsOriginalFile)) return;
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(Title));
        };
    }

    public TextDocument Document { get; }

    /// <summary>
    /// The bytes of a document shown in the hex view; null for a text document. While set, <see cref="Document"/> is
    /// empty and unused.
    /// </summary>
    public Core.Files.ByteBuffer? Bytes { get; private set; }

    public bool IsHex => Bytes is not null;

    /// <summary>Shows the document as bytes (a buffer) or as text again (null).</summary>
    internal void SetBytes(Core.Files.ByteBuffer? bytes)
    {
        if (Bytes is not null) Bytes.Changed -= OnBytesChanged;
        Bytes = bytes;
        if (Bytes is not null) Bytes.Changed += OnBytesChanged;
        OnPropertyChanged(nameof(IsHex));
        OnBytesChanged();
    }

    private void OnBytesChanged()
    {
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Title));
    }

    public int UntitledNumber { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FileName), nameof(DirectoryPath), nameof(IsUntitled), nameof(Title))]
    private string? _filePath;

    public bool IsUntitled => FilePath is null;

    /// <summary>
    /// Set for an old version of a file, shown from its history or the log: read-only and <see cref="Temporary"/>, so it is
    /// not in Open files and goes when another document is shown.
    /// </summary>
    internal OldVersion? Version { get; }

    public string FileName => Version is { } old ? $"{Path.GetFileName(old.FullPath)} ({old.Commit.ShortHash})" : FilePath is null ? Loc.T("Doc.Untitled", UntitledNumber) : Path.GetFileName(FilePath);

    public string DirectoryPath => FilePath is null ? "" : Path.GetDirectoryName(FilePath) ?? "";

    public string Title => (IsDirty ? "● " : "") + FileName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty), nameof(Title))]
    private bool _metadataDirty;

    /// <summary>Unsaved text changes, or an encoding/EOL conversion not yet written.</summary>
    public bool IsDirty => (Bytes?.IsModified ?? !Document.UndoStack.IsOriginalFile) || MetadataDirty;

    [ObservableProperty]
    private TextEncoding _encoding = TextEncoding.Utf8;

    /// <summary>Line terminator used for new files and for conversions; existing lines keep their own.</summary>
    [ObservableProperty]
    private EolKind _eol = EolConverter.PlatformDefault;

    partial void OnEolChanged(EolKind value) => EelDitor.App.Editor.NewLines.Choose(Document, value);

    [ObservableProperty]
    private bool _eolMixed;

    [ObservableProperty]
    private bool _isLossyDecode;

    [ObservableProperty]
    private bool _looksBinary;

    [ObservableProperty]
    private DiskState _diskState;

    /// <summary>
    /// The state before the file was deleted: it comes back with the same content (a branch switched away and back,
    /// a program saving by deleting and creating) to this state, not to "changed on disk". Unknown: changed.
    /// </summary>
    public DiskState StateBeforeDeletion { get; set; } = DiskState.ChangedOnDisk;

    [ObservableProperty]
    private string _syntaxName = "";

    [ObservableProperty]
    private bool _pinned;

    /// <summary>
    /// Marked confidential by the user: its text is hidden after a minute without use and when a Teams call starts,
    /// until it is shown again (<see cref="ConfidentialHidden"/>). Kept in the session.
    /// </summary>
    [ObservableProperty]
    private bool _confidential;

    /// <summary>A confidential document's text is hidden now (a cover with "Show confidential content" instead).</summary>
    [ObservableProperty]
    private bool _confidentialHidden;

    [ObservableProperty]
    private bool _isActive;

    /// <summary>Git status letter (M, A, ?, D, U, R) or empty.</summary>
    /// <summary>Internal git letter: M modified, A added, ? untracked, D deleted, R renamed, U conflict; "" = clean or not in a repo.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GitBadge), nameof(GitModified), nameof(GitAdded), nameof(GitDeleted), nameof(GitConflict), nameof(Tooltip))]
    private string _gitStatus = "";

    /// <summary>Root of the git repository the file belongs to, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Tooltip))]
    private string? _gitRoot;

    /// <summary>Letter shown in the files panel (VS Code style: U = untracked/new, C = conflict).</summary>
    public string GitBadge => GitStatus switch { "?" => "U", "U" => "C", var s => s };

    public bool GitModified => GitStatus is "M" or "R";
    public bool GitAdded => GitStatus is "A" or "?";
    public bool GitDeleted => GitStatus is "D";
    public bool GitConflict => GitStatus is "U";

    /// <summary>Full path, plus the git state for files in a repository.</summary>
    public string? Tooltip => FilePath is null ? null
        : GitRoot is null ? FilePath
        : FilePath + Environment.NewLine + Services.Loc.T("Git.InRepo", Services.Loc.T(Core.Git.GitService.StatusKey(GitStatus)));

    public bool IsLarge { get; set; }

    /// <summary>One save of the document at a time (see <c>MainWindow.SaveToAsync</c>).</summary>
    internal SemaphoreSlim SaveGate { get; } = new(1, 1);

    public DateTime LastWriteTimeUtc { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText))]
    private long _fileSize;

    /// <summary>Whether the list of open files shows sizes (one setting for all).</summary>
    internal static bool ShowSizes { get; set; } = true;

    /// <summary>The size of the file on the disk, for the list; empty for a document without a file.</summary>
    public string SizeText => ShowSizes && FilePath is not null ? FormatSize(FileSize) : "";

    internal void SizeTextChanged() => OnPropertyChanged(nameof(SizeText));

    /// <summary>"512 B", "3.4 KB", "120 KB", "1.2 MB" (a KB has 1024 bytes, as in Explorer).</summary>
    internal static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        double size = bytes;
        string[] units = ["KB", "MB", "GB", "TB"];
        int unit = -1;
        do { size /= 1024; unit++; } while (size >= 999.5 && unit < units.Length - 1);
        return size.ToString(size < 9.95 ? "0.#" : "0") + " " + units[unit];
    }

    /// <summary>Hash of the bytes we last read or wrote, to ignore our own writes in the file watcher.</summary>
    public string? LastKnownHash { get; set; }

    /// <summary>
    /// The file's text the unsaved changes started from (as opened, saved or reloaded): the common base of a three-way
    /// merge when the file changes on disk. Null when not known (a restored backup of a file that changed meanwhile).
    /// A snapshot of the document shares its storage, so it costs little.
    /// </summary>
    internal AvaloniaEdit.Document.ITextSource? BaseText { get; set; }

    /// <summary>The text and base from before the last merge, to notice that it was undone.</summary>
    internal (string Mine, string Base)? MergeUndo { get; set; }

    /// <summary>A merge left conflict markers in the text.</summary>
    internal bool MergeConflicts { get; set; }

    /// <summary>The backup of the unsaved changes (<see cref="DocumentBackups"/>); null while there is none.</summary>
    public string? BackupId { get; internal set; }

    /// <summary>Unsaved work worth a backup: changes to a file, or an untitled document with some text.</summary>
    public bool NeedsBackup => IsDirty && !(IsUntitled && Document.TextLength == 0);

    /// <summary>"Display as": a TextMate language id, <see cref="PlainTextSyntax"/> or <see cref="MarkdownSyntax"/>; null = by extension.</summary>
    public string? SyntaxOverride { get; set; }

    public const string PlainTextSyntax = "plaintext";
    public const string MarkdownSyntax = "markdown";
    public const string CsvSyntax = "csv";
    public const string HexSyntax = "hex";

    /// <summary>The view the file should have: asked for ("Display as"), or a file that looks binary.</summary>
    internal bool WantsHex => SyntaxOverride == HexSyntax || SyntaxOverride is null && LooksBinary;

    // A Git revision opened as a copy still uses the original filename to pick its syntax.
    internal string? RevisionPath { get; init; }
    internal string? SyntaxPath => FilePath ?? RevisionPath;

    public bool IsMarkdown => IsHex ? false : SyntaxOverride is { } o
        ? o == MarkdownSyntax
        : SyntaxPath is not { } path || IsMarkdownPath(path);

    /// <summary>A CSV or TSV file (by its extension, or "Display as CSV"): shown as a table.</summary>
    public bool IsCsv => !IsHex && SyntaxOverride is { } o ? o == CsvSyntax : !IsHex && SyntaxPath is { } path && IsCsvPath(path);

    internal static bool IsCsvPath(string? path) =>
        Path.GetExtension(path)?.ToLowerInvariant() is ".csv" or ".tsv" or ".tab";

    /// <summary>The delimiter of a CSV file, found when it is first shown (none: not yet).</summary>
    public char CsvDelimiter { get; set; }

    /// <summary>The user's choice whether the first row of a CSV file is a header; null: guessed. Kept in the session.</summary>
    public bool? CsvHeader { get; set; }

    /// <summary>
    /// Opened from the Git tab for a look (its changes, or the file itself), not by the user: it is not listed in Open
    /// files, not kept in the session, and closed when another document is shown. It becomes the user's own (listed)
    /// when edited, opened in another way, or added to Open files from the Git tab's menu. In a window started on a
    /// repository it does not make the window save its session over the user's.
    /// </summary>
    public bool Temporary { get; set; }

    /// <summary>
    /// Closed by the user. What still holds the document (a search result, a file's history, work that was waiting for
    /// git or the disk) must not show it again: edits in it would be in no list, no backup and no save.
    /// </summary>
    public bool IsClosed { get; private set; }

    public void MarkClosed() => IsClosed = true;

    /// <summary>The user closed the bar about the irregular rows of this CSV file (until it is opened again).</summary>
    public bool CsvNoticeDismissed { get; set; }

    internal static bool IsMarkdownPath(string? path) =>
        Path.GetExtension(path)?.ToLowerInvariant() is ".md" or ".markdown" or ".mdown" or ".mkd";

    // View state restored when the document is shown again.
    public int CaretOffset { get; set; }
    /// <summary>
    /// The other end of the selection (the caret is one end); null without one. Not an offset that defaults to 0:
    /// whatever sets only the caret (a restored session, a backup) would select everything before it.
    /// </summary>
    public int? SelectionAnchor { get; set; }
    /// <summary>
    /// The first line in view and how far down into it the view starts (0: not known; then <see cref="VerticalOffset"/>).
    /// A pixel offset alone points elsewhere when the document is shown again: the heights of wrapped lines that
    /// were scrolled past are estimates again until they are drawn.
    /// </summary>
    public int TopLine { get; set; }
    /// <summary>The line heights measured when it was last in the editor.</summary>
    internal Editor.LineHeightMemory? LineHeights { get; set; }
    public double TopLineOffset { get; set; }
    public double VerticalOffset { get; set; }
    public double HorizontalOffset { get; set; }

    /// <summary>Most recently used ordering (higher = more recent).</summary>
    public long LastActivated { get; set; }

    /// <summary>Its place among the tabs in the session it was restored from.</summary>
    public int? RestoredPlace { get; set; }

    /// <summary>Its place in the last session's row of Back and Forward.</summary>
    public int? RestoredViewed { get; set; }

    /// <summary>Shown in Cyrillic (display only, the file is unchanged); null = as written.</summary>
    public string? CyrillicView { get; set; }

    /// <summary>Long lines were just converted: the info bar offers to show the changes as a word diff.</summary>
    public string? ReflowNotice { get; set; }

    /// <summary>The text the notice is about: any later change (typing, Ctrl+Z) makes it stale, and it goes.</summary>
    public AvaloniaEdit.Document.ITextSourceVersion? ReflowVersion { get; set; }

    /// <summary>The user chose to leave the mixed line endings as they are (the bar is not shown again for them).</summary>
    public bool EolMixedAccepted { get; set; }

    /// <summary>
    /// After edits that cancel out (typing and deleting, undoing by hand) the text can be identical to the file again
    /// while the undo stack says it is changed. If the encoded bytes equal what is on disk, the document is clean.
    /// </summary>
    public void ClearDirtyIfSameAsDisk()
    {
        if (IsHex || Document.UndoStack.IsOriginalFile || MetadataDirty || FilePath is null || LastKnownHash is null
            || IsLarge || Document.TextLength > 4 * 1024 * 1024) return;
        try
        {
            var bytes = Core.Text.TextFile.Encode(Document.Text, Encoding);
            if (Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(bytes)) == LastKnownHash)
                Document.UndoStack.MarkAsOriginalFile();
        }
        catch (Core.Text.UnencodableCharactersException)
        {
            // Not encodable in the file's encoding: certainly different from the file.
        }
    }

    /// <summary>What the document holds now: what a save writes, marked saved when the write has finished.</summary>
    public readonly record struct SavedState(ITextSourceVersion Text, long Bytes);

    public SavedState State => new(Document.Version, Bytes?.State ?? 0);

    public void MarkSaved() => MarkSaved(State);

    /// <summary>
    /// The file now holds <paramref name="saved"/>. Edits made while it was being written are not in it: the document
    /// stays modified (and is unmodified again when they are undone, see <see cref="ClearDirtyIfSameAsDisk"/>).
    /// </summary>
    public void MarkSaved(SavedState saved)
    {
        Bytes?.MarkSaved(saved.Bytes);
        if (saved.Text == Document.Version) Document.UndoStack.MarkAsOriginalFile();
        else Document.UndoStack.DiscardOriginalFileMarker();
        MetadataDirty = false;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Title));
    }

    partial void OnDiskStateChanged(DiskState value) => OnPropertyChanged(nameof(Title));

    public void RaiseTitleChanged() => OnPropertyChanged(nameof(Title));

    /// <summary>After the bytes were marked as saved (the buffer raises nothing for that).</summary>
    internal void RaiseDirtyChanged() => OnBytesChanged();
}
