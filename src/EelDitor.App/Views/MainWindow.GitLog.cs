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
        using var busy = Busy();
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

    /// <summary>"Open this version" in the repository log.</summary>
    internal async Task OpenFileVersionAsync(string root, GitCommit commit, string relativePath)
    {
        await ShowVersionAsync(root, commit with { PathAtCommit = relativePath }, Path.GetFullPath(Path.Combine(root, relativePath)));
        BringToFront();
    }

    /// <summary>
    /// A file as it was in a commit: a read-only view for a look, not one of the open files (user's decision: it was an unsaved
    /// document named "Untitled 2"). It stands next to the file, which stays marked in Open files.
    /// </summary>
    private async Task ShowVersionAsync(string root, GitCommit commit, string fullPath)
    {
        using var busy = Busy();
        int request = ++_gitShowRequest;
        var bytes = await RevisionAsync(root, commit.Hash, commit.PathAtCommit);
        if (request != _gitShowRequest) return; // another one was asked for, or a file was opened meanwhile
        if (bytes is null) { SetStatusMessage(Loc.T("Git.LogFileMissing", commit.PathAtCommit, commit.ShortHash)); return; }
        var file = _files.FindByPath(fullPath);
        var version = new OldVersion(root, commit, fullPath);
        if (_files.Documents.FirstOrDefault(d => d.Version == version) is { } shown)
        {
            if (ReferenceEquals(shown, _active)) CloseDiff();
            Activate(shown);
            return;
        }
        var loaded = TextFile.Decode(bytes, file is null || file.Encoding.IsUnicode ? null : file.Encoding);
        var doc = new EditorDocument(new TextDocument(loaded.Text), version)
        {
            Encoding = loaded.Encoding,
            Eol = loaded.Eol.Dominant(file?.Eol ?? EolConverter.PlatformDefault),
            Confidential = file?.Confidential == true,
        };
        doc.PropertyChanged += OnDocumentPropertyChanged;
        var beside = file ?? _active ?? _documentBeforeDiff;
        _files.Add(doc);
        Activate(doc);
        if (beside is { IsClosed: false }) PlaceTabAfter(beside, doc); // closing it goes back there
    }

    private async Task CompareVersionWithCurrentAsync(OldVersion version)
    {
        // Not shown first: the comparison follows, and the file alone was seen for a moment.
        if (await OpenFileAsync(version.FullPath, activate: false) is { } doc) await CompareCommitWithCurrentAsync(doc, version.Root, version.Commit);
    }

    /// <summary>An old version is not changed (its line endings and encoding have commands of their own): says why.</summary>
    private bool RefusedInOldVersion()
    {
        if (_active?.Version is null) return false;
        SetStatusMessage(Loc.T("Pane.ReadOnly"));
        return true;
    }

    /// <summary>"Save as" of an old version writes a copy and opens it as a file; the version itself has no file.</summary>
    internal async Task<bool> SaveVersionAsAsync(EditorDocument doc, string path)
    {
        if (_files.FindByPath(path) is not null)
        {
            await Dialogs.Info(this, Loc.T("Menu.File.SaveAs"), Loc.T("Panel.FileAlreadyOpen"));
            return false;
        }
        try { await TextFile.SaveAsync(path, doc.Document.Text, doc.Encoding); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or UnencodableCharactersException)
        {
            await Dialogs.Info(this, AppInfo.Name, Loc.T("Error.Save", path, SaveErrorText(ex)));
            return false;
        }
        return await OpenFileByUserAsync(path) is not null;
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
        if (await OpenFileAsync(full, activate: false) is not { } doc) return;
        await CompareCommitWithCurrentAsync(doc, root, commit with { PathAtCommit = file.Path });
        BringToFront();
    }
}
