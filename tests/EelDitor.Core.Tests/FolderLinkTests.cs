using System.Diagnostics;
using EelDitor.Core.Files;
using EelDitor.Core.Search;

namespace EelDitor.Core.Tests;

/// <summary>
/// Folders with links (junctions) in them: one to a folder above made a walk endless (opening a solution hung),
/// one to a folder elsewhere took its files in (a "Replace in files" changed them).
/// </summary>
public sealed class FolderLinkTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "EelDitor.LinkTests", Guid.NewGuid().ToString("N"));

    public FolderLinkTests() => Directory.CreateDirectory(_root);

    private readonly List<string> _links = [];

    public void Dispose()
    {
        // The junctions first (removing a junction leaves its target), so that deleting does not follow them.
        foreach (var link in _links)
            try { Directory.Delete(link); } catch (IOException) { }
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private bool Junction(string link, string target)
    {
        _links.Add(link);
        var p = Process.Start(new ProcessStartInfo(Executables.System("cmd.exe")) { ArgumentList = { "/c", "mklink", "/J", link, target }, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
        p!.WaitForExit();
        return p.ExitCode == 0;
    }

    [Fact]
    public async Task WalksOfAFolder_DoNotGoThroughLinks()
    {
        if (!OperatingSystem.IsWindows()) return;
        string project = Path.Combine(_root, "project"), elsewhere = Path.Combine(_root, "elsewhere");
        Directory.CreateDirectory(Path.Combine(project, "src"));
        Directory.CreateDirectory(elsewhere);
        File.WriteAllText(Path.Combine(project, "p.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        File.WriteAllText(Path.Combine(project, "src", "a.cs"), "needle");
        File.WriteAllText(Path.Combine(elsewhere, "secret.txt"), "needle");
        Assert.True(Junction(Path.Combine(project, "src", "loop"), project));
        Assert.True(Junction(Path.Combine(project, "out"), elsewhere));

        var reading = Task.Run(() => SolutionReader.Read(Path.Combine(project, "p.csproj")));
        Assert.True(await Task.WhenAny(reading, Task.Delay(10_000)) == reading, "reading the project did not end");
        var files = reading.Result.Files().Select(f => Path.GetFileName(f.Path!)).ToList();
        Assert.Contains("a.cs", files);
        Assert.DoesNotContain("secret.txt", files);

        var found = new List<string>();
        var search = FileSearch.SearchAsync(new FileSearchOptions(project), new SearchOptions("needle"), _ => null,
            hits => { lock (found) found.AddRange(hits.Select(h => h.FilePath!)); }, CancellationToken.None);
        Assert.True(await Task.WhenAny(search, Task.Delay(10_000)) == search, "the search did not end");
        Assert.Equal([Path.Combine(project, "src", "a.cs")], found.Distinct());

        Assert.DoesNotContain(FolderFiles.Enumerate(project), f => f.EndsWith("secret.txt", StringComparison.Ordinal));
    }
}
