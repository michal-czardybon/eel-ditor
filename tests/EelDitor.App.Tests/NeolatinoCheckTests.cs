using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

namespace EelDitor.App.Tests;

/// <summary>
/// Runs <c>neo.py check</c> of the neolatino-translator skill on the Neolatino texts, so that a new mistake fails the tests.
/// Skipped where the skill or the file is not present. It finds unknown words and wrong accents, not grammar or meaning.
/// </summary>
public class NeolatinoCheckTests
{
    private static readonly string Script = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ".claude", "skills", "neolatino-translator", "scripts", "neo.py");

    // The sources, not the build output: tests are often built into a separate artifacts folder.
    private static string Repository([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", ".."));

    private static string AppTexts => Path.Combine(Repository(), "src", "EelDitor.App", "Lang", "neolatino.json");

    private sealed class AppFactAttribute : FactAttribute
    {
        public AppFactAttribute()
        {
            if (!File.Exists(Script)) Skip = "The neolatino-translator skill is not installed.";
        }
    }

    [AppFact]
    public void Interface_PassesCheck() => Check(AppTexts);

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
                     "--allow", Path.Combine(Repository(), "tools", "neolatino-allow.txt"),
                 })
            start.ArgumentList.Add(arg);

        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        Assert.True(process.ExitCode == 0,
            $"neo.py check: {file}\n{output}{errors.Result}\n" +
            "Fix the translation. Only a correct loanword, name or phrase goes to tools/neolatino-allow.txt.");
    }
}
