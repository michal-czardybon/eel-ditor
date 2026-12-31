using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace EelDitor.Core.Files;

/// <summary>A file of a project and where it stands in the project's tree.</summary>
/// <param name="Folder">The folders it is under in the tree, separated by "/"; empty: directly in the project.</param>
/// <param name="Linked">It is outside the project's folder.</param>
internal readonly record struct ProjectFile(string Path, string Folder, string Name, bool Linked);

/// <summary>
/// The files of one project as Visual Studio lists them, read without MSBuild: the SDK's default globs, Include, Exclude,
/// Remove, Link and LinkBase, the project's own properties, the files it imports (Directory.Build.props, *.projitems) and
/// the filters of a C++ project. A condition is not evaluated: what it adds is listed, what it removes stays. An item with
/// a property that is not known here is left out.
/// </summary>
internal sealed class ProjectFiles
{
    /// <summary>Item types that are not files of the project.</summary>
    private static readonly HashSet<string> NotFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Reference", "PackageReference", "ProjectReference", "FrameworkReference", "Folder", "BootstrapperPackage",
        "COMReference", "Service", "WCFMetadata", "Analyzer", "ProjectConfiguration", "ProjectCapability",
        "InternalsVisibleTo", "Using", "PackageVersion", "DotNetCliToolReference", "Filter",
    };

    private readonly string _path, _dir;
    private readonly IReadOnlySet<string>? _projects;
    private readonly Dictionary<string, string> _properties = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(XElement Element, string File, bool Conditional)> _items = [];
    private readonly HashSet<string> _imported = new(FolderFiles.PathComparer);
    private readonly Dictionary<string, Entry> _files = new(FolderFiles.PathComparer);

    private sealed class Entry
    {
        public readonly HashSet<string> Types = new(StringComparer.OrdinalIgnoreCase);
        public bool Found, Hidden;
        public string? Link;
    }

    private ProjectFiles(string path, string? solution, IReadOnlySet<string>? projects)
    {
        _path = path;
        _dir = Path.GetDirectoryName(path)!;
        _projects = projects;
        string name = Path.GetFileNameWithoutExtension(path);
        _properties["MSBuildProjectDirectory"] = _dir;
        _properties["MSBuildProjectFullPath"] = _properties["ProjectPath"] = path;
        _properties["MSBuildProjectFile"] = _properties["ProjectFileName"] = Path.GetFileName(path);
        _properties["MSBuildProjectExtension"] = _properties["ProjectExt"] = Path.GetExtension(path);
        _properties["MSBuildProjectName"] = _properties["ProjectName"] = _properties["AssemblyName"] = _properties["RootNamespace"] = name;
        _properties["ProjectDir"] = WithSeparator(_dir);
        _properties["DefaultItemExcludes"] = "";
        if (solution is null) return;
        _properties["SolutionPath"] = solution;
        _properties["SolutionFileName"] = Path.GetFileName(solution);
        _properties["SolutionName"] = Path.GetFileNameWithoutExtension(solution);
        _properties["SolutionDir"] = WithSeparator(Path.GetDirectoryName(solution)!);
    }

    /// <summary>
    /// The files of a project. <paramref name="projects"/>: the project files of the solution it is read for; a subfolder
    /// with one of them belongs to that project (to any project, when this one is read alone).
    /// </summary>
    public static IReadOnlyList<ProjectFile> List(string path, string? solution = null, IReadOnlySet<string>? projects = null)
    {
        if (XDocument.Load(path).Root is not { } xml) return [];
        return new ProjectFiles(path, solution, projects).List(xml);
    }

    private List<ProjectFile> List(XElement xml)
    {
        _imported.Add(_path);
        ImportFromAbove("Directory.Build.props");
        Read(xml, _path, conditional: false);
        ImportFromAbove("Directory.Build.targets");

        bool sdk = xml.Attribute("Sdk") is not null || xml.Elements().Any(e => e.Name.LocalName == "Sdk"
            || e.Name.LocalName == "Import" && e.Attribute("Sdk") is not null);
        if (sdk && !IsFalse("EnableDefaultItems")) AddDefaultItems();
        foreach (var (element, file, conditional) in _items) Apply(element, file, conditional);

        var filters = Filters();
        var list = new List<ProjectFile>();
        foreach (var (file, entry) in _files)
        {
            if (entry.Types.Count == 0 || entry.Hidden || FolderFiles.PathComparer.Equals(file, _path)) continue;
            if (!entry.Found && !File.Exists(file)) continue;
            list.Add(Placed(file, entry, filters));
        }
        return list;
    }

    // ---------------------------------------------------------------- where a file stands in the tree

    private ProjectFile Placed(string file, Entry entry, Dictionary<string, string>? filters)
    {
        string name = Path.GetFileName(file);
        string relative = Path.GetRelativePath(_dir, file).Replace('\\', '/');
        bool outside = relative.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(relative);
        // Visual Studio shows a C++ project by its filters, not by its folders.
        if (filters is not null) return new(file, Clean(filters.GetValueOrDefault(file, "")), name, outside);
        // Of a file outside the project the way there ("../../Common") is not shown: its place is its Link.
        string place = outside ? Clean(entry.Link ?? name) : relative;
        if (place.Length == 0) place = name;
        int slash = place.LastIndexOf('/');
        return new(file, slash < 0 ? "" : place[..slash], place[(slash + 1)..], outside);
    }

    /// <summary>A path in the tree: without "..", ".", a drive or empty names.</summary>
    private static string Clean(string path) =>
        string.Join('/', path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(p => p is not ("." or "..") && !p.EndsWith(':')));

    /// <summary>The filter of each file of a C++ project (*.vcxproj.filters), or null: it has none.</summary>
    private Dictionary<string, string>? Filters()
    {
        if (Load(_path + ".filters") is not { } xml) return null;
        var filters = new Dictionary<string, string>(FolderFiles.PathComparer);
        SetThisFile(_path);
        foreach (var e in xml.Elements().Where(e => e.Name.LocalName == "ItemGroup").Elements())
        {
            if (Metadata(e, "Filter") is not { } filter) continue;
            foreach (var pattern in Patterns((string?)e.Attribute("Include")))
                foreach (var file in pattern.Exact is { } exact ? [exact] : _files.Keys.Where(pattern.IsMatch))
                    filters[file] = filter;
        }
        return filters;
    }

    // ---------------------------------------------------------------- properties and imports

    private void Read(XElement container, string file, bool conditional)
    {
        SetThisFile(file);
        foreach (var e in container.Elements())
        {
            bool maybe = conditional || IsConditional(e);
            switch (e.Name.LocalName)
            {
                case "PropertyGroup":
                    foreach (var p in e.Elements()) SetProperty(p, maybe || IsConditional(p));
                    break;
                case "ItemGroup":
                    foreach (var item in e.Elements())
                        if (!NotFiles.Contains(item.Name.LocalName)) _items.Add((item, file, maybe || IsConditional(item)));
                    break;
                case "Choose" or "ImportGroup":
                    Read(e, file, maybe);
                    break;
                case "When" or "Otherwise":
                    Read(e, file, conditional: true);
                    break;
                case "Import":
                    Import(e, maybe);
                    SetThisFile(file);
                    break;
                // Items in a Target exist only while building: Visual Studio does not list them.
            }
        }
    }

    /// <summary>What a conditional property sets counts only when nothing else has set it (the usual default value).</summary>
    private void SetProperty(XElement p, bool conditional)
    {
        string name = p.Name.LocalName;
        if (conditional && _properties.TryGetValue(name, out var set) && set.Length > 0) return;
        if (Evaluate(p.Value.Trim()) is { } value) _properties[name] = value;
    }

    private void Import(XElement e, bool conditional)
    {
        if (e.Attribute("Sdk") is not null) return;
        foreach (var pattern in Patterns((string?)e.Attribute("Project")))
            foreach (var (file, _) in Found(pattern).ToList())
            {
                // A shared project has its files under itself, when the solution has it.
                if ((string?)e.Attribute("Label") == "Shared" && _projects?.Any(p => !FolderFiles.PathComparer.Equals(p, _path)
                    && (FolderFiles.PathComparer.Equals(p, file) || FolderFiles.PathComparer.Equals(p, Path.ChangeExtension(file, ".shproj")))) == true) continue;
                ImportFile(file, conditional);
            }
    }

    private void ImportFile(string file, bool conditional)
    {
        if (_imported.Add(file) && Load(file) is { } xml) Read(xml, file, conditional);
    }

    private void ImportFromAbove(string name)
    {
        for (string? dir = _dir; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            string file = Path.Combine(dir, name);
            if (!File.Exists(file)) continue;
            ImportFile(file, conditional: false);
            return;
        }
    }

    private static XElement? Load(string file)
    {
        if (!File.Exists(file)) return null;
        try { return XDocument.Load(file).Root; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException) { return null; }
    }

    private static bool IsConditional(XElement e) => !string.IsNullOrWhiteSpace((string?)e.Attribute("Condition"));

    private bool IsFalse(string property) =>
        _properties.TryGetValue(property, out var value) && value.Equals("false", StringComparison.OrdinalIgnoreCase);

    private void SetThisFile(string file)
    {
        _properties["MSBuildThisFileDirectory"] = WithSeparator(Path.GetDirectoryName(file)!);
        _properties["MSBuildThisFile"] = Path.GetFileName(file);
        _properties["MSBuildThisFileName"] = Path.GetFileNameWithoutExtension(file);
        _properties["MSBuildThisFileFullPath"] = file;
    }

    private static string WithSeparator(string dir) => Path.EndsInDirectorySeparator(dir) ? dir : dir + Path.DirectorySeparatorChar;

    private static readonly Regex Property = new(@"\$\(([\w.-]+)\)", RegexOptions.CultureInvariant);

    /// <summary>The text with its properties put in, or null: one is not known here, or it is a function.</summary>
    private string? Evaluate(string text)
    {
        if (!text.Contains("$(")) return text;
        text = Property.Replace(text, m => _properties.GetValueOrDefault(m.Groups[1].Value, m.Value));
        return text.Contains("$(") ? null : text;
    }

    // ---------------------------------------------------------------- items

    private string? Metadata(XElement item, string name) =>
        ((string?)item.Attribute(name) ?? item.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value) is { } text ? Evaluate(text.Trim()) : null;

    private void Apply(XElement item, string file, bool conditional)
    {
        SetThisFile(file);
        string type = item.Name.LocalName;
        string? link = Metadata(item, "Link"), linkBase = Metadata(item, "LinkBase");
        bool hidden = !conditional && string.Equals(Metadata(item, "Visible"), "false", StringComparison.OrdinalIgnoreCase);

        if (!conditional)
            foreach (var entry in Known(Patterns((string?)item.Attribute("Remove")))) entry.Types.Remove(type);

        if (link is not null || hidden)
            foreach (var pattern in Patterns((string?)item.Attribute("Update")))
                foreach (var (path, entry) in _files)
                    if (pattern.IsMatch(path))
                    {
                        entry.Hidden |= hidden;
                        if (link is not null) entry.Link = LinkOf(path, pattern, link, linkBase);
                    }

        var excluded = Patterns((string?)item.Attribute("Exclude")).ToList();
        foreach (var pattern in Patterns((string?)item.Attribute("Include")))
            foreach (var (path, found) in Found(pattern))
            {
                if (excluded.Any(x => x.IsMatch(path))) continue;
                if (!_files.TryGetValue(path, out var entry)) entry = _files[path] = new Entry();
                entry.Types.Add(type);
                entry.Found |= found;
                entry.Hidden |= hidden;
                if (link is not null || entry.Link is null) entry.Link = LinkOf(path, pattern, link, linkBase);
            }
    }

    private IEnumerable<Entry> Known(IEnumerable<Pattern> patterns)
    {
        foreach (var pattern in patterns)
        {
            if (pattern.Exact is { } exact)
            {
                if (_files.TryGetValue(exact, out var one)) yield return one;
                continue;
            }
            foreach (var (path, entry) in _files) if (pattern.IsMatch(path)) yield return entry;
        }
    }

    /// <summary>Where a file from outside the project is shown: its Link, else (as MSBuild's AssignLinkMetadata) LinkBase and its place under the "**".</summary>
    private static string LinkOf(string path, Pattern pattern, string? link, string? linkBase)
    {
        string recursive = pattern.RecursiveDir(path);
        if (link is { Length: > 0 })
        {
            link = link.Replace("%(RecursiveDir)", recursive, StringComparison.OrdinalIgnoreCase)
                .Replace("%(Filename)", Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)
                .Replace("%(Extension)", Path.GetExtension(path), StringComparison.OrdinalIgnoreCase);
            if (!link.Contains("%(")) return Unescape(link);
        }
        return $"{linkBase}/{recursive}/{Path.GetFileName(path)}";
    }

    /// <summary>
    /// What the SDK's default globs take: the project's folder without its bin and obj, hidden folders and other projects.
    /// Each file has the type the globs give it, as "Compile Remove" does not hide a file that is not compiled.
    /// </summary>
    private void AddDefaultItems()
    {
        SetThisFile(_path);
        var excluded = Patterns(_properties["DefaultItemExcludes"]).ToList();
        string compiled = Path.GetExtension(_path).ToLowerInvariant() switch { ".vbproj" => ".vb", ".fsproj" => ".fs", _ => ".cs" };
        bool noCompile = IsFalse("EnableDefaultCompileItems"), noResources = IsFalse("EnableDefaultEmbeddedResourceItems"), noOthers = IsFalse("EnableDefaultNoneItems");
        foreach (var file in Walk(_dir, int.MaxValue, defaults: true))
        {
            string extension = Path.GetExtension(file);
            string[] types = extension.Equals(compiled, StringComparison.OrdinalIgnoreCase) ? noCompile ? [] : ["Compile"]
                : extension.Equals(".resx", StringComparison.OrdinalIgnoreCase) ? noResources ? [] : ["EmbeddedResource"]
                : noOthers ? [] : ["None"];
            if (types.Length == 0 || excluded.Any(x => x.IsMatch(file))) continue;
            var entry = _files[file] = new Entry { Found = true };
            entry.Types.UnionWith(types);
        }
    }

    /// <summary>The files under a folder, links not followed; the project's own bin and obj, and those beside other project files, are left out.</summary>
    private IEnumerable<string> Walk(string root, int depth, bool defaults)
    {
        var pending = new Stack<(string Dir, int Depth)>();
        pending.Push((root, depth));
        while (pending.Count > 0)
        {
            var (dir, left) = pending.Pop();
            string[] files, subs;
            try
            {
                files = Directory.GetFiles(dir);
                subs = left > 1 ? Directory.GetDirectories(dir) : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            bool isProject = files.Any(SolutionReader.IsProject);
            // A folder of another project belongs to that project; one the solution does not have would show nowhere.
            if (defaults && isProject && dir != root && files.Any(f => SolutionReader.IsProject(f) && _projects?.Contains(f) != false)) continue;
            foreach (var f in files)
                if (!defaults || !f.EndsWith(".user", StringComparison.OrdinalIgnoreCase)) yield return f; // Visual Studio's own settings
            foreach (var sub in subs)
            {
                string name = Path.GetFileName(sub);
                if (isProject && name.ToLowerInvariant() is "bin" or "obj") continue;
                if (defaults && (name.StartsWith('.') || name.ToLowerInvariant() is "node_modules" or "testresults")) continue;
                if (FolderFiles.IsLink(sub)) continue;
                pending.Push((sub, left - 1));
            }
        }
    }

    // ---------------------------------------------------------------- patterns

    /// <summary>A path of an item, or a pattern with *, ? and ** under a fixed folder.</summary>
    private sealed record Pattern(string? Exact, string Base, Regex? Matcher, int Depth)
    {
        public bool IsMatch(string path)
        {
            if (Exact is not null) return FolderFiles.PathComparer.Equals(Exact, path);
            return Under(path) is { } rest && Matcher!.IsMatch(rest);
        }

        private string? Under(string path)
        {
            var kind = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            string prefix = WithSeparator(Base);
            return path.StartsWith(prefix, kind) ? path[prefix.Length..].Replace('\\', '/') : null;
        }

        /// <summary>MSBuild's %(RecursiveDir): the folders under the fixed part of a pattern with "**".</summary>
        public string RecursiveDir(string path) =>
            Depth == int.MaxValue && Under(path) is { } rest && rest.LastIndexOf('/') is >= 0 and var slash ? rest[..(slash + 1)] : "";
    }

    /// <summary>The paths and patterns of an Include, Exclude or Remove, separated by ";"; those not understood are left out.</summary>
    private IEnumerable<Pattern> Patterns(string? spec)
    {
        if (string.IsNullOrWhiteSpace(spec)) yield break;
        foreach (var raw in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Contains("@(") || raw.Contains("%(") || Evaluate(raw) is not { } evaluated) continue;
            // A property can hold several, as DefaultItemExcludes does.
            foreach (var one in evaluated.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (PatternOf(one) is { } pattern) yield return pattern;
        }
    }

    private Pattern? PatternOf(string text)
    {
        if (text.IndexOfAny(['*', '?']) < 0)
            return SolutionReader.Resolve(_dir, Unescape(text)) is { } file ? new Pattern(file, "", null, 0) : null;
        string normalized = text.Replace('\\', '/');
        int slash = normalized.LastIndexOf('/', normalized.IndexOfAny(['*', '?']));
        // "/*" is the root folder, not the project's.
        string fixedPart = slash < 0 ? "." : normalized[..(slash + 1)];
        if (SolutionReader.Resolve(_dir, Unescape(fixedPart)) is not { } folder) return null;
        var parts = Unescape(normalized[(slash + 1)..]).Split('/', StringSplitOptions.RemoveEmptyEntries);
        var regex = new System.Text.StringBuilder("^");
        for (int i = 0; i < parts.Length; i++)
        {
            bool last = i == parts.Length - 1;
            if (parts[i] == "**") regex.Append(last ? ".*" : "(?:[^/]+/)*");
            else regex.Append(Regex.Escape(parts[i]).Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]")).Append(last ? "" : "/");
        }
        // Without backtracking: a pattern from a file must not take forever.
        var options = RegexOptions.CultureInvariant | RegexOptions.NonBacktracking | (OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : 0);
        try { return new Pattern(null, Path.TrimEndingDirectorySeparator(folder), new Regex(regex.Append('$').ToString(), options), parts.Contains("**") ? int.MaxValue : parts.Length); }
        catch (Exception ex) when (ex is NotSupportedException or ArgumentException) { return null; } // too large
    }

    /// <summary>The files of a pattern; a path without wildcards is taken as it is, whether it exists is seen in the end.</summary>
    private IEnumerable<(string File, bool Found)> Found(Pattern pattern)
    {
        if (pattern.Exact is { } exact) { yield return (exact, false); yield break; }
        if (!Directory.Exists(pattern.Base)) yield break;
        foreach (var file in Walk(pattern.Base, pattern.Depth, defaults: false))
            if (pattern.IsMatch(file)) yield return (file, true);
    }

    /// <summary>MSBuild's %28 for "(" and the like, which Visual Studio writes into paths.</summary>
    private static string Unescape(string text) => text.Contains('%') ? Uri.UnescapeDataString(text) : text;
}
