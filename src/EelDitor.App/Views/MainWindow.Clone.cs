using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using EelDitor.App.Services;
using EelDitor.Core.Git;
using EelDitor.Core.Svn;

namespace EelDitor.App.Views;

/// <summary>File → Clone repository, also the last item of the list of repositories in the Git tab.</summary>
public partial class MainWindow
{
    /// <summary>Repositories cloned or created from this window: in its list of repositories until it closes.</summary>
    private readonly List<string> _clonedRoots = [];

    /// <summary>The folder being cloned to; the git console shows the command.</summary>
    private string? _cloning;

    /// <summary>The repository of the folder (or solution) the window is for: in the Git tab before any file is open.</summary>
    private string? FolderRepository => _folderRepository ??= _solutionPath is { } path
        ? Repositories.FindRoot(Directory.Exists(path) ? Path.Combine(path, "x") : path) : null;

    private string? _folderRepository;

    private async Task CloneAsync()
    {
        if (!await GitService.AvailableAsync()) { await Dialogs.Info(this, AppInfo.Name, Loc.T("Git.NotAvailable")); return; }
        if (_cloning is not null) { ShowGitConsole(); return; }
        string? copied = null;
        try { copied = Clipboard is { } clipboard ? await clipboard.TryGetTextAsync() : null; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { } // the clipboard is another program's for a moment
        string address = copied is { Length: < 500 } && GitService.LooksLikeRepositoryAddress(copied) ? GitService.CloneAddress(copied) : "";
        string folder = Directory.Exists(_settings.CloneDirectory) ? _settings.CloneDirectory
            : (_gitPanel?.Root is { } known ? Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(known)) : null)
                ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string name = "";
        string? branch = null;
        bool submodules = true;
        while (true)
        {
            if (await AskWhatToCloneAsync(address, folder, name, branch, submodules) is not { } answer) return;
            (address, folder, name, branch, submodules) = answer;
            if (address.Length == 0 || !Path.IsPathFullyQualified(folder)) continue;
            if (!GitService.IsFolderName(name))
            {
                await Dialogs.Info(this, "git clone", Loc.T("Git.CloneBadName", name));
                continue;
            }
            string target = Path.Combine(folder, name);
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any() || File.Exists(target))
            {
                await Dialogs.Info(this, "git clone", Loc.T("Git.CloneExists", target));
                continue;
            }
            await CloneToAsync(address, target, branch, submodules);
            return;
        }
    }

    /// <param name="name">The name of the new folder; empty: the repository's.</param>
    private async Task<(string Address, string Folder, string Name, string? Branch, bool Submodules)?> AskWhatToCloneAsync(
        string address, string folder, string name, string? branch, bool submodules)
    {
        var addressBox = new TextBox { Name = "CloneAddress", Text = address, Width = 460, Watermark = "https://github.com/…/….git" };
        var folderBox = new TextBox { Name = "CloneFolder", Text = folder };
        var folderRow = FolderRow(folderBox, Loc.T("Git.CloneFolder"));
        // The repository's name until the user types another one.
        string automatic = GitService.CloneName(address) ?? "";
        var nameBox = new TextBox { Name = "CloneName", Text = name.Length > 0 ? name : automatic, Width = 460 };
        using var closed = new CancellationTokenSource();
        var branches = BranchPicker(() => GitService.CloneAddress(addressBox.Text ?? ""), () => folderBox.Text?.Trim(), branch, closed.Token);
        // Ticked each time, not remembered: a project seldom builds without them, and one left out by a forgotten choice is a riddle.
        var withSubmodules = new CheckBox { Name = "CloneSubmodules", Content = Loc.T("Git.CloneSubmodules"), IsChecked = submodules };
        ToolTip.SetTip(withSubmodules, Loc.T("Git.CloneSubmodulesTip"));
        // The folder git makes, before it makes it.
        var target = new TextBlock { FontSize = 12, Width = 460, TextWrapping = TextWrapping.Wrap }.Res(TextBlock.ForegroundProperty, "DimTextBrush");
        void ShowTarget() => target.Text = GitService.IsFolderName((nameBox.Text ?? "").Trim()) && !string.IsNullOrWhiteSpace(folderBox.Text)
            ? Loc.T("Git.CloneTarget", Path.Combine(folderBox.Text.Trim(), nameBox.Text!.Trim())) : " ";
        addressBox.TextChanged += (_, _) =>
        {
            string now = GitService.CloneName(addressBox.Text ?? "") ?? "";
            if (string.IsNullOrWhiteSpace(nameBox.Text) || nameBox.Text == automatic) nameBox.Text = now;
            automatic = now;
            ShowTarget();
        };
        nameBox.TextChanged += (_, _) => ShowTarget();
        addressBox.TextChanged += (_, _) => ForgetBranches(branches);
        folderBox.TextChanged += (_, _) => ShowTarget();
        ShowTarget();
        bool ok = await Dialogs.Form(this, "git clone", "Clone", addressBox,
            new TextBlock { Text = Loc.T("Git.CloneAddress") }, addressBox,
            new TextBlock { Text = Loc.T("Git.CloneBranch") }, branches,
            new TextBlock { Text = Loc.T("Git.CloneFolder") }, folderRow,
            new TextBlock { Text = Loc.T("Git.CloneName") }, nameBox, target, withSubmodules);
        closed.Cancel();
        return ok ? (GitService.CloneAddress(addressBox.Text ?? ""), (folderBox.Text ?? "").Trim(), (nameBox.Text ?? "").Trim(),
            branches.SelectedIndex > 0 ? branches.SelectedItem as string : null, withSubmodules.IsChecked == true) : null;
    }

    /// <summary>A folder's box with a "…" button that lets it be chosen.</summary>
    private static DockPanel FolderRow(TextBox folderBox, string title)
    {
        var browse = new Button { Content = "…", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center };
        ToolTip.SetTip(browse, Loc.T("Git.CloneBrowse"));
        browse.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(browse) is not { } dialog) return;
            var picked = await dialog.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { } path) folderBox.Text = path;
        };
        DockPanel.SetDock(browse, Dock.Right);
        return new DockPanel { Width = 460, Children = { browse, folderBox } };
    }

    /// <summary>Another address: the branches in the list are another repository's.</summary>
    private static void ForgetBranches(ComboBox list)
    {
        if (list.ItemCount == 1 && list.SelectedIndex == 0) return;
        list.ItemsSource = new List<object> { Loc.T("Git.CloneDefaultBranch") };
        list.SelectedIndex = 0;
    }

    /// <summary>
    /// The branch to check out: the first item is the server's default one. The others are asked from the server when the list
    /// is opened, not while the address is typed (each time a connection, and perhaps a question for a password).
    /// </summary>
    private static ComboBox BranchPicker(Func<string> address, Func<string?> folder, string? chosen, CancellationToken closed)
    {
        var list = new ComboBox { Name = "CloneBranch", Width = 460 };
        string? asked = null;   // the address whose branches are in the list, or are being read
        void Fill(string first, IEnumerable<object> others, string? selected)
        {
            var items = new List<object> { first };
            items.AddRange(others);
            list.ItemsSource = items;
            list.SelectedIndex = selected is null ? 0 : Math.Max(0, items.IndexOf(selected));
        }
        static ComboBoxItem Note(string text) => new() { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 }, IsEnabled = false };
        Fill(Loc.T("Git.CloneDefaultBranch"), chosen is null ? [] : [chosen], chosen);
        list.DropDownOpened += async (_, _) =>
        {
            string from = address();
            if (from.Length == 0 || from == asked && list.ItemCount > 1) return;
            asked = from;
            string? before = list.SelectedIndex > 0 ? list.SelectedItem as string : null;
            Fill(Loc.T("Git.CloneDefaultBranch"), before is null ? [Note(Loc.T("Git.CloneReading"))] : [before, Note(Loc.T("Git.CloneReading"))], before);
            try
            {
                var (branches, main, error) = await GitService.RemoteBranchesAsync(from, folder(), closed);
                if (address() != from) return; // another address meanwhile
                before = list.SelectedIndex > 0 ? list.SelectedItem as string : null;
                if (error is not null)
                {
                    asked = null; // opening the list again tries again
                    Fill(Loc.T("Git.CloneDefaultBranch"), [Note(error)], null);
                    return;
                }
                Fill(main is null ? Loc.T("Git.CloneDefaultBranch") : Loc.T("Git.CloneDefaultBranchNamed", main), branches.Where(b => b != main), before);
            }
            catch (OperationCanceledException) { } // the dialog was closed
        };
        return list;
    }

    /// <summary>Clones (the git console shows it) and opens the new folder in a window of its own, as "Open folder" does.</summary>
    private async Task CloneToAsync(string address, string target, string? branch, bool submodules)
    {
        _cloning = target;
        try
        {
            SetStatusMessage(Loc.T("Git.Cloning", address));
            ShowGitConsole();
            var r = await GitService.CloneAsync(address, target, branch);
            if (r.ExitCode != 0) { SetStatusMessage(Loc.T("Git.Failed")); return; } // the git console shows why
            _settings.CloneDirectory = Path.GetDirectoryName(target) ?? "";
            SettingsStore.Save(_settings);
            _clonedRoots.Add(target);
            // A command of its own, not "clone --recurse-submodules": when one cannot be read, the repository itself is there all the same.
            bool complete = true;
            if (submodules && GitService.HasSubmodules(target))
            {
                SetStatusMessage(Loc.T("Git.CloningSubmodules"));
                complete = (await GitService.UpdateSubmodulesAsync(target)).ExitCode == 0;
            }
            SetStatusMessage(Loc.T(complete ? "Git.Cloned" : "Git.ClonedNoSubmodules", target));
            UpdateGitPanel();
            StartSolutionWindow(target);
            // The new window covers the console and the status bar.
            if (!complete) await Dialogs.Info(this, "git submodule", Loc.T("Git.ClonedNoSubmodules", target));
        }
        finally { _cloning = null; }
    }
}
