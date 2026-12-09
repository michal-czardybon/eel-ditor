using System.Text.Json;
using System.Text.Json.Serialization;

namespace EelDitor.App.Services;

public enum AppTheme { Dark, System, Light }

public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.Dark;
    public string Language { get; set; } = Loc.SystemDefault;
    /// <summary>The default: monospace fonts with a real bold face (Consolas on Windows).</summary>
    public const string DefaultFontFamily = "Consolas, Menlo, DejaVu Sans Mono, monospace";

    public string FontFamily { get; set; } = DefaultFontFamily;

    /// <summary>Set once Cascadia (a variable font whose bold is not drawn) has been replaced by the default.</summary>
    public bool BoldFontChecked { get; set; }
    public double FontSize { get; set; } = 13;
    public int TabSize { get; set; } = 4;
    /// <summary>Off by default: the Tab key types a tab. (Pasted text keeps its tabs either way.)</summary>
    public bool UseSpaces { get; set; }
    /// <summary>On by default: long lines (one line per paragraph) and wide tables fit the window.</summary>
    public bool WordWrap { get; set; } = true;
    public bool ShowSpacesAndTabs { get; set; }
    public bool ShowEndOfLine { get; set; }
    public bool ShowLineNumbers { get; set; } = true;
    public bool HighlightCurrentLine { get; set; } = true;
    public bool AutoReloadUnmodified { get; set; } = true;
    public bool MarkdownRaw { get; set; }
    public bool DiffSyncScroll { get; set; } = true;

    /// <summary>How large images in Markdown are drawn (View → Images).</summary>
    public EelDitor.App.Editor.ImageScale ImageScale { get; set; } = EelDitor.App.Editor.ImageScale.Large;

    /// <summary>Font size of the repository log's lists and details (Ctrl+wheel, Ctrl+plus / minus, A− / A+ there).</summary>
    public double GitLogFontSize { get; set; } = EelDitor.App.Views.GitLogWindow.DefaultTextSize;

    /// <summary>The repository log's date column shows the commit's date instead of the author's.</summary>
    public bool GitLogCommitDate { get; set; }

    /// <summary>Height of the comparison's bottom line panel set by dragging; null = automatic.</summary>
    public double? DiffLinePanelHeight { get; set; }

    /// <summary>How new paragraphs are broken into lines while typing (Markdown and plain text).</summary>
    public EelDitor.Core.Text.WrapMode ParagraphWrap { get; set; } = EelDitor.Core.Text.WrapMode.OneLine;

    /// <summary>Compare in word-diff mode (git diff --word-diff) instead of side by side.</summary>
    public bool DiffWordMode { get; set; }

    /// <summary>Above this size syntax highlighting, Markdown rendering and word wrap are off by default.</summary>
    public int LargeFileThresholdMb { get; set; } = 10;

    public double SidebarWidth { get; set; } = 260;
    /// <summary>The HTML / Markdown preview on the right of the text, and its width.</summary>
    public bool PreviewVisible { get; set; }
    public bool SplitStacked { get; set; }
    // Used once to migrate settings that predate the proportional divider.
    public double PreviewWidth { get; set; } = 520;
    public double? PreviewFraction { get; set; }
    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 820;
    public double? WindowX { get; set; }
    public double? WindowY { get; set; }
    public bool WindowMaximized { get; set; }

    public bool SortGroupsByName { get; set; } = true;
    /// <summary>The open-files panel: "Folders" (grouped), "Name" or "Modified" (flat lists).</summary>
    public string FileListMode { get; set; } = "Folders";
    public List<string> RecentFiles { get; set; } = [];
    /// <summary>Characters inserted from the special-character window, newest first.</summary>
    public List<string> RecentCharacters { get; set; } = [];
    public List<string> FindHistory { get; set; } = [];

    /// <summary>The hints already shown (see MainWindow.Hints): each once.</summary>
    public List<string> SeenHints { get; set; } = [];
    public List<string> ReplaceHistory { get; set; } = [];
    public string FindInFilesDirectory { get; set; } = "";
    public string FindInFilesFilter { get; set; } = "*.*";
    public string FindInFilesExclude { get; set; } = "bin;obj;.git;node_modules;.vs";
}

public sealed class SessionFile
{
    /// <summary>The file; empty for an untitled document (it comes back from its <see cref="Backup"/>).</summary>
    public string Path { get; set; } = "";

    /// <summary>The backup of the document's unsaved changes, if any (see <see cref="EelDitor.Core.Files.BackupFile"/>).</summary>
    public string? Backup { get; set; }
    public int CaretOffset { get; set; }
    public double VerticalOffset { get; set; }
    public int? EncodingCodePage { get; set; }
    public bool Pinned { get; set; }
    public bool Confidential { get; set; }
    /// <summary>A CSV file: the user's choice whether its first row is a header (null: guessed).</summary>
    public bool? CsvHeader { get; set; }
    public string? Syntax { get; set; }
}

public sealed class Session
{
    public List<SessionFile> Files { get; set; } = [];
    public string? ActivePath { get; set; }

    /// <summary>The active document when it is untitled: its backup id.</summary>
    public string? ActiveBackup { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(Session))]
internal partial class SettingsJsonContext : JsonSerializerContext;

public static class SettingsStore
{
    private static readonly string? CustomDirectory =
        Environment.GetEnvironmentVariable("EELDITOR_CONFIG_DIR") is { Length: > 0 } custom ? custom : null;

    /// <summary>%APPDATA%/Eel-ditor, or EELDITOR_CONFIG_DIR when set (tests, portable use).</summary>
    public static string Directory { get; private set; } = CustomDirectory ?? DefaultDirectory();

    /// <summary>
    /// Backups of unsaved documents. Never in the roaming profile (%APPDATA%, copied to a server with roaming profiles)
    /// and never next to the files (OneDrive, git): %LOCALAPPDATA%/Eel-ditor/backup on Windows,
    /// $XDG_STATE_HOME/Eel-ditor/backup (~/.local/state) on Linux. With EELDITOR_CONFIG_DIR it is "backup" in there.
    /// </summary>
    public static string BackupDirectory { get; private set; } =
        CustomDirectory is { } dir ? Path.Combine(dir, "backup") : DefaultBackupDirectory();

    /// <summary>%APPDATA%/Eel-ditor (~/.config/Eel-ditor).</summary>
    private static string DefaultDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), AppInfo.FolderName);

    private static string DefaultBackupDirectory()
    {
        string root = OperatingSystem.IsLinux()
            ? Environment.GetEnvironmentVariable("XDG_STATE_HOME") is { Length: > 0 } state && Path.IsPathRooted(state)
                ? state
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "state")
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(root, AppInfo.FolderName, "backup");
    }

    /// <summary>Tests: start from an empty settings directory (backups go to its "backup" folder).</summary>
    internal static void UseDirectory(string directory)
    {
        Directory = directory;
        BackupDirectory = Path.Combine(directory, "backup");
    }

    private static string SettingsPath => Path.Combine(Directory, "settings.json");

    public static AppSettings Load()
    {
        var settings = Read(SettingsPath, SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        // Cascadia Mono/Code are installed as variable fonts; the editor draws their bold as regular, so Markdown
        // bold would not show. Switch to the default once (the user can pick another font afterwards).
        if (!settings.BoldFontChecked)
        {
            if (settings.FontFamily.TrimStart().StartsWith("Cascadia", StringComparison.OrdinalIgnoreCase))
                settings.FontFamily = AppSettings.DefaultFontFamily;
            settings.BoldFontChecked = true;
        }
        return settings;
    }

    public static void Save(AppSettings settings) => Write(SettingsPath, settings, SettingsJsonContext.Default.AppSettings);

    /// <summary>The session in <paramref name="directory"/> (default: <see cref="Directory"/>).</summary>
    public static Session LoadSession(string? directory = null) =>
        Read(Path.Combine(directory ?? Directory, "session.json"), SettingsJsonContext.Default.Session) ?? new Session();

    /// <summary>A window passes the folder it started with: its session never lands in another configuration's folder.</summary>
    public static void SaveSession(Session session, string? directory = null) =>
        Write(Path.Combine(directory ?? Directory, "session.json"), session, SettingsJsonContext.Default.Session);

    private static T? Read<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize(File.ReadAllText(path), info);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Write<T>(string path, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
    {
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, value, info);
                fs.Flush(flushToDisk: true); // a power cut must not leave an empty session in place of the old one
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Settings are best effort.
        }
    }
}
