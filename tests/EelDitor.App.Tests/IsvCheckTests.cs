using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace EelDitor.App.Tests;

/// <summary>
/// Runs <c>isv.py check</c> of the isv-translator skill on the Interslavic texts, so that a new mistake fails the tests.
/// Skipped where the skill or the file is not present. It finds spelling, unknown words and some grammar, not meaning.
/// </summary>
public class IsvCheckTests
{
    private static readonly string Script = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".claude", "skills", "isv-translator", "scripts", "isv.py");

    // The sources, not the build output: tests are often built into a separate artifacts folder.
    private static string Repository([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));

    private static string AppTexts => Path.Combine(Repository(), "src", "EelDitor.App", "Lang", "isv.json");

    private static string SiteTexts =>
        Environment.GetEnvironmentVariable("EELDITOR_SITE_ISV") ??
        Path.GetFullPath(Path.Combine(Repository(), "..", "..", "carbon.voyage", "resources", "eel-ditor", "isv.js"));

    private sealed class AppFactAttribute : FactAttribute
    {
        public AppFactAttribute()
        {
            if (!File.Exists(Script)) Skip = "The isv-translator skill is not installed.";
        }
    }

    private sealed class SiteFactAttribute : FactAttribute
    {
        public SiteFactAttribute()
        {
            if (!File.Exists(Script)) Skip = "The isv-translator skill is not installed.";
            else if (!File.Exists(SiteTexts)) Skip = "The website translation is not here (EELDITOR_SITE_ISV).";
        }
    }

    [AppFact]
    public void Interface_PassesCheck() => Check(AppTexts);

    [SiteFact]
    public void Website_PassesCheck() => Check(SiteTexts);

    private static void Check(string file)
    {
        var start = new ProcessStartInfo(OperatingSystem.IsWindows() ? "py" : "python3")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var arg in new[]
                 {
                     "-X", "utf8", Script, "check", "--file", file,
                     "--allow", Path.Combine(Repository(), "tools", "isv-allow.txt"),
                 })
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0,
            $"isv.py check: {file}\n{output}{errors.Result}\n" +
            "Fix the translation. Only a correct loanword, name or phrase goes to tools/isv-allow.txt.");
    }
}
