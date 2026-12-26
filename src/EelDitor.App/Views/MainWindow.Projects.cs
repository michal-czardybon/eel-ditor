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
    // ---------------------------------------------------------------- a dropped folder

    /// <summary>More files than this in a dropped folder are not opened (a drive, a home folder dropped by mistake).</summary>
    internal const int MaxFolderFiles = 2000;

    /// <summary>More files than this are opened only after a question.</summary>
    internal const int ManyFolderFiles = 100;

    /// <summary>
    /// The files of a folder with its subfolders (in a git repository the ones git does not ignore): text files are
    /// opened; binary files only when the user says so (as bytes), otherwise skipped.
    /// </summary>
    internal async Task OpenFolderAsync(string folder)
    {
        folder = Path.GetFullPath(folder);
        string name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) is { Length: > 0 } n ? n : folder;
        SetStatusMessage(Loc.T("Folder.Reading", name));
        var all = await FolderFiles.ListAsync(folder);
        if (all.Count > MaxFolderFiles)
        {
            await Dialogs.Info(this, name, Loc.T("Folder.TooMany", name, MaxFolderFiles));
            return;
        }
        var binary = (await Task.Run(() => all.Where(FolderFiles.IsBinary).ToList())).ToHashSet(FolderFiles.PathComparer);
        var text = all.Where(f => !binary.Contains(f)).ToList();
        if (all.Count == 0)
        {
            SetStatusMessage(Loc.T("Folder.Empty", name));
            return;
        }
        var open = text;
        if (binary.Count > 0)
        {
            string[] buttons = [Loc.T("Folder.SkipBinary"), Loc.T("Folder.OpenBinary"), Loc.T("Button.Cancel")];
            int choice = await Dialogs.Ask(this, name, Loc.T("Folder.BinaryAsk", text.Count, binary.Count, FileList(binary.Select(f => Path.GetRelativePath(folder, f)).Order().ToList())), buttons);
            if (choice is < 0 or 2) return;
            if (choice == 1) open = all.ToList();
        }
        else if (open.Count > ManyFolderFiles
            && await Dialogs.Ask(this, name, Loc.T("Folder.ManyAsk", open.Count, name), Loc.T("Folder.Open"), Loc.T("Button.Cancel")) != 0)
            return;
        if (open.Count == 0)
        {
            SetStatusMessage(Loc.T("Folder.NothingOpened", name));
            return;
        }
        ++_gitShowRequest;
        EditorDocument? first = null;
        int opened = 0;
        foreach (var path in open)
        {
            if (await OpenFileAsync(path, activate: false) is not { } doc) continue;
            doc.Temporary = false;
            first ??= doc;
            opened++;
        }
        if (first is { IsClosed: false })
        {
            CloseDiff();
            Activate(first);
        }
        SetStatusMessage(Loc.T("Folder.Opened", opened, name));
    }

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
        try { return Path.GetFullPath(arg[SingleInstance.SolutionArgumentPrefix.Length..].Trim('"')); }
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
        panel.OpenRequested += file => _ = OpenFileByUserAsync(file);
        SolutionHost.Child = panel;
        SolutionTab.Header = Loc.T(SolutionReader.IsSolution(path) ? "Side.Solution" : "Side.Project");
        ToolTip.SetTip(SolutionTab, path);
        SolutionTab.IsVisible = true;
        FilesTab.IsVisible = false;
        SideTabs.SelectedItem = SolutionTab;
        void Mark() => panel.SetOpenFiles(_files.Documents.Select(d => d.FilePath).OfType<string>(), _active?.FilePath);
        _files.GroupsRebuilt += (_, _) => Mark();
        _files.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(OpenFilesModel.Active)) Mark(); };
        _ = LoadSolutionAsync();
    }

    internal async Task LoadSolutionAsync()
    {
        if (_solutionPath is not { } path || _solutionPanel is not { } panel) return;
        panel.ShowLoading(Path.GetFileName(path));
        try
        {
            var root = await Task.Run(() => SolutionReader.Read(path));
            panel.Show(root);
            panel.SetOpenFiles(_files.Documents.Select(d => d.FilePath).OfType<string>(), _active?.FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            panel.ShowError(Loc.T("Solution.Failed", path, ex.Message));
        }
    }

    /// <summary>Starts a window on a solution or project (a process of its own; tests replace it).</summary>
    internal static Action<string> StartSolutionWindow { get; set; } = path =>
    {
        if (Environment.ProcessPath is not { } exe) return;
        Process.Start(new ProcessStartInfo(exe) { ArgumentList = { SingleInstance.SolutionArgumentPrefix + path }, UseShellExecute = false });
    };

    /// <summary>File → Open solution or project: in a new window of its own.</summary>
    /// <summary>File → Open files from folder: the same as dropping the folder on the window.</summary>
    private async Task OpenFolderDialogAsync()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Loc.T("Menu.File.OpenFolder"), AllowMultiple = false });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is { } path) await OpenFolderAsync(path);
    }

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
