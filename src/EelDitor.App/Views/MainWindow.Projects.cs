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

    /// <summary>The tab that lists the files: the solution's in a solution window, the open files otherwise.</summary>
    private TabItem FilesListTab => _solutionPath is null ? FilesTab : SolutionTab;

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
        var panel = _solutionPanel = new SolutionPanel();
        panel.OpenRequested += file => OpenFileByUserAsync(file).Watch();
        SolutionHost.Child = panel;
        SolutionTab.Header = Loc.T(Directory.Exists(path) ? "Side.Folder" : SolutionReader.IsSolution(path) ? "Side.Solution" : "Side.Project");
        ToolTip.SetTip(SolutionTab, path);
        SolutionTab.IsVisible = true;
        FilesTab.IsVisible = false;
        SideTabs.SelectedItem = SolutionTab;
        void Mark() => panel.SetOpenFiles(_files.Documents.Select(d => d.FilePath).OfType<string>(), _active?.FilePath);
        _files.GroupsRebuilt += (_, _) => Mark();
        _files.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(OpenFilesModel.Active)) Mark(); };
        LoadSolutionAsync().Watch();
    }

    internal async Task LoadSolutionAsync()
    {
        if (_solutionPath is not { } path || _solutionPanel is not { } panel) return;
        panel.ShowLoading(Path.GetFileName(path));
        try
        {
            if (Directory.Exists(path))
            {
                var files = await FolderFiles.ListAsync(path, limit: MaxTreeFiles + 1);
                panel.Show(await Task.Run(() => SolutionReader.Folder(path, files.Take(MaxTreeFiles))));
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
