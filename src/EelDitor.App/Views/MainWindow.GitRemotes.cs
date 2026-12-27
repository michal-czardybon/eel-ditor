using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using EelDitor.App.Services;
using EelDitor.Core.Git;

namespace EelDitor.App.Views;

/// <summary>A new repository, the addresses of its servers, rebase onto a branch, renaming a branch, sending a tag.</summary>
public partial class MainWindow
{
    // ---------------------------------------------------------------- git init

    /// <summary>File → Create git repository, also in the list of repositories: git init in a folder, then its files in the Git tab.</summary>
    private async Task InitRepositoryAsync()
    {
        if (!await GitService.AvailableAsync()) { await Dialogs.Info(this, AppInfo.Name, Loc.T("Git.NotAvailable")); return; }
        string folder = _solutionPath is { } path ? (Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? "")
            : _active?.FilePath is { } file ? Path.GetDirectoryName(file) ?? "" : "";
        while (true)
        {
            var box = new TextBox { Name = "InitFolder", Text = folder };
            if (!await Dialogs.Form(this, "git init", Loc.T("Git.LogCreate"), box,
                    new TextBlock { Text = Loc.T("Git.InitFolder") }, FolderRow(box, Loc.T("Git.InitFolder")))) return;
            folder = (box.Text ?? "").Trim().Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (GitService.FindRoot(Path.Combine(folder, "x")) is not { } around) break;
            if (RepositoryComparer.Equals(Path.TrimEndingDirectorySeparator(around), folder))
            {
                await Dialogs.Info(this, "git init", Loc.T("Git.InitExists", folder));
                ShowRepository(folder);
                return;
            }
            // A repository in a repository: the outer one no longer sees the files. Seldom meant.
            if (await Dialogs.Ask(this, "git init", Loc.T("Git.InitNested", around), Loc.T("Git.LogCreate"), Loc.T("Button.Cancel")) == 0) break;
        }
        _clonedRoots.Add(folder); // before the command: the console shows only this window's repositories
        ShowGitConsole();
        var r = await GitService.InitAsync(folder);
        if (r.ExitCode != 0) { _clonedRoots.Remove(folder); SetStatusMessage(Loc.T("Git.Failed")); return; }
        ShowRepository(folder);
        await RefreshGitAsync(folder); // the first status clears the line
        _gitPanel?.SetInfo(folder, Loc.T("Git.Initialized"));
    }

    /// <summary>Selects a repository in the Git tab (added to its list when none of the open files is in it).</summary>
    private void ShowRepository(string root)
    {
        if (!_clonedRoots.Contains(root, RepositoryComparer)) _clonedRoots.Add(root);
        _selectedGitRoot = root;
        ShowSideTab(GitTab);
        UpdateGitPanel(rescan: true);
    }

    // ---------------------------------------------------------------- remotes

    /// <summary>A command on the repository's settings: no file changes, so unsaved documents are not asked about.</summary>
    private async Task<bool> GitSettingAsync(string root, Func<Task<GitService.Result>> command, string done)
    {
        ShowGitConsole();
        var r = await command();
        _gitPanel?.SetInfo(root, r.ExitCode == 0 ? done : Loc.T("Git.Failed"));
        await RefreshGitAsync(root);
        return r.ExitCode == 0;
    }

    /// <summary>The "Remotes" submenu: each with its address and what can be done with it, and a new one.</summary>
    private MenuItem RemotesMenu(string root, IReadOnlyList<(string Name, string Address)> remotes)
    {
        var menu = new MenuItem { Header = Loc.T("Git.Remotes") };
        foreach (var (name, address) in remotes)
        {
            var item = new MenuItem { Header = new TextBlock { Text = $"{name}  {GitService.WithoutPassword(address)}" } };
            item.Items.Add(GitMenuItem(Loc.T("Git.RemoteFetch"), () => GitSettingAsync(root, () => GitService.FetchRemoteAsync(root, name), Loc.T("Git.Fetched"))));
            item.Items.Add(GitMenuItem(Loc.T("Git.RemoteChange"), async () =>
            {
                string? changed = (await Dialogs.Input(this, "git remote set-url " + name, Loc.T("Git.RemoteAddress"), address))?.Trim();
                if (!string.IsNullOrEmpty(changed) && changed != address)
                    await GitSettingAsync(root, () => GitService.SetRemoteAddressAsync(root, name, changed), Loc.T("Git.RemoteSaved", name));
            }));
            item.Items.Add(GitMenuItem(Loc.T("Git.RemoteRemove"), async () =>
            {
                if (await Dialogs.Ask(this, "git remote remove", Loc.T("Git.RemoteRemoveAsk", name), Loc.T("Git.Delete"), Loc.T("Button.Cancel")) == 0)
                    await GitSettingAsync(root, () => GitService.RemoveRemoteAsync(root, name), Loc.T("Git.RemoteRemoved", name));
            }));
            menu.Items.Add(item);
        }
        if (remotes.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(GitMenuItem(Loc.T("Git.RemoteAdd"), () => AddRemoteAsync(root, remotes.Any(r => r.Name == "origin") ? "" : "origin", null)));
        return menu;
    }

    /// <summary>Asks for a remote's name and address and adds it; its name, or null when it was not added.</summary>
    private async Task<string?> AddRemoteAsync(string root, string name, string? why)
    {
        var nameBox = new TextBox { Name = "RemoteName", Text = name, Width = 460 };
        var addressBox = new TextBox { Name = "RemoteAddress", Width = 460, Watermark = "https://github.com/…/….git" };
        var rows = new List<Control>();
        if (why is not null) rows.Add(new TextBlock { Text = why, TextWrapping = TextWrapping.Wrap, MaxWidth = 460 });
        rows.AddRange([new TextBlock { Text = Loc.T("Git.RemoteName") }, nameBox, new TextBlock { Text = Loc.T("Git.RemoteAddress") }, addressBox]);
        if (!await Dialogs.Form(this, "git remote add", Loc.T("Git.RemoteAddButton"), name.Length > 0 ? addressBox : nameBox, [.. rows])) return null;
        name = (nameBox.Text ?? "").Trim();
        string address = GitService.CloneAddress(addressBox.Text ?? "");
        if (name.Length == 0 || address.Length == 0) return null;
        return await GitSettingAsync(root, () => GitService.AddRemoteAsync(root, name, address), Loc.T("Git.RemoteSaved", name)) ? name : null;
    }

    /// <summary>Sends one tag (the repository log's menu): a push of commits does not take tags along.</summary>
    internal async Task PushTagAsync(string root, string remote, string tag)
    {
        ShowGitConsole();
        var r = await GitService.PushTagAsync(root, remote, tag);
        _gitPanel?.SetInfo(root, Loc.T(r.ExitCode == 0 ? "Git.Pushed" : "Git.Failed"));
    }

    // ---------------------------------------------------------------- rebase, rename, continue

    /// <summary>
    /// Rebase of the current branch onto another. The question says which commits are made again, and warns when some
    /// are on the server: they will differ from what others have.
    /// </summary>
    private async Task RebaseBranchAsync(string root, string onto, string current)
    {
        var status = await GitService.StatusAsync(root);
        if (status is null || await GitService.RebasePlanAsync(root, onto) is not { } plan) { _gitPanel?.SetInfo(root, Loc.T("Git.Failed")); return; }
        if (plan.Missing == 0) { await Dialogs.Info(this, "git rebase", Loc.T("Git.RebaseNothing", current, onto)); return; }
        bool autostash = status.Entries.Any(e => !e.IsUntracked);
        var question = new List<string>
        {
            plan.Own == 0 ? Loc.T("Git.RebaseForward", current, onto)
                : Loc.T("Git.RebaseAsk", current, onto, FileList(await GitService.SubjectsAsync(root, onto + "..HEAD")) + (plan.Own > 10 ? Environment.NewLine + "…" : "")),
        };
        if (plan.Pushed > 0) question.Add(Loc.T("Git.RebasePushed", plan.Pushed));
        if (autostash) question.Add(Loc.T("Git.PullAutostash"));
        if (HasUnsavedIn(root)) question.Add(Loc.T("Git.UnsavedBeforeCommand", "rebase"));
        if (await Dialogs.Ask(this, "git rebase", string.Join(Environment.NewLine + Environment.NewLine, question),
                "Rebase", Loc.T("Button.Cancel")) != 0) return;
        string? before = await GitService.ResolveCommitAsync(root, "HEAD");
        ShowGitConsole();
        var result = await GitService.RebaseAsync(root, onto, autostash);
        if (!await FinishIntegrationAsync(root, "git rebase", result)) return;
        _gitPanel?.SetInfo(root, Loc.T("Git.Rebased"));
        await OfferSubmoduleUpdateAsync(root, before);
    }

    /// <summary>
    /// Renames a local branch. When it tracks the branch of its old name, it stops: git refuses to push to a branch of another name, and the
    /// next Push then offers to create the new one. The old one on the server stays (others may use it).
    /// </summary>
    private async Task RenameBranchAsync(string root, string branch)
    {
        bool tracked = await GitService.UpstreamNameAsync(root, branch) == branch;
        string prompt = Loc.T("Git.RenameBranchPrompt", branch) + (tracked ? "\n\n" + Loc.T("Git.RenameBranchTracked") : "");
        string? name = (await Dialogs.Input(this, "git branch -m", prompt, branch))?.Trim();
        if (string.IsNullOrEmpty(name) || name == branch) return;
        await GitSettingAsync(root, async () =>
        {
            var r = await GitService.RenameBranchAsync(root, branch, name);
            return r.ExitCode == 0 && tracked ? await GitService.UnsetUpstreamAsync(root, name) : r;
        }, Loc.T("Git.BranchRenamed", name));
    }

    /// <summary>Continue, skip or abort of a stopped operation (the "…" menu), and what came of it.</summary>
    private async Task GoOnAsync(string root, GitOperation operation, Func<string, GitOperation, Task<GitService.Result>> command)
    {
        ShowGitConsole();
        bool ok = await RunRepositoryCommandAsync(this, root, GitService.CommandOf(operation), () => command(root, operation));
        _gitPanel?.SetInfo(root, GitService.OperationInProgress(root) != GitOperation.None ? Loc.T("Git.PullConflicts")
            : ok ? Loc.T("Git.OperationDone", GitService.CommandOf(operation)) : Loc.T("Git.Failed"));
    }

    /// <summary>
    /// A revert or cherry-pick of the repository log. One that stops on a conflict offers what a pull does: resolve it (then
    /// Continue in the "…" menu) or abort.
    /// </summary>
    internal async Task RunSequenceAsync(Window owner, string root, string name, Func<Task<GitService.Result>> command)
    {
        // Another one waits: git refuses, and "Abort" after that would abort the earlier one.
        if (GitService.OperationInProgress(root) != GitOperation.None) { await Dialogs.Info(owner, "git " + name, Loc.T("Git.PullInProgress")); return; }
        if (HasUnsavedIn(root) && await Dialogs.Ask(owner, "git " + name, Loc.T("Git.UnsavedBeforeCommand", name), name, Loc.T("Button.Cancel")) != 0) return;
        var result = await command();
        if (await FinishIntegrationAsync(root, "git " + name, result, owner)) _gitPanel?.SetInfo(root, Loc.T("Git.OperationDone", name));
    }
}
