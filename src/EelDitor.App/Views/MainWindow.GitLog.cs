using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Git;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

/// <summary>What the repository log (<see cref="GitLogWindow"/>) does in the main window with a file of a commit.</summary>
public partial class MainWindow
{
    private static string Short(string hash) => hash.Length > 8 ? hash[..8] : hash;

    private static string DecodeRevision(byte[] bytes) => TextFile.Decode(bytes, null).Text;

    /// <summary>
    /// The changes of a file: in a commit (against its first parent, when <paramref name="from"/> is null) or between
    /// two commits, as a read-only comparison.
    /// </summary>
    internal async Task ShowCommitFileChangesAsync(string root, string? from, GitCommit to, GitCommitFile file)
    {
        from ??= await GitService.ParentAsync(root, to.Hash);
        string oldPath = file.OriginalPath ?? file.Path;
        byte[] after = file.Status.StartsWith('D') ? [] : await GitService.ShowAsync(root, to.Hash, file.Path) ?? [];
        byte[] before = from is null || file.Status.StartsWith('A') ? [] : await GitService.ShowAsync(root, from, oldPath) ?? [];
        OpenDiff($"{(from is null ? "∅" : Short(from))}: {oldPath}", DecodeRevision(before),
            $"{to.ShortHash}: {to.Subject}", new TextDocument(DecodeRevision(after)), rightEditable: false, Path.Combine(root, file.Path));
        BringToFront();
    }

    /// <summary>The file as it was in a commit, as a read-only document of its own.</summary>
    internal async Task OpenFileVersionAsync(string root, GitCommit commit, string relativePath)
    {
        var bytes = await GitService.ShowAsync(root, commit.Hash, relativePath);
        if (bytes is null) { SetStatusMessage(Loc.T("Git.LogFileMissing", relativePath, commit.ShortHash)); return; }
        var loaded = TextFile.Decode(bytes, null);
        var rev = new EditorDocument(new TextDocument(loaded.Text), null)
        {
            RevisionPath = relativePath,
            Encoding = loaded.Encoding,
            Eol = loaded.Eol.Dominant(EolConverter.PlatformDefault),
        };
        rev.PropertyChanged += OnDocumentPropertyChanged;
        _files.Add(rev);
        _backups?.Track(rev);
        Activate(rev);
        SetStatusMessage(Loc.T("Git.RevisionOpened", commit.ShortHash, Path.GetFileName(relativePath)));
        BringToFront();
    }

    /// <summary>The file of a commit against the working copy (opened if needed, editable).</summary>
    internal async Task CompareWithWorkingCopyAsync(string root, GitCommit commit, GitCommitFile file)
    {
        string full = Path.Combine(root, file.Path);
        if (!File.Exists(full)) { SetStatusMessage(Loc.T("Git.LogNotOnDisk", file.Path)); return; }
        if (await OpenFileAsync(full) is not { } doc) return;
        await CompareCommitWithCurrentAsync(doc, root, commit with { PathAtCommit = file.Path });
        BringToFront();
    }
}
