using Avalonia.Controls;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Git;
using EelDitor.Core.Svn;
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
        int request = ++_gitShowRequest;
        from ??= await GitService.ParentAsync(root, to.Hash);
        string oldPath = file.OriginalPath ?? file.Path;
        byte[] after = file.Status.StartsWith('D') ? [] : await GitService.ShowAsync(root, to.Hash, file.Path) ?? [];
        byte[] before = from is null || file.Status.StartsWith('A') ? [] : await GitService.ShowAsync(root, from, oldPath) ?? [];
        if (request != _gitShowRequest) return; // a later click was read first, or a file was opened meanwhile
        SetActiveDocumentAside();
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

    /// <summary>
    /// A command of the repository log that can change the files (checkout, reset, revert, cherry-pick): unsaved
    /// documents of the repository are confirmed first; afterwards the files git changed are reloaded (or reported as
    /// changed on disk when they have unsaved edits) and the Git tab is refreshed. A failure opens the git console.
    /// </summary>
    internal async Task<bool> RunRepositoryCommandAsync(Window owner, string root, string name, Func<Task<GitService.Result>> command)
    {
        if (_files.Documents.Any(d => d.IsDirty && d.FilePath is { } path && RepositoryComparer.Equals(root, Repositories.FindRoot(path)))
            && await Dialogs.Ask(owner, "git " + name, Loc.T("Git.UnsavedBeforeCommand", name), name, Loc.T("Button.Cancel")) != 0)
            return false;
        var r = await command();
        PollFilesOnDisk();
        await RefreshGitAsync(root);
        await RefreshHeadDiffAsync(root);
        return r.ExitCode == 0;
    }

    /// <summary>The Git tab's status of a repository read again (Refresh in the repository log).</summary>
    internal Task RefreshRepositoryAsync(string root) => RefreshGitAsync(root);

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
