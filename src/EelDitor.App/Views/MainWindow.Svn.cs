using System.Diagnostics;
using Avalonia.Controls;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Diff;
using EelDitor.Core.Git;
using EelDitor.Core.Svn;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

/// <summary>
/// Subversion in the Git tab and the menus. What looks the same for both systems is asked for here by the kind of the
/// repository (<see cref="RevisionAsync"/>, <see cref="ShowLog"/>); commit, update and checkout are svn's own.
/// </summary>
public partial class MainWindow
{
    private SvnLogWindow? _svnLog;

    /// <summary>Why a working copy's status could not be read, as svn says it.</summary>
    private readonly Dictionary<string, string> _svnErrors = new(RepositoryComparer);

    internal SvnLogWindow? SvnLog => _svnLog;

    private void SetupSvn(GitPanel panel)
    {
        panel.CheckoutRequested += () => SvnCheckoutAsync().Watch();
        panel.ResolveRequested += rows => SvnOnFilesAsync(rows, SvnService.ResolveAsync).Watch();
    }

    /// <summary>A file as it is in a revision; for svn, git's "HEAD" and index are the copy last updated ("BASE").</summary>
    private static Task<byte[]?> RevisionAsync(string root, string revision, string path) => Repositories.IsSvn(root)
        ? SvnService.ShowAsync(root, revision is "HEAD" or ":" ? "BASE" : revision, path)
        : GitService.ShowAsync(root, revision, path);

    /// <summary>What <see cref="RevisionAsync"/> reads for "HEAD", as it is called in this repository.</summary>
    private static string HeadName(string root) => Repositories.IsSvn(root) ? "BASE" : "HEAD";

    private async Task<GitStatus?> ReadStatusAsync(string root)
    {
        if (!Repositories.IsSvn(root)) return await GitService.StatusAsync(root);
        var (status, error) = await SvnService.StatusAsync(root);
        if (error is { Length: > 0 }) _svnErrors[root] = error;
        else _svnErrors.Remove(root);
        return status;
    }

    // ---------------------------------------------------------------- the server's password

    /// <summary>
    /// Runs a command that talks to the server; when it wants a password, asks for it and tries again. Svn remembers it, in
    /// the same place as TortoiseSVN: who is signed in there is not asked.
    /// </summary>
    internal async Task<T> WithSvnLoginAsync<T>(Window owner, Func<SvnLogin?, Task<T>> run, Func<T, GitService.Result> resultOf)
    {
        var answer = await run(null);
        string user = "";
        while (SvnService.NeedsLogin(resultOf(answer)))
        {
            var name = new TextBox { Name = "SvnUser", Text = user, Width = 320 };
            var password = new TextBox { Name = "SvnPassword", PasswordChar = '•', Width = 320 };
            if (!await Dialogs.Form(owner, "svn", Loc.T("Svn.SignIn"), user.Length > 0 ? password : name,
                    new TextBlock { Text = Loc.T(user.Length > 0 ? "Svn.SignInAgain" : "Svn.SignInAsk") },
                    new TextBlock { Text = Loc.T("Svn.User") }, name, new TextBlock { Text = Loc.T("Svn.Password") }, password)) break;
            user = name.Text?.Trim() ?? "";
            answer = await run(new SvnLogin(user, password.Text ?? ""));
        }
        return answer;
    }

    private Task<GitService.Result> WithSvnLoginAsync(Func<SvnLogin?, Task<GitService.Result>> run) => WithSvnLoginAsync(this, run, r => r);

    // ---------------------------------------------------------------- the panel's commands

    private async Task SvnOnFilesAsync(IReadOnlyList<GitRow> rows, Func<string, IReadOnlyList<string>, Task<GitService.Result>> command)
    {
        if (rows.Count == 0 || _gitPanel?.Root is not { } root) return;
        await command(root, rows.Select(r => r.Entry.RelativePath).ToList()); // a failure opens the console
        await RefreshGitAsync(root);
    }

    private async Task SvnCommitAsync(string root, string message)
    {
        if (_gitPanel is not { } panel) return;
        var chosen = panel.Chosen;
        // Only the files that go: another one's unsaved text has nothing to do with this commit.
        if (chosen.Any(e => _files.FindByPath(e.FullPath) is { IsDirty: true })
            && await Dialogs.Ask(this, "svn commit", Loc.T("Git.UnsavedBeforeCommit"), Loc.T("Git.Commit"), Loc.T("Button.Cancel")) != 0) return;
        panel.SetInfo(root, Loc.T("Git.Committing"));
        ShowGitConsole();
        var r = await WithSvnLoginAsync(login => SvnService.CommitAsync(root, message, chosen, login));
        if (r.ExitCode == 0)
        {
            panel.ClearCommitMessage(root, message);
            panel.ForgetChoice(chosen);
            panel.SetInfo(root, Loc.T("Git.Committed", "r" + SvnService.CommittedRevision(r)));
            await RefreshHeadDiffAsync(root);
        }
        else panel.SetInfo(root, Loc.T("Git.Failed"));
        await RefreshGitAsync(root);
        if (SvnService.IsOutOfDate(r)
            && await Dialogs.Ask(this, "svn commit", Loc.T("Svn.OutOfDate"), "Update", Loc.T("Button.Cancel")) == 0)
            await SvnUpdateAsync(root);
    }

    private async Task SvnUpdateAsync(string root)
    {
        if (_pulling) return;
        _pulling = true;
        try
        {
            if (HasUnsavedIn(root)
                && await Dialogs.Ask(this, "svn update", Loc.T("Git.UnsavedBeforeCommand", "update"), "Update", Loc.T("Button.Cancel")) != 0) return;
            _gitPanel?.SetInfo(root, Loc.T("Svn.Updating"));
            ShowGitConsole();
            var r = await WithSvnLoginAsync(login => SvnService.UpdateAsync(root, login));
            await AfterFilesChangedByGitAsync(root);
            bool conflicts = _gitStatus.GetValueOrDefault(root)?.Entries.Any(e => e.IsConflict) == true;
            _gitPanel?.SetInfo(root, Loc.T(r.ExitCode != 0 ? "Git.Failed" : conflicts ? "Git.PullConflicts" : "Svn.Updated"));
            if (conflicts) await Dialogs.Info(this, "svn update", Loc.T("Svn.Conflicts"));
        }
        finally { _pulling = false; }
    }

    /// <summary>
    /// Commands without a button. Switching, merging and branches (folders on the server) work another way than git's: they are
    /// left to TortoiseSVN where it is installed.
    /// </summary>
    internal MenuFlyout BuildSvnMoreMenu(string root)
    {
        var menu = new MenuFlyout();
        var cleanup = GitMenuItem("Cleanup", async () => { ShowGitConsole(); await SvnService.CleanupAsync(root); await RefreshGitAsync(root); });
        ToolTip.SetTip(cleanup, Loc.T("Svn.CleanupTip"));
        menu.Items.Add(cleanup);
        if (SvnService.TortoisePath is { } tortoise)
        {
            menu.Items.Add(new Separator());
            foreach (var (command, name) in new[] { ("switch", "Switch…"), ("merge", "Merge…"), ("copy", "Branch / tag…") })
                menu.Items.Add(GitMenuItem($"{name} (TortoiseSVN)", async () =>
                {
                    try
                    {
                        using var p = Process.Start(new ProcessStartInfo(tortoise, ["/command:" + command, "/path:" + root]));
                        if (p is not null) await p.WaitForExitAsync();
                    }
                    catch (System.ComponentModel.Win32Exception ex) { SetStatusMessage(ex.Message); }
                    await AfterFilesChangedByGitAsync(root);
                }));
        }
        return menu;
    }

    // ---------------------------------------------------------------- checkout

    /// <summary>File → Checkout from SVN, also in the list of repositories; the new folder opens in a window of its own, as a clone does.</summary>
    private async Task SvnCheckoutAsync()
    {
        if (!SvnService.IsAvailable) { await Dialogs.Info(this, AppInfo.Name, Loc.T("Svn.NotAvailable")); return; }
        if (_cloning is not null) { ShowGitConsole(); return; }
        string address = "", name = "", folder = Directory.Exists(_settings.CloneDirectory) ? _settings.CloneDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        while (true)
        {
            var addressBox = new TextBox { Name = "CheckoutAddress", Text = address, Width = 460, Watermark = "https://…/trunk" };
            var folderBox = new TextBox { Name = "CheckoutFolder", Text = folder };
            string automatic = SvnService.CheckoutName(address) ?? "";
            var nameBox = new TextBox { Name = "CheckoutName", Text = name.Length > 0 ? name : automatic, Width = 460 };
            addressBox.TextChanged += (_, _) =>
            {
                string now = SvnService.CheckoutName(addressBox.Text ?? "") ?? "";
                if (string.IsNullOrWhiteSpace(nameBox.Text) || nameBox.Text == automatic) nameBox.Text = now;
                automatic = now;
            };
            if (!await Dialogs.Form(this, "svn checkout", "Checkout", addressBox,
                    new TextBlock { Text = Loc.T("Svn.CheckoutAddress"), TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 460 }, addressBox,
                    new TextBlock { Text = Loc.T("Git.CloneFolder") }, FolderRow(folderBox, Loc.T("Git.CloneFolder")),
                    new TextBlock { Text = Loc.T("Git.CloneName") }, nameBox)) return;
            (address, folder, name) = ((addressBox.Text ?? "").Trim(), (folderBox.Text ?? "").Trim(), (nameBox.Text ?? "").Trim());
            if (!SvnService.IsAddress(address) || !Path.IsPathFullyQualified(folder)) continue;
            if (!GitService.IsFolderName(name)) { await Dialogs.Info(this, "svn checkout", Loc.T("Git.CloneBadName", name)); continue; }
            string target = Path.Combine(folder, name);
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any() || File.Exists(target))
            {
                await Dialogs.Info(this, "svn checkout", Loc.T("Git.CloneExists", target));
                continue;
            }
            _cloning = target;
            try
            {
                SetStatusMessage(Loc.T("Svn.CheckingOut", address));
                ShowGitConsole();
                var r = await WithSvnLoginAsync(login => SvnService.CheckoutAsync(address, target, login));
                if (r.ExitCode != 0) { SetStatusMessage(Loc.T("Git.Failed")); return; }
                _settings.CloneDirectory = folder;
                SettingsStore.Save(_settings);
                _clonedRoots.Add(target);
                SetStatusMessage(Loc.T("Svn.CheckedOut", target));
                UpdateGitPanel();
                StartSolutionWindow(target);
            }
            finally { _cloning = null; }
            return;
        }
    }

    // ---------------------------------------------------------------- history and blame

    /// <summary>The log of the repository, git's or svn's: whole, or of one file or folder.</summary>
    private void ShowLog(string root, string? path = null)
    {
        if (Repositories.IsSvn(root)) { ShowSvnLog(root, path ?? ""); return; }
        // The log of the whole repository, also in a window narrowed to a file before.
        var log = ShowGitLog(root, path);
        if (path is null && log.Query.Path is not null) log.ShowPathAsync(null).Watch();
    }

    /// <summary>The log narrowed to a file, at a commit of it.</summary>
    private async Task ShowLogAtAsync(string root, string path, GitCommit? commit)
    {
        if (Repositories.IsSvn(root))
        {
            var svn = ShowSvnLog(root, path);
            if (commit is not null) await svn.SelectAsync(long.Parse(commit.Hash.TrimStart('r')));
            return;
        }
        var log = ShowGitLog(root, path);
        await log.ShowPathAsync(path);
        if (commit is not null) await log.SelectCommitAsync(commit.Hash);
    }

    /// <param name="path">A file or folder, "" for the whole working copy; null leaves what an open window shows.</param>
    internal SvnLogWindow ShowSvnLog(string root, string? path = null)
    {
        if (_svnLog is { } open && RepositoryComparer.Equals(open.Root, root))
        {
            if (path is not null) open.ShowPathAsync(path).Watch();
            open.Activate();
            return open;
        }
        _svnLog?.Close();
        var window = _svnLog = new SvnLogWindow(root, this, path);
        window.Closed += (_, _) => { if (ReferenceEquals(_svnLog, window)) _svnLog = null; };
        window.Show(this);
        return window;
    }

    /// <summary>What a revision changed in a file, as a read-only comparison.</summary>
    internal async Task ShowSvnChangeAsync(string root, SvnRevision revision, SvnChange change)
    {
        if (change.IsDirectory || _gitStatus.GetValueOrDefault(root)?.RepositoryUrl is not { Length: > 0 } url) return;
        using var busy = Busy();
        int request = ++_gitShowRequest;
        string oldPath = change.CopiedFrom ?? change.Path;
        long before = change.CopiedFrom is null ? revision.Number - 1 : change.CopiedRevision;
        byte[] left = change.Action == 'A' && change.CopiedFrom is null ? [] : await SvnService.ShowUrlAsync(root, url, oldPath, before) ?? [];
        byte[] right = change.Action == 'D' ? [] : await SvnService.ShowUrlAsync(root, url, change.Path, revision.Number) ?? [];
        if (request != _gitShowRequest) return;
        SetActiveDocumentAside();
        OpenDiff($"r{before}: {oldPath}", DecodeRevision(left), $"r{revision.Number}: {revision.Subject}",
            new TextDocument(DecodeRevision(right)), rightEditable: false, Path.Combine(root, Path.GetFileName(change.Path)));
        BringToFront();
    }

    /// <summary>The commits of a file for the history panel. Without <paramref name="ask"/> svn's login is not asked for.</summary>
    private async Task<IReadOnlyList<GitCommit>> FileHistoryAsync(string root, string path, bool ask = true)
    {
        if (!Repositories.IsSvn(root)) return await GitService.LogAsync(root, path);
        var (revisions, result) = ask
            ? await WithSvnLoginAsync(this, login => SvnService.LogAsync(root, path, 500, login: login), x => x.Result)
            : await SvnService.LogAsync(root, path, 500);
        if (result.ExitCode != 0) SetStatusMessage(result.Error.Trim());
        return revisions.Select(r => new GitCommit("r" + r.Number, r.Author, r.Date, r.Subject, path)).ToList();
    }

    private static async Task<string?> ParentRevisionAsync(string root, string revision) => Repositories.IsSvn(root)
        ? long.Parse(revision.TrimStart('r')) is > 1 and var number ? "r" + (number - 1) : null
        : await GitService.ParentAsync(root, revision);

    /// <summary>
    /// Svn's blame of the file as it is on disk, asked from the server once per saved version, laid onto the text in the
    /// editor: the lines edited since are not committed.
    /// </summary>
    private (string Path, DateTime Written, long Revision, string Text, IReadOnlyList<BlameLine> Lines)? _svnBlame;

    private async Task<IReadOnlyList<BlameLine>?> SvnBlameAsync(string root, EditorDocument doc)
    {
        string path = doc.FilePath!, text = doc.Document.Text;
        if (!File.Exists(path)) return null;
        var written = File.GetLastWriteTimeUtc(path);
        long revision = _gitStatus.GetValueOrDefault(root)?.Entries.Any(e => RepositoryComparer.Equals(e.FullPath, path)) == true ? 1 : 0;
        if (_svnBlame is not { } known || known.Path != path || known.Written != written || known.Revision != revision)
        {
            string onDisk = DecodeFor(doc, await File.ReadAllBytesAsync(path));
            if (await SvnService.BlameAsync(root, GitService.RelativePath(root, path)) is not { } lines) return null;
            _svnBlame = known = (path, written, revision, onDisk, lines);
        }
        return await Task.Run(() =>
        {
            var diff = LineDiff.Compute(known.Text, text);
            return (IReadOnlyList<BlameLine>)Enumerable.Range(0, diff.NewLineCount).Select(i =>
                diff.BlockAt(i, fromNew: true) is null && diff.MapNewToOld(i) is var old && old < known.Lines.Count
                    ? known.Lines[old] with { Line = i + 1 } : new BlameLine(i + 1, "0", "", default, "")).ToList();
        });
    }

    // ---------------------------------------------------------------- file context menu: SVN ›

    private MenuItem BuildSvnMenu(EditorDocument doc, string root)
    {
        var menu = new MenuItem { Header = "SVN" };
        string path = doc.FilePath!, relative = GitService.RelativePath(root, path);
        bool untracked = doc.GitStatus == "?";
        void Add(string key, Func<Task> action, bool enabled = true)
        {
            var item = new MenuItem { Header = Loc.T(key), IsEnabled = enabled };
            item.Click += async (_, _) => { await action(); await RefreshGitAsync(root); };
            menu.Items.Add(item);
        }
        Add("Svn.History", () => ShowHistoryAsync(doc), !untracked);
        Add("Svn.WithBase", () => CompareWithHeadAsync(doc), !untracked);
        AddLogAndBlame(menu, doc, root, !untracked);
        menu.Items.Add(new Separator());
        Add("Svn.Add", () => SvnService.AddAsync(root, [relative]), untracked);
        Add("Git.Revert", async () =>
        {
            if (doc.IsDirty && await Dialogs.Ask(this, "svn", Loc.T("Git.RevertDiscardsEditor"), Loc.T("Git.Revert"), Loc.T("Button.Cancel")) != 0) return;
            if (await Dialogs.Ask(this, "svn", Loc.T("Git.ConfirmDiscard", relative), Loc.T("Git.Revert"), Loc.T("Button.Cancel")) != 0) return;
            await SvnService.RevertAsync(root, [relative]);
            await ReloadAsync(doc, doc.Encoding);
        }, doc.GitStatus is not "" and not "?");
        Add("Svn.MarkResolved", () => MarkResolvedAsync(doc), doc.GitConflict);
        menu.Items.Add(new Separator());
        var show = new MenuItem { Header = Loc.T("Git.ShowPanel") };
        show.Click += (_, _) => { Activate(doc); SideTabs.SelectedItem = GitTab; };
        menu.Items.Add(show);
        return menu;
    }
}
