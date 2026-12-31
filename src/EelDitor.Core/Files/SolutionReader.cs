using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace EelDitor.Core.Files;

public enum SolutionNodeKind { Solution, SolutionFolder, Project, Folder, File }

/// <summary>A node of a solution or project tree: what Visual Studio's Solution Explorer shows, without building anything.</summary>
public sealed class SolutionNode(SolutionNodeKind kind, string name, string? path, bool linked = false)
{
    public SolutionNodeKind Kind { get; } = kind;
    public string Name { get; } = name;

    /// <summary>The full path: of the file, of the project file, of the solution; null for folders.</summary>
    public string? Path { get; } = path;

    /// <summary>A file of a project from outside the project's folder.</summary>
    public bool Linked { get; } = linked;

    public List<SolutionNode> Children { get; } = [];

    /// <summary>The files below this node, depth first.</summary>
    public IEnumerable<SolutionNode> Files() =>
        Kind == SolutionNodeKind.File ? [this] : Children.SelectMany(c => c.Files());

    /// <summary>The paths of the files below this node and of the projects themselves.</summary>
    public IEnumerable<string> FilesAndProjects() =>
        (Kind is SolutionNodeKind.File or SolutionNodeKind.Project && Path is { } path && !Directory.Exists(path) ? [path] : Enumerable.Empty<string>())
        .Concat(Children.SelectMany(c => c.FilesAndProjects()));

    public override string ToString() => Name;
}

/// <summary>
/// Reads a Visual Studio solution (.sln, .slnx) or project (.csproj, .vbproj, .fsproj, .vcxproj, …) into a tree of
/// projects, folders and files. What files a project has, and where they stand in it, is read by <see cref="ProjectFiles"/>.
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
        AddTree(node, InFolder(path, files));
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
        var lines = File.ReadLines(path).Select(l => l.Trim()).ToList();
        var projects = lines.Select(l => ProjectLine.Match(l)).Where(m => m.Success)
            .Select(m => Resolve(dir, m.Groups["path"].Value)).OfType<string>().ToHashSet(FolderFiles.PathComparer);
        foreach (string line in lines)
        {
            if (ProjectLine.Match(line) is { Success: true } m)
            {
                string guid = m.Groups["guid"].Value;
                if (string.Equals(m.Groups["type"].Value, SolutionFolderType, StringComparison.OrdinalIgnoreCase))
                    current = new SolutionNode(SolutionNodeKind.SolutionFolder, m.Groups["name"].Value, null);
                else
                    current = Project(Resolve(dir, m.Groups["path"].Value), m.Groups["name"].Value, path, projects);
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
        var projects = xml.Descendants().Where(e => e.Name.LocalName == "Project").Select(e => (string?)e.Attribute("Path")).OfType<string>()
            .Select(p => Resolve(dir, p)).OfType<string>().ToHashSet(FolderFiles.PathComparer);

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
                    FolderFor(container).Children.Add(Project(Resolve(dir, project), System.IO.Path.GetFileNameWithoutExtension(project), path, projects));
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
    private static SolutionNode Project(string? path, string name, string solution, IReadOnlySet<string> projects)
    {
        // A web site is named by its folder ("..\Site\").
        if (name.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries) is [.., var last]) name = last;
        if (path is null) return new SolutionNode(SolutionNodeKind.Project, name, null);
        if (Directory.Exists(path)) // a web site "project": a folder
        {
            var site = new SolutionNode(SolutionNodeKind.Project, name, null);
            AddTree(site, InFolder(path, FolderFiles.Enumerate(path)));
            return site;
        }
        try { return ReadProject(path, name, solution, projects); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return new SolutionNode(SolutionNodeKind.Project, name, path);
        }
    }

    private static SolutionNode ReadProject(string path, string? name = null, string? solution = null, IReadOnlySet<string>? projects = null)
    {
        var node = new SolutionNode(SolutionNodeKind.Project, name ?? System.IO.Path.GetFileNameWithoutExtension(path), path);
        AddTree(node, ProjectFiles.List(path, solution, projects));
        return node;
    }

    private static IEnumerable<ProjectFile> InFolder(string dir, IEnumerable<string> files) => files.Select(file =>
        new ProjectFile(file, (System.IO.Path.GetDirectoryName(System.IO.Path.GetRelativePath(dir, file)) ?? "").Replace('\\', '/'),
            System.IO.Path.GetFileName(file), Linked: false));

    /// <summary>Files under <paramref name="node"/>, each in its folders.</summary>
    private static void AddTree(SolutionNode node, IEnumerable<ProjectFile> files)
    {
        var folders = new Dictionary<string, SolutionNode>(FolderFiles.PathComparer) { [""] = node };
        SolutionNode FolderOf(string place)
        {
            if (folders.TryGetValue(place, out var folder)) return folder;
            int slash = place.LastIndexOf('/');
            folder = folders[place] = new SolutionNode(SolutionNodeKind.Folder, place[(slash + 1)..], null);
            FolderOf(slash < 0 ? "" : place[..slash]).Children.Add(folder);
            return folder;
        }
        foreach (var file in files) FolderOf(file.Folder).Children.Add(new SolutionNode(SolutionNodeKind.File, file.Name, file.Path, file.Linked));
        Sort(node);
    }

    /// <summary>
    /// The full path of a path in a solution or project, or null: not a path, or on another computer than the file
    /// naming it (\\server\share\…). Windows connects to such a computer as soon as the path is looked at and offers
    /// the user's sign-in, so a solution from anywhere could make the editor send it anywhere just by being opened.
    /// </summary>
    internal static string? Resolve(string dir, string relative)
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
