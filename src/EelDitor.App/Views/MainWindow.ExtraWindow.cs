using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using EelDitor.App.Services;
using EelDitor.Core.Files;

namespace EelDitor.App.Views;

/// <summary>
/// A window beside the main one (a folder, a solution, a project, a repository, a comparison, <c>--new-window</c>, <c>--wait</c>) says what it
/// is: its folder or solution in the title instead of the file, and a coloured badge ("Folder mode (Git)") by the window's buttons.
/// The main window has neither.
/// </summary>
public partial class MainWindow
{
    /// <summary>Started for a repository (<c>--git=folder</c>).</summary>
    private readonly bool _gitWindow;

    /// <summary>
    /// A folder's or a repository's window (user's decision): it opens no files of an earlier time, keeps no session, and asks
    /// about unsaved text when it closes. (Its backups are only for a crash.)
    /// </summary>
    private readonly bool _remembersNothing;

    /// <summary>The badge's text (a language key), or null in the main window.</summary>
    private string? _modeKey;

    /// <summary>The folder, solution or repository the window is for, or null.</summary>
    private string? WindowTarget => _solutionPath ?? (_gitWindow ? _launchedGitRoot : null);

    internal Border? ModeBadge { get; private set; }

    /// <summary>The badge's text (tests); null in the main window.</summary>
    internal string? ModeText => _modeKey is null ? null
        : _solutionPath is not null && FolderRepository is { } root ? $"{Loc.T(_modeKey)} ({(EelDitor.Core.Svn.Repositories.IsSvn(root) ? "SVN" : "Git")})"
        : Loc.T(_modeKey);

    /// <summary>The folder's repository may have been created since the window opened.</summary>
    private void UpdateModeText()
    {
        if (ModeBadge?.Child is TextBlock text) text.Text = ModeText;
    }

    private string RepositoryModeKey => _launchedGitRoot is { } root && EelDitor.Core.Svn.Repositories.IsSvn(root) ? "Mode.Svn" : "Mode.Git";

    /// <summary>Another repository was chosen in a repository's window: it may be of the other system.</summary>
    private void UpdateRepositoryMode()
    {
        _modeKey = RepositoryModeKey;
        UpdateModeText();
        UpdateTitle();
    }

    private void SetupExtraWindow()
    {
        _modeKey = _compareStart is { } compared ? compared.Folders ? "Mode.CompareFolders" : "Mode.CompareFiles"
            : _gitWindow ? RepositoryModeKey
            : _solutionPath is { } path ? Directory.Exists(path) ? "Mode.Folder" : SolutionReader.IsSolution(path) ? "Mode.Solution" : "Mode.Project"
            : _waitMode || (_newWindow && SingleInstance.AnotherMainWindowRuns()) ? "Mode.Extra"
            : null;
        if (_modeKey is null) return;

        ModeBadge = new Border
        {
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(10, 2),
            Margin = new Thickness(8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = ModeText, FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
        }.Res(Border.BackgroundProperty, "ModeBadgeBrush");

        // The system's title bar has no room for a badge: on Windows the window draws its own (the buttons are Avalonia's).
        // Elsewhere the badge is at the end of the menu's row, right under the title bar.
        if (OperatingSystem.IsWindows())
        {
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = TitleRow.Height;
            // A maximized window reaches over the screen's edges by its frame.
            this[!PaddingProperty] = this[!OffScreenMarginProperty];
            TitleRow.IsVisible = true;
            TitleRowText[!TextBlock.TextProperty] = this[!TitleProperty];
            TitleBadgeHost.Child = ModeBadge;
        }
        else MenuBadgeHost.Child = ModeBadge;
        UpdateTitle();
    }

    /// <summary>"CarbonPad — C:\Projects — Eel-ditor": the name first, as the taskbar cuts the end off.</summary>
    private static string TargetTitle(string path)
    {
        string name = Path.GetFileName(path), parent = Path.GetDirectoryName(path) ?? "";
        return string.Join(" — ", new[] { name.Length > 0 ? name : path, parent, AppInfo.Name }.Where(p => p.Length > 0));
    }
}
