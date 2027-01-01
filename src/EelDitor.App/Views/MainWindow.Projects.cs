using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Files;

namespace EelDitor.App.Views;

/// <summary>Folders dropped onto the window, and the window of a Visual Studio solution or project.</summary>
public partial class MainWindow
{
    // ---------------------------------------------------------------- the window of a solution or project

    /// <summary>The solution or project this window was started on (<c>--solution=path</c>), or null.</summary>
    private string? _solutionPath;

    private SolutionPanel? _solutionPanel;

    internal SolutionPanel? SolutionPanel => _solutionPanel;

    internal string? SolutionPath => _solutionPath;

    /// <summary>What the tree in place of the open files shows: the solution, project or folder, or a git window's repository.</summary>
    private string? _treePath;

    /// <summary>The tab that lists the files: the tree in the window of a solution, a folder or a repository, the open files otherwise.</summary>
    private TabItem FilesListTab => _solutionPanel is null && _comparePanel is null ? FilesTab : SolutionTab;

    /// <summary>The solution or project of a start's arguments (<c>--solution=path</c>), or null.</summary>
    internal static string? RequestedSolution(IEnumerable<string> args)
    {
        string? arg = args.LastOrDefault(a => a.StartsWith(SingleInstance.SolutionArgumentPrefix, StringComparison.Ordinal));
        if (arg is null || arg.Length == SingleInstance.SolutionArgumentPrefix.Length) return null;
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(arg[SingleInstance.SolutionArgumentPrefix.Length..].Trim('"'))); }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// A window of its own for a solution or project (Visual Studio's Solution Explorer, without building): the
    /// solution's tree in place of the open files, its own session of open files, and no files from other starts.
    /// </summary>
    private void SetupSolutionMode(string path)
    {
        _solutionPath = path;
        _sessionDirectory = Path.Combine(SettingsStore.Directory, "solutions",
            SingleInstance.StableHash(path.ToLowerInvariant()).ToString("X16"));
        ShowFilesTree(path);
        SideTabs.SelectedItem = SolutionTab;
    }

    /// <summary>
    /// The tree of a solution, project or folder in place of the open files; of a repository's folder in a git window (user's
    /// decision: its list of open files was empty at the start). Another path takes the place of the one shown.
    /// </summary>
    private void ShowFilesTree(string path)
    {
        if (_treePath == path) return;
        // The folder to search follows the tree, unless another was typed.
        if (_findWindow is { } find && _treePath is { } before && find.Directory == TreeFolder(before)) find.Directory = TreeFolder(path);
        _treePath = path;
        SolutionTab.Header = Loc.T(Directory.Exists(path) ? "Side.Folder" : SolutionReader.IsSolution(path) ? "Side.Solution" : "Side.Project");
        ToolTip.SetTip(SolutionTab, path);
        if (_solutionPanel is null) SetupTreePanel();
        LoadSolutionAsync().Watch();
    }

    private void SetupTreePanel()
    {
        var panel = _solutionPanel = new SolutionPanel();
        panel.OpenRequested += file => OpenFileByUserAsync(file).Watch();
        panel.CompareRequested += folder => CompareFoldersDialogAsync(folder).Watch();
        SolutionHost.Child = panel;
        SolutionTab.IsVisible = true;
        FilesTab.IsVisible = false;
        HashSet<string> known = new(FolderFiles.PathComparer);
        void Mark()
        {
            var open = _files.Documents.Select(d => d.FilePath).OfType<string>().ToHashSet(FolderFiles.PathComparer);
            panel.SetOpenFiles(open, _active?.FilePath);
            // A file made or saved under a new name here, or deleted: the tree is read again.
            bool made = open.Any(p => !known.Contains(p) && !panel.Has(p)), gone = known.Any(p => !open.Contains(p) && panel.Has(p) && !File.Exists(p));
            known = open;
            if (made || gone) RefreshFilesTree(now: true);
        }
        _files.GroupsRebuilt += (_, _) => Mark();
        _files.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(OpenFilesModel.Active)) Mark(); };
    }

    /// <summary>The folder a tree is of: the folder itself, or the one of the solution or project.</summary>
    private static string TreeFolder(string path) => Directory.Exists(path) ? path : Path.GetDirectoryName(path) ?? path;

    private Task? _treeRead;
    private long _treeReadEnded, _treeReadTook;

    /// <summary>
    /// Reads the tree again when the window is activated (files made in Visual Studio, by git, in a console), or at once after a
    /// change made here. <b>Why:</b> it was read only at the start, and files made later never appeared (user's report). A tree that is slow to read
    /// is not read at every return to the window: at most a tenth of the time goes to it.
    /// </summary>
    private void RefreshFilesTree(bool now = false)
    {
        if (_solutionPanel?.Root is null) return;
        if (!now && (_treeRead is { IsCompleted: false } || Environment.TickCount64 - _treeReadEnded < 10 * _treeReadTook)) return;
        LoadSolutionAsync().Watch();
    }

    /// <summary>Reads the tree, one reading at a time; one asked for during another starts after it, so it sees what is there now.</summary>
    internal async Task LoadSolutionAsync()
    {
        while (_treeRead is { IsCompleted: false } running) await running;
        long began = Environment.TickCount64;
        await (_treeRead = ReadTreeAsync());
        _treeReadEnded = Environment.TickCount64;
        _treeReadTook = _treeReadEnded - began;
    }

    private async Task ReadTreeAsync()
    {
        if (_treePath is not { } path || _solutionPanel is not { } panel) return;
        panel.ShowLoading(Path.GetFileName(path));
        try
        {
            if (Directory.Exists(path))
            {
                var files = await FolderFiles.ListAsync(path, limit: MaxTreeFiles + 1);
                var tree = await Task.Run(() => SolutionReader.Folder(path, files.Take(MaxTreeFiles)));
                if (_treePath != path) return; // another repository was chosen meanwhile
                panel.Show(tree);
                if (files.Count == 0) panel.ShowMessage(Loc.T("Folder.Empty", Path.GetFileName(path)));
                if (files.Count > MaxTreeFiles) panel.ShowMessage(Loc.T("Folder.TreeCut", MaxTreeFiles.ToString("N0")));
            }
            else panel.Show(await Task.Run(() => SolutionReader.Read(path)));
            panel.SetOpenFiles(_files.Documents.Select(d => d.FilePath).OfType<string>(), _active?.FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            panel.ShowMessage(Loc.T("Solution.Failed", path, ex.Message));
        }
    }

    /// <summary>A folder's tree has at most this many files (a whole drive chosen by mistake), and says so.</summary>
    internal const int MaxTreeFiles = 20_000;

    /// <summary>Starts a window on a solution, project or folder (a process of its own; tests replace it).</summary>
    internal static Action<string> StartSolutionWindow { get; set; } = path =>
    {
        if (Environment.ProcessPath is not { } exe) return;
        Process.Start(new ProcessStartInfo(exe) { ArgumentList = { SingleInstance.SolutionArgumentPrefix + path }, UseShellExecute = false });
    };

    /// <summary>File → Open folder: a window of its own with the folder's tree (user's decision), as for a solution.</summary>
    private async Task OpenFolderDialogAsync()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.T("Menu.File.OpenFolder"), AllowMultiple = false });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is { } path) StartSolutionWindow(path);
    }

    /// <summary>File → Open solution or project: in a new window of its own.</summary>
    private async Task OpenSolutionDialogAsync()
    {
        var result = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Menu.File.OpenSolution"),
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("Solution.Files")) { Patterns = ["*.sln", "*.slnx", "*.csproj", "*.vbproj", "*.fsproj", "*.vcxproj"] },
                FilePickerFileTypes.All,
            ],
        });
        if (result.FirstOrDefault()?.TryGetLocalPath() is { } path) StartSolutionWindow(path);
    }
}
