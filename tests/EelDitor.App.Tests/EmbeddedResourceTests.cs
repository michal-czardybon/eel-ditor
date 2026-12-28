using System.Runtime.CompilerServices;
using System.Xml.Linq;
using EelDitor.App.Services;

namespace EelDitor.App.Tests;

public class EmbeddedResourceTests
{
    [Fact]
    public void TheLanguagesGrammarsAndCharacterNames_AreEmbedded_UnderTheNamesTheCodeReads()
    {
        // Reported by a macOS user: the project's resource paths had Windows backslashes, a build on a Mac embedded
        // nothing, and the menus showed their keys (Menu.File) instead of words.
        var names = typeof(Loc).Assembly.GetManifestResourceNames();
        foreach (var name in new[]
                 {
                     "EelDitor.App.Lang.pl.json", "EelDitor.App.Lang.en.json", "EelDitor.App.Lang.isv.json", "EelDitor.App.Lang.isv-Cyrl.json",
                     "EelDitor.App.Lang.neolatino.json", "EelDitor.App.Lang.folkspraak.json",
                     "EelDitor.App.Syntax.avcode.tmLanguage.json", "EelDitor.App.Assets.unicode-names.txt",
                 })
            Assert.Contains(name, names);
    }

    [Fact]
    public void EveryEmbeddedResource_HasItsNameSetInTheProject_NotTakenFromThePath()
    {
        // Reported by a macOS user: a build started from a symbolic link (/tmp) embedded EelDitor.App.en.json instead of
        // EelDitor.App.Lang.en.json. That build cannot be repeated on Windows, so the project file itself is checked.
        var project = Path.Combine(Path.GetDirectoryName(ThisFile())!, "..", "..", "src", "EelDitor.App", "EelDitor.App.csproj");
        var resources = XDocument.Load(project).Descendants("EmbeddedResource").ToList();
        Assert.NotEmpty(resources);
        Assert.All(resources, r =>
        {
            var folder = ((string)r.Attribute("Include")!).Split('/')[0];
            Assert.Equal($"$(RootNamespace).{folder}.%(Filename)%(Extension)", (string?)r.Attribute("LogicalName"));
        });
    }

    private static string ThisFile([CallerFilePath] string path = "") => path;
}
