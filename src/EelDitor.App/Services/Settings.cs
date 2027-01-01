using System.Text.Json;
using System.Text.Json.Nodes;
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
    /// <summary>
    /// Font size of the editor and the search results, in Avalonia's units (1/96 inch, scaled with the screen: 14 = 10.5 pt).
    /// </summary>
    public double FontSize { get; set; } = DefaultFontSize;

    public const double DefaultFontSize = 14;
    public int TabSize { get; set; } = 4;
    /// <summary>Off by default: the Tab key types a tab. (Pasted text keeps its tabs either way.)</summary>
    public bool UseSpaces { get; set; }
    /// <summary>The line endings of new documents and of files without any; null: the system's. A file with lines keeps its own.</summary>
    public EelDitor.Core.Text.EolKind? NewLineEndings { get; set; }
    /// <summary>On by default: long lines (one line per paragraph) and wide tables fit the window.</summary>
    public bool WordWrap { get; set; } = true;
    public bool ShowSpacesAndTabs { get; set; }
    public bool ShowEndOfLine { get; set; }
    public bool ShowLineNumbers { get; set; } = true;
    public bool HighlightCurrentLine { get; set; } = true;
    public bool AutoReloadUnmodified { get; set; } = true;
    public bool MarkdownRaw { get; set; }
    /// <summary>Typing on a selected table cell replaces its text and edits it. Off by default: a key pressed by mistake would clear the cell.</summary>
    public bool TypeToEditTableCell { get; set; }
    /// <summary>The documents shown lately as tabs above the text. Off by default: the list of files is made for many files.</summary>
    public bool ShowDocumentTabs { get; set; }
    /// <summary>The size of each file in the list of open files.</summary>
    public bool ShowFileSizes { get; set; } = true;
    /// <summary>The lines added and removed in each file of the Git/SVN tab.</summary>
    public bool ShowChangedLines { get; set; } = true;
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
    /// <summary>The side panel is collapsed to a strip at the left edge.</summary>
    public bool SidebarCollapsed { get; set; }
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
    /// <summary>The Git tab's lists: "Folders" (a tree), "Name" or "Modified" (flat lists).</summary>
    public string GitListMode { get; set; } = "Folders";
    /// <summary>The Git tab: the unstaged list's share of the height of the two lists (the splitter between them).</summary>
    public double GitListsSplit { get; set; } = 0.5;
    /// <summary>The most entries each list keeps (also when the lists of two windows are merged on save).</summary>
    public const int MaxRecentFiles = 20, MaxRecentCharacters = 48, MaxHistory = 30;

    public List<string> RecentFiles { get; set; } = [];
    /// <summary>Characters inserted from the special-character window, newest first.</summary>
    public List<string> RecentCharacters { get; set; } = [];
    public List<string> FindHistory { get; set; } = [];

    /// <summary>The hints already shown (see MainWindow.Hints): each once.</summary>
    public List<string> SeenHints { get; set; } = [];
    public List<string> ReplaceHistory { get; set; } = [];
    /// <summary>Where the last repository was cloned to (the folder its folder was made in).</summary>
    public string CloneDirectory { get; set; } = "";

    /// <summary>The options last chosen for a comparison of folders (whitespace: of files too).</summary>
    public bool CompareSkipIgnored { get; set; } = true;
    public bool CompareSkipBinary { get; set; }
    public bool CompareIgnoreWhitespace { get; set; }

    /// <summary>The last compared pairs, the newest first, two paths with a line end between them.</summary>
    public List<string> RecentFilePairs { get; set; } = [];
    public List<string> RecentFolderPairs { get; set; } = [];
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

    /// <summary>Its place among the tabs (null: a session of an older version).</summary>
    public int? Place { get; set; }

    /// <summary>Its place in the row of Back and Forward (null: not shown yet, or a session of an older version).</summary>
    public int? Viewed { get; set; }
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
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonObject))]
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

    /// <summary>
    /// What each loaded settings object held when it was read or last saved: <see cref="Save"/> writes only what
    /// changed since then, over what the file holds now.
    /// </summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<AppSettings, JsonObject> Baselines = new();

    private static JsonObject ToJson(AppSettings settings) =>
        (JsonObject)JsonSerializer.SerializeToNode(settings, SettingsJsonContext.Default.AppSettings)!;

    public static AppSettings Load()
    {
        var settings = Read(SettingsPath, SettingsJsonContext.Default.AppSettings) ?? new AppSettings();
        Baselines.AddOrUpdate(settings, ToJson(settings));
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

    /// <summary>
    /// Writes the settings this object changed since it was loaded (or last saved) into what settings.json holds now;
    /// the rest of the file stays as another window may have written it. A list changed here keeps the entries
    /// another window added (recent files, find history). <b>Why:</b> every window (a solution window, a
    /// <c>--new-window</c>) wrote its whole copy, loaded at its start: a theme or the recent files changed in one
    /// window were undone when another saved. An object that was not loaded (tests) is written whole.
    /// </summary>
    public static void Save(AppSettings settings)
    {
        var current = ToJson(settings);
        if (!Baselines.TryGetValue(settings, out var baseline))
        {
            WriteJson(SettingsPath, current);
            return;
        }
        // One window at a time reads and writes the file.
        using var gate = new Mutex(initiallyOwned: false, @"Local\EelDitor-settings-" + SingleInstance.StableHash(SettingsPath.ToLowerInvariant()).ToString("X16"), out _);
        bool held;
        try { held = gate.WaitOne(TimeSpan.FromSeconds(2)); }
        catch (AbandonedMutexException) { held = true; }
        try
        {
            var onDisk = ReadJson(SettingsPath) ?? new JsonObject();
            foreach (var (name, value) in current)
            {
                var before = baseline[name];
                if (JsonNode.DeepEquals(value, before)) continue; // not changed here: the file's value stays
                onDisk[name] = value is JsonArray mine && before is JsonArray old && onDisk[name] is JsonArray theirs
                    ? MergeLists(mine, old, theirs, ListLimit(name))
                    : value?.DeepClone();
            }
            WriteJson(SettingsPath, onDisk);
            Baselines.AddOrUpdate(settings, current);
        }
        finally
        {
            if (held) gate.ReleaseMutex();
        }
    }

    /// <summary>The most entries the list setting <paramref name="name"/> keeps; null: no limit (the hints seen).</summary>
    private static int? ListLimit(string name) => name switch
    {
        nameof(AppSettings.RecentFiles) => AppSettings.MaxRecentFiles,
        nameof(AppSettings.RecentCharacters) => AppSettings.MaxRecentCharacters,
        nameof(AppSettings.FindHistory) or nameof(AppSettings.ReplaceHistory) => AppSettings.MaxHistory,
        _ => null,
    };

    /// <summary>
    /// A list changed here (<paramref name="mine"/>, from <paramref name="old"/>) merged with the file's
    /// (<paramref name="theirs"/>): what this window added, then what another window added, then the rest of this
    /// window's list; what this window removed stays out. Cut to <paramref name="limit"/> from the end, where the
    /// oldest entries of the newest-first lists are. <b>Why:</b> cut to the longer of the two lists, with the other
    /// window's additions last, each window adding one entry lost the other's (a recent file; a hint seen, shown again).
    /// </summary>
    internal static JsonArray MergeLists(JsonArray mine, JsonArray old, JsonArray theirs, int? limit)
    {
        var result = new JsonArray();
        foreach (var item in mine.Where(i => !Has(old, i))) Add(item);
        foreach (var item in theirs.Where(i => !Has(old, i))) Add(item); // an entry of "old" missing here was removed here
        foreach (var item in mine) Add(item);
        while (limit is { } max && result.Count > max) result.RemoveAt(result.Count - 1);
        return result;

        static bool Has(JsonArray list, JsonNode? item) => list.Any(i => JsonNode.DeepEquals(i, item));
        void Add(JsonNode? item)
        {
            if (!Has(result, item)) result.Add(item?.DeepClone());
        }
    }

    private static JsonObject? ReadJson(string path)
    {
        try
        {
            return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteJson(string path, JsonObject value) => Write(path, value, SettingsJsonContext.Default.JsonObject);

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
        string? tmp = null;
        try
        {
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            // A name of its own: two windows writing at once shared "settings.json.tmp", and one save was dropped.
            tmp = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(fs, value, info);
                fs.Flush(flushToDisk: true); // a power cut must not leave an empty session in place of the old one
            }
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Settings are best effort.
            if (tmp is not null) try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
