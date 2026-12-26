using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace EelDitor.Core.Files;

public enum SolutionNodeKind { Solution, SolutionFolder, Project, Folder, File }

/// <summary>A node of a solution or project tree: what Visual Studio's Solution Explorer shows, without building anything.</summary>
public sealed class SolutionNode(SolutionNodeKind kind, string name, string? path)
{
    public SolutionNodeKind Kind { get; } = kind;
    public string Name { get; } = name;

    /// <summary>The full path: of the file, of the project file, of the solution; null for folders.</summary>
    public string? Path { get; } = path;

    public List<SolutionNode> Children { get; } = [];

    /// <summary>The files below this node, depth first.</summary>
    public IEnumerable<SolutionNode> Files() =>
        Kind == SolutionNodeKind.File ? [this] : Children.SelectMany(c => c.Files());

    public override string ToString() => Name;
}

/// <summary>
/// Reads a Visual Studio solution (.sln, .slnx) or project (.csproj, .vbproj, .fsproj, .vcxproj, …) into a tree of
/// projects, folders and files. SDK-style projects take every file of their folder, as MSBuild's default globs do
/// (without bin, obj, hidden folders and folders of other projects); older projects list their files.
/// </summary>
public static class SolutionReader
{
    public static readonly string[] SolutionExtensions = [".sln", ".slnx"];

    public static bool IsSolution(string path) => SolutionExtensions.Contains(System.IO.Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>A project file of an MSBuild-based Visual Studio project (*.csproj, *.vcxproj, *.proj …).</summary>
    public static bool IsProject(string path)
    {
        string ext = System.IO.Path.GetExtension(path);
        return ext.Length > 5 && ext.EndsWith("proj", StringComparison.OrdinalIgnoreCase);
    }

    public static bool CanRead(string path) => IsSolution(path) || IsProject(path);

    public static SolutionNode Read(string path)
    {
        path = System.IO.Path.GetFullPath(path);
        if (string.Equals(System.IO.Path.GetExtension(path), ".slnx", StringComparison.OrdinalIgnoreCase)) return ReadSlnx(path);
        if (IsSolution(path)) return ReadSln(path);
        return ReadProject(path);
    }

    /// <summary>A folder as a tree of the given files in it (from <see cref="FolderFiles.ListAsync"/>).</summary>
    public static SolutionNode Folder(string path, IEnumerable<string> files)
    {
        path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path));
        var node = new SolutionNode(SolutionNodeKind.Folder, System.IO.Path.GetFileName(path) is { Length: > 0 } name ? name : path, path);
        AddTree(node, path, files);
        return node;
    }

    // ---------------------------------------------------------------- .sln

    private const string SolutionFolderType = "2150E333-8FDC-42A3-9474-1A3956D46DE8";

    private static readonly Regex ProjectLine = new(
        @"^Project\(""\{(?<type>[^}]+)\}""\)\s*=\s*""(?<name>[^""]*)""\s*,\s*""(?<path>[^""]*)""\s*,\s*""\{(?<guid>[^}]+)\}""",
        RegexOptions.CultureInvariant);

    private static readonly Regex NestedLine = new(@"^\{(?<child>[^}]+)\}\s*=\s*\{(?<parent>[^}]+)\}", RegexOptions.CultureInvariant);

    private static SolutionNode ReadSln(string path)
    {
        string dir = System.IO.Path.GetDirectoryName(path)!;
        var root = new SolutionNode(SolutionNodeKind.Solution, System.IO.Path.GetFileNameWithoutExtension(path), path);
        var byGuid = new Dictionary<string, SolutionNode>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        var parents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        SolutionNode? current = null;
        bool inItems = false, inNested = false;
        foreach (var raw in File.ReadLines(path))
        {
            string line = raw.Trim();
            if (ProjectLine.Match(line) is { Success: true } m)
            {
                string guid = m.Groups["guid"].Value;
                if (string.Equals(m.Groups["type"].Value, SolutionFolderType, StringComparison.OrdinalIgnoreCase))
                    current = new SolutionNode(SolutionNodeKind.SolutionFolder, m.Groups["name"].Value, null);
                else
                    current = Project(Resolve(dir, m.Groups["path"].Value), m.Groups["name"].Value);
                byGuid[guid] = current;
                order.Add(guid);
            }
            else if (line.StartsWith("EndProject", StringComparison.Ordinal) && !line.StartsWith("EndProjectSection", StringComparison.Ordinal))
                current = null;
            else if (line.StartsWith("ProjectSection(SolutionItems)", StringComparison.Ordinal)) inItems = true;
            else if (line.StartsWith("EndProjectSection", StringComparison.Ordinal)) inItems = false;
            else if (inItems && current is not null && line.Split('=', 2) is [var item, _] && item.Trim().Length > 0)
            {
                if (Resolve(dir, item.Trim()) is { } full)
                    current.Children.Add(new SolutionNode(SolutionNodeKind.File, System.IO.Path.GetFileName(full), full));
            }
            else if (line.StartsWith("GlobalSection(NestedProjects)", StringComparison.Ordinal)) inNested = true;
            else if (line.StartsWith("EndGlobalSection", StringComparison.Ordinal)) inNested = false;
            else if (inNested && NestedLine.Match(line) is { Success: true } n)
                parents[n.Groups["child"].Value] = n.Groups["parent"].Value;
        }
        foreach (var guid in order)
        {
            var node = byGuid[guid];
            var parent = parents.TryGetValue(guid, out var p) && byGuid.TryGetValue(p, out var folder) ? folder : root;
            parent.Children.Add(node);
        }
        Sort(root);
        return root;
    }

    // ---------------------------------------------------------------- .slnx

    private static SolutionNode ReadSlnx(string path)
    {
        string dir = System.IO.Path.GetDirectoryName(path)!;
        var root = new SolutionNode(SolutionNodeKind.Solution, System.IO.Path.GetFileNameWithoutExtension(path), path);
        var xml = XDocument.Load(path).Root;
        if (xml is null) return root;
        var folders = new Dictionary<string, SolutionNode>(StringComparer.OrdinalIgnoreCase);

        // A folder's name is its path in the solution: "/src/tools/".
        SolutionNode FolderFor(string? name)
        {
            var parts = (name ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
            var node = root;
            string key = "";
            foreach (var part in parts)
            {
                key += "/" + part;
                if (!folders.TryGetValue(key, out var next))
                {
                    next = folders[key] = new SolutionNode(SolutionNodeKind.SolutionFolder, part, null);
                    node.Children.Add(next);
                }
                node = next;
            }
            return node;
        }

        foreach (var e in xml.Descendants())
        {
            string? container = e.Parent?.Name.LocalName == "Folder" ? (string?)e.Parent.Attribute("Name") : null;
            switch (e.Name.LocalName)
            {
                case "Folder":
                    FolderFor((string?)e.Attribute("Name"));
                    break;
                case "Project" when (string?)e.Attribute("Path") is { } project:
                    FolderFor(container).Children.Add(Project(Resolve(dir, project), System.IO.Path.GetFileNameWithoutExtension(project)));
                    break;
                case "File" when (string?)e.Attribute("Path") is { } file && Resolve(dir, file) is { } full:
                    FolderFor(container).Children.Add(new SolutionNode(SolutionNodeKind.File, System.IO.Path.GetFileName(full), full));
                    break;
            }
        }
        Sort(root);
        return root;
    }

    // ---------------------------------------------------------------- projects

    /// <summary>A project of a solution; one that cannot be read (or is on another computer) is listed without files.</summary>
    private static SolutionNode Project(string? path, string? name)
    {
        if (path is null) return new SolutionNode(SolutionNodeKind.Project, name ?? "?", null);
        if (Directory.Exists(path)) // a web site "project": a folder
        {
            var site = new SolutionNode(SolutionNodeKind.Project, name ?? System.IO.Path.GetFileName(path.TrimEnd('\\', '/')), null);
            AddTree(site, path, FolderFiles.Enumerate(path));
            return site;
        }
        try { return ReadProject(path, name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return new SolutionNode(SolutionNodeKind.Project, name ?? System.IO.Path.GetFileNameWithoutExtension(path), path);
        }
    }

    /// <summary>Item types that are not files of the project.</summary>
    private static readonly HashSet<string> NotFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Reference", "PackageReference", "ProjectReference", "FrameworkReference", "Folder", "BootstrapperPackage",
        "COMReference", "Service", "WCFMetadata", "Analyzer", "ProjectConfiguration", "ProjectCapability",
        "InternalsVisibleTo", "Using", "PackageVersion", "Protobuf", "Import", "DotNetCliToolReference",
    };

    private static readonly string[] SkippedFolders = ["bin", "obj", "node_modules", "packages", "TestResults"];

    public static SolutionNode ReadProject(string path, string? name = null)
    {
        path = System.IO.Path.GetFullPath(path);
        string dir = System.IO.Path.GetDirectoryName(path)!;
        var node = new SolutionNode(SolutionNodeKind.Project, name ?? System.IO.Path.GetFileNameWithoutExtension(path), path);
        var xml = XDocument.Load(path).Root;
        if (xml is null) return node;
        bool sdk = xml.Attribute("Sdk") is not null || xml.Elements().Any(e => e.Name.LocalName == "Sdk")
            || xml.Elements().Any(e => e.Name.LocalName == "Import" && e.Attribute("Sdk") is not null);
        var items = xml.Descendants().Where(e => e.Parent?.Name.LocalName == "ItemGroup" && !NotFiles.Contains(e.Name.LocalName)).ToList();
        var files = new List<string>();
        if (sdk)
        {
            var removed = new HashSet<string>(items.SelectMany(e => Expand(dir, (string?)e.Attribute("Remove"))), FolderFiles.PathComparer);
            files.AddRange(ProjectFolderFiles(dir, path).Where(f => !removed.Contains(f)));
        }
        files.AddRange(items.SelectMany(e => Expand(dir, (string?)e.Attribute("Include"))));
        AddTree(node, dir, files.Where(File.Exists).Where(f => !FolderFiles.PathComparer.Equals(f, path)).Distinct(FolderFiles.PathComparer));
        return node;
    }

    /// <summary>What MSBuild's default globs take: the project's folder without bin, obj, hidden folders and other projects.</summary>
    private static IEnumerable<string> ProjectFolderFiles(string dir, string projectFile)
    {
        var pending = new Stack<string>();
        pending.Push(dir);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            string[] files, subs;
            try
            {
                files = Directory.GetFiles(current);
                subs = Directory.GetDirectories(current);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            // A folder of another project belongs to that project.
            if (current != dir && files.Any(IsProject)) continue;
            foreach (var f in files) yield return f;
            foreach (var sub in subs)
            {
                string subName = System.IO.Path.GetFileName(sub);
                if (subName.StartsWith('.') || SkippedFolders.Contains(subName, StringComparer.OrdinalIgnoreCase) || FolderFiles.IsLink(sub)) continue;
                pending.Push(sub);
            }
        }
    }

    /// <summary>The files an Include or Remove names: paths separated by ";", with * and ** in the file name part.</summary>
    private static IEnumerable<string> Expand(string dir, string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) yield break;
        foreach (var raw in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Contains("$(") || raw.Contains("@(") || raw.Contains("%(")) continue; // MSBuild properties are not evaluated
            if (!raw.Contains('*'))
            {
                if (Resolve(dir, raw) is { } file) yield return file;
                continue;
            }
            string normalized = raw.Replace('\\', '/');
            int star = normalized.IndexOf('*');
            int slash = normalized.LastIndexOf('/', star);
            if (Resolve(dir, slash < 0 ? "." : normalized[..slash]) is not { } baseDir) continue;
            string rest = normalized[(slash + 1)..];
            bool recursive = rest.Contains("**");
            string pattern = rest.Split('/').Last();
            if (pattern.Contains("**")) pattern = "*";
            if (!Directory.Exists(baseDir)) continue;
            IEnumerable<string> found;
            try { found = Directory.EnumerateFiles(baseDir, pattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in found) yield return f;
        }
    }

    /// <summary>
    /// Folders and files under <paramref name="node"/> by their paths relative to <paramref name="dir"/>; a file
    /// outside it goes into a folder named by its relative folder ("..\shared").
    /// </summary>
    private static void AddTree(SolutionNode node, string dir, IEnumerable<string> files)
    {
        var folders = new Dictionary<string, SolutionNode>(FolderFiles.PathComparer);
        foreach (var file in files)
        {
            string rel = System.IO.Path.GetRelativePath(dir, file);
            string? relDir = System.IO.Path.GetDirectoryName(rel);
            var parent = node;
            if (!string.IsNullOrEmpty(relDir))
            {
                string key = "";
                foreach (var part in FolderNames(relDir))
                {
                    key = key.Length == 0 ? part : key + System.IO.Path.DirectorySeparatorChar + part;
                    if (!folders.TryGetValue(key, out var next))
                    {
                        next = folders[key] = new SolutionNode(SolutionNodeKind.Folder, part, null);
                        parent.Children.Add(next);
                    }
                    parent = next;
                }
            }
            parent.Children.Add(new SolutionNode(SolutionNodeKind.File, System.IO.Path.GetFileName(file), file));
        }
        Sort(node);
    }

    /// <summary>
    /// The folders of a relative folder, outermost first. A folder outside the project's has its way there as its
    /// first name ("..\Shared", "D:\Shared") and its subfolders below it, as any other folder.
    /// </summary>
    private static IEnumerable<string> FolderNames(string relDir)
    {
        string root = System.IO.Path.GetPathRoot(relDir) ?? "";
        var parts = relDir[root.Length..].Split([System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        int up = parts.TakeWhile(p => p == "..").Count();
        int head = root.Length > 0 || up > 0 ? Math.Min(up + 1, parts.Length) : 0;
        if (head > 0) yield return root + string.Join(System.IO.Path.DirectorySeparatorChar, parts[..head]);
        foreach (var part in parts[head..]) yield return part;
    }

    /// <summary>
    /// The full path of a path in a solution or project, or null: not a path, or on another computer than the file
    /// naming it (\\server\share\…). Windows connects to such a computer as soon as the path is looked at and offers
    /// the user's sign-in, so a solution from anywhere could make the editor send it anywhere just by being opened.
    /// </summary>
    private static string? Resolve(string dir, string relative)
    {
        try
        {
            if (FolderFiles.OnAnotherComputer(relative, dir)) return null; // before GetFullPath makes // one / (macOS, Linux)
            string full = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, relative.Replace('\\', System.IO.Path.DirectorySeparatorChar)));
            return FolderFiles.OnAnotherComputer(full, dir) ? null : full;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>Solution folders and folders first, then projects, then files; each by name.</summary>
    private static void Sort(SolutionNode node)
    {
        static int Rank(SolutionNode n) => n.Kind switch
        {
            SolutionNodeKind.SolutionFolder or SolutionNodeKind.Folder => 0,
            SolutionNodeKind.Project => 1,
            _ => 2,
        };
        var sorted = node.Children.OrderBy(Rank).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        node.Children.Clear();
        node.Children.AddRange(sorted);
        foreach (var child in node.Children) Sort(child);
    }
}
