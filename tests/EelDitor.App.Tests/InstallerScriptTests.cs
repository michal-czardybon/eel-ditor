using System.Runtime.CompilerServices;

namespace EelDitor.App.Tests;

/// <summary>The Inno Setup script.</summary>
public class InstallerScriptTests
{
    private static string Script([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "installer", "EelDitor.iss"));

    /// <summary>
    /// Inno Setup reads a script without a BOM as ANSI: the Polish task texts showed as "OtwĂłrz" in the installer.
    /// </summary>
    [Fact]
    public void Script_WithNonAsciiText_IsUtf8WithBom()
    {
        byte[] bytes = File.ReadAllBytes(Script());
        Assert.Contains(bytes, b => b >= 0x80); // the Polish messages are in the script
        Assert.True(bytes is [0xEF, 0xBB, 0xBF, ..], "installer/EelDitor.iss must start with a UTF-8 BOM");
    }

    /// <summary>
    /// Every folder has one command: a repository the Git one, any other the folder's ("%1\." : a drive's root ends with a
    /// backslash). The menu extension hides the other one, so both need a state handler that the extension knows.
    /// </summary>
    [Theory]
    [InlineData("EelDitorFolder", "OpenFolderVerb", "--solution=", "FolderMenuClsid", "FolderMenuClass")]
    [InlineData("EelDitorGit", "OpenGitVerb", "--git=", "GitMenuClsid", "GitMenuClass")]
    public void Script_AddsOneCommand_ToEachFoldersMenu(string key, string verb, string argument, string clsid, string nativeClass)
    {
        string[] script = File.ReadAllLines(Script());
        string[] lines = script.Where(l => l.Contains($@"Directory\shell\{key}""") || l.Contains($@"Directory\shell\{key}\command""")).ToArray();
        Assert.All(lines, l => Assert.EndsWith("Tasks: contextmenu", l));
        Assert.Contains(lines, l => l.Contains($"{{cm:{verb}}}") && l.Contains("uninsdeletekey"));
        Assert.Contains(lines, l => l.Contains(@"\command""") && l.Contains($@"""""{argument}%1\."""""));
        Assert.Contains(lines, l => l.Contains("\"CommandStateHandler\"") && l.Contains($"{{#{clsid}}}"));
        Assert.Contains(script, l => l.Contains($@"CLSID\{{#{clsid}}}\InprocServer32") && l.Contains("{#GitMenuDll}"));

        AssertSameClass(script, clsid, nativeClass);
    }

    /// <summary>The same class in the script and in the extension.</summary>
    private static void AssertSameClass(string[] script, string clsid, string nativeClass)
    {
        string defined = script.Single(l => l.StartsWith($"#define {clsid} ")).Split('"')[1].Trim('{', '}');
        string source = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(Script())!, "windows", "GitContextMenu.cpp")).Single(l => l.Contains($"CLSID {nativeClass} ="));
        var parts = System.Text.RegularExpressions.Regex.Matches(source, "0x([0-9a-f]+)").Select(m => Convert.ToUInt32(m.Groups[1].Value, 16)).ToArray();
        Assert.Equal(new Guid(defined), new Guid(parts[0], (ushort)parts[1], (ushort)parts[2], (byte)parts[3], (byte)parts[4],
            (byte)parts[5], (byte)parts[6], (byte)parts[7], (byte)parts[8], (byte)parts[9], (byte)parts[10]));
    }

    /// <summary>
    /// Comparing two selected folders (or files): the extension is the command, for folders and for files, with its texts in
    /// the registry. The key it reads them from is its own class.
    /// </summary>
    [Fact]
    public void Script_AddsTheCompareCommand_OfFoldersAndFiles()
    {
        string[] script = File.ReadAllLines(Script());
        foreach (string of in new[] { "Directory", "*" })
        {
            string[] lines = script.Where(l => l.Contains($@"Classes\{of}\shell\EelDitorCompare""")).ToArray();
            Assert.All(lines, l => Assert.EndsWith("Tasks: contextmenu", l));
            Assert.Contains(lines, l => l.Contains("\"ExplorerCommandHandler\"") && l.Contains("{#CompareMenuClsid}"));
            Assert.Contains(lines, l => l.Contains("\"MultiSelectModel\"") && l.Contains("\"Player\""));
            Assert.Contains(lines, l => l.Contains("uninsdeletekey"));
        }
        Assert.Contains(script, l => l.Contains(@"CLSID\{#CompareMenuClsid}\InprocServer32") && l.Contains("{#GitMenuDll}"));
        AssertSameClass(script, "CompareMenuClsid", "CompareMenuClass");
        string guid = script.Single(l => l.StartsWith("#define CompareMenuClsid ")).Split('"')[1].Trim('{', '}');
        string native = File.ReadAllText(Path.Combine(Path.GetDirectoryName(Script())!, "windows", "GitContextMenu.cpp"));
        Assert.Contains($@"CLSID\\{{{guid}}}", native);
        foreach (string name in new[] { "TitleOne", "TitleTwo" })
        {
            Assert.Contains(script, l => l.Contains($"ValueName: \"{name}\""));
            Assert.Contains($"L\"{name}\"", native);
        }
    }

    /// <summary>
    /// Explorer keeps the Git menu extension loaded: replacing it under the same name made every update ask for a
    /// restart of the computer. Each build of it has a file name of its own, and nothing waits for a restart.
    /// </summary>
    [Fact]
    public void Script_NeverNeedsARestart()
    {
        string[] lines = File.ReadAllLines(Script()).Where(l => !l.TrimStart().StartsWith(';')).ToArray();
        Assert.DoesNotContain(lines, l => l.Contains("restartreplace", StringComparison.OrdinalIgnoreCase)
            || l.Contains("uninsrestartdelete", StringComparison.OrdinalIgnoreCase)
            || l.Contains("AlwaysRestart", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(lines, l => l.StartsWith("#define GitMenuDll ") && l.Contains("GetSHA1OfFile(GitMenuSource)"));
        Assert.Contains(lines, l => l.StartsWith("Source: \"{#GitMenuSource}\"") && l.Contains("DestName: \"{#GitMenuDll}\""));
        Assert.Contains(lines, l => l.Contains("InprocServer32") && l.Contains("{app}\\{#GitMenuDll}"));
    }
}
