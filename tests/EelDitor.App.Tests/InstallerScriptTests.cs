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
