using EelDitor.Core.Files;
using EelDitor.Core.Git;

namespace EelDitor.Core.Tests;

/// <summary>Solutions and projects read as Solution Explorer shows them; the files of a dropped folder.</summary>
public class SolutionReaderTests
{
    private static string NewDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Write(string dir, string relative, string text = "x")
    {
        string path = Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static string Shape(SolutionNode node, string indent = "") =>
        indent + node.Kind + " " + node.Name + "\n" + string.Concat(node.Children.Select(c => Shape(c, indent + "  ")));

    [Fact]
    public void PathsOnAnotherComputer_AreLeftOut_SoOpeningASolutionConnectsNowhere()
    {
        // Windows connects to \\server\… as soon as it is looked at, and offers the user's sign-in.
        string dir = NewDir();
        string solution = Write(dir, "S.sln", """
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Far", "\\nonexistent.invalid\share\Far.csproj", "{11111111-1111-1111-1111-111111111111}"
            EndProject
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Near", "Near\Near.csproj", "{22222222-2222-2222-2222-222222222222}"
            	ProjectSection(SolutionItems) = preProject
            		\\nonexistent.invalid\share\notes.md = \\nonexistent.invalid\share\notes.md
            	EndProjectSection
            EndProject
            """);
        Write(dir, "Near/Near.csproj", """
            <Project>
              <ItemGroup>
                <Compile Include="Here.cs" />
                <Compile Include="\\nonexistent.invalid\share\There.cs" />
                <Compile Include="//nonexistent.invalid/share/**/*.cs" />
              </ItemGroup>
            </Project>
            """);
        Write(dir, "Near/Here.cs");
        Write(dir, "S.slnx", """
            <Solution>
              <Project Path="\\nonexistent.invalid\share\Far.csproj" />
              <File Path="//nonexistent.invalid/share/readme.md" />
            </Solution>
            """);

        string shape = Shape(SolutionReader.Read(solution));
        Assert.Contains("File Here.cs", shape);
        Assert.Contains("Project Far", shape);
        Assert.DoesNotContain("There.cs", shape);
        Assert.DoesNotContain("notes.md", shape);
        var slnx = SolutionReader.Read(Path.Combine(dir, "S.slnx"));
        Assert.DoesNotContain("readme.md", Shape(slnx));
        Assert.All(slnx.Children, c => Assert.Null(c.Path));
    }

    [Theory] // the same on Windows, macOS and Linux
    [InlineData("//server-a/share/a.cs", "/tmp/work", true)]
    [InlineData(@"\\server-a\share\a.cs", "/tmp/work", true)]
    [InlineData(@"\\server-a\share\a.cs", @"C:\work", true)]
    [InlineData(@"\/server-a/share/a.cs", @"C:\work", true)]
    [InlineData("//server-a/share/a.cs", "//server-b/share/dir", true)]
    [InlineData(@"\\server-a\other\a.cs", @"\\server-a\share\dir", true)]
    [InlineData(@"\\server-a\share\a.cs", null, true)]
    // A server without a share is another computer too, and "UNC" of the long form is not a server's share.
    [InlineData(@"\\server-a", @"C:\work", true)]
    [InlineData(@"\\server-a\", @"C:\work", true)]
    [InlineData("//server-a", "/tmp/work", true)]
    [InlineData(@"\\server-a", @"\\server-a\share", true)]
    [InlineData(@"\\?\UNC\server-a\share\a.cs", @"C:\work", true)]
    [InlineData(@"\\?\UNC\server-a\share\a.cs", @"\\?\UNC\server-b\share", true)]
    [InlineData(@"\\.\UNC\server-a\share\a.cs", @"\\.\UNC\server-b\share", true)]
    [InlineData(@"\\?\UNC\server-a", @"\\?\UNC\server-b", true)]
    [InlineData("//server-a/share/a.cs", "//SERVER-A/share/dir", false)]
    [InlineData(@"\\?\UNC\server-a\share\a.cs", @"\\server-a\share", false)]
    [InlineData(@"\\?\C:\work\a.cs", @"\\?\C:\work", false)]
    [InlineData(@"C:\work\a.cs", @"C:\work", false)]
    [InlineData("/tmp/work/a.cs", "/tmp/work", false)]
    [InlineData("a.cs", null, false)]
    public void OnAnotherComputer(string path, string? baseDirectory, bool expected) =>
        Assert.Equal(expected, FolderFiles.OnAnotherComputer(path, baseDirectory));

    [Fact]
    public void AnSdkProject_HasTheFilesOfItsFolder_WithoutBinObjHiddenFoldersAndOtherProjects_ButWithLinkedFiles()
    {
        string dir = NewDir();
        string project = Write(dir, "App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <Compile Include="..\Shared\Common.cs" Link="Common.cs" />
                <Compile Remove="Old.cs" />
                <PackageReference Include="Something" Version="1.0" />
              </ItemGroup>
            </Project>
            """);
        Write(dir, "App/Program.cs");
        Write(dir, "App/Old.cs");
        Write(dir, "App/Views/Main.cs");
        Write(dir, "App/bin/Debug/App.dll");
        Write(dir, "App/obj/project.assets.json");
        Write(dir, "App/.vs/state");
        Write(dir, "App/Tests/Tests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write(dir, "App/Tests/UnitTest.cs");
        Write(dir, "Shared/Common.cs");

        var node = SolutionReader.Read(project);
        Assert.Equal("""
            Project App
              Folder Views
                File Main.cs
              File Common.cs
              File Program.cs

            """.Replace("\r\n", "\n").Replace('\\', Path.DirectorySeparatorChar), Shape(node));
        Assert.Equal(project, node.Path);
    }

    [Fact]
    public void FilesOutsideTheProjectsFolder_KeepTheirSubfolders_WithoutTheWayThere()
    {
        string dir = NewDir();
        string project = Write(dir, "src/App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <Compile Include="..\..\Common\**\*.cs" />
              </ItemGroup>
            </Project>
            """);
        Write(dir, "src/App/Program.cs");
        Write(dir, "Common/Root.cs");
        Write(dir, "Common/Text/Words.cs");
        Write(dir, "Common/Text/Lines/Breaks.cs");
        Write(dir, "Common/Io/Files.cs");

        // As Visual Studio: the folders under the "**", no "..\..\Common" (user's report).
        Assert.Equal("""
            Project App
              Folder Io
                File Files.cs
              Folder Text
                Folder Lines
                  File Breaks.cs
                File Words.cs
              File Program.cs
              File Root.cs

            """.Replace("\r\n", "\n").Replace('\\', Path.DirectorySeparatorChar), Shape(SolutionReader.Read(project)));
    }

    [Fact]
    public void ALinkedFile_StandsWhereItsLinkSays()
    {
        string dir = NewDir();
        string project = Write(dir, "src/App/App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><Common>..\..\Common</Common></PropertyGroup>
              <ItemGroup>
                <Compile Include="..\..\Common\**\*.cs" Exclude="$(Common)\Io\**" Link="Shared\%(RecursiveDir)%(Filename)%(Extension)" />
                <None Include="..\..\notes.md"><Link>Docs\about.md</Link></None>
                <Content Include="$(Common)\Io\*.txt" LinkBase="Texts" />
                <None Include="..\..\up.md" Link="..\..\Up\up.md" />
              </ItemGroup>
            </Project>
            """);
        Write(dir, "Common/Root.cs");
        Write(dir, "Common/Text/Words.cs");
        Write(dir, "Common/Io/Files.cs");
        Write(dir, "Common/Io/a.txt");
        string notes = Write(dir, "notes.md");
        Write(dir, "up.md");
        Write(dir, "src/App/Docs/own.md");

        var node = SolutionReader.Read(project);
        Assert.Equal("""
            Project App
              Folder Docs
                File about.md
                File own.md
              Folder Shared
                Folder Text
                  File Words.cs
                File Root.cs
              Folder Texts
                File a.txt
              Folder Up
                File up.md

            """.Replace("\r\n", "\n"), Shape(node));
        Assert.Equal(notes, node.Files().Single(f => f.Name == "about.md").Path);
        Assert.Equal(["own.md"], node.Files().Where(f => !f.Linked).Select(f => f.Name));
    }

    [Fact]
    public void AProjectsFolders_AreAllShown_WhateverTheirNames()
    {
        // "packages", and "bin" below the project's own, were left out (user's report: not all files appear).
        string dir = NewDir();
        string project = Write(dir, "App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write(dir, "bin/Debug/App.dll");
        Write(dir, "obj/App.json");
        Write(dir, "packages/Package.cs");
        Write(dir, "Tools/bin/run.cs");
        Assert.Equal(["Package.cs", "run.cs"], SolutionReader.Read(project).Files().Select(f => f.Name));
    }

    [Fact]
    public void AFolderWithAProjectTheSolutionDoesNotHave_StaysInTheProjectAroundIt()
    {
        string dir = NewDir();
        Write(dir, "App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write(dir, "App/Tests/Tests.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write(dir, "App/Tests/Test.cs");
        Write(dir, "App/Samples/Sample.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write(dir, "App/Samples/Sample.cs");
        Write(dir, "App/Samples/obj/made.cs");
        string sln = Write(dir, "All.slnx", """
            <Solution>
              <Project Path="App/App.csproj" />
              <Project Path="App/Tests/Tests.csproj" />
            </Solution>
            """);
        Assert.Equal("""
            Solution All
              Project App
                Folder Samples
                  File Sample.cs
                  File Sample.csproj
              Project Tests
                File Test.cs

            """.Replace("\r\n", "\n"), Shape(SolutionReader.Read(sln)));
    }

    [Fact]
    public void RemoveAndTheDefaultItems_AreFollowedInTheirOrderAndByType()
    {
        string dir = NewDir();
        string project = Write(dir, "App.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><DefaultItemExcludes>$(DefaultItemExcludes);drafts\**</DefaultItemExcludes></PropertyGroup>
              <ItemGroup>
                <Compile Remove="Old\**" />
                <EmbeddedResource Remove="Old\**" />
                <None Remove="Old\**" />
                <Compile Include="Old\Kept.cs" />
                <Content Include="data.json" />
                <None Remove="data.json" />
                <Compile Remove="Only.txt" />
                <Compile Remove="Net48.cs" Condition="'$(TargetFramework)' != 'net48'" />
                <None Include="secret.txt" Visible="false" />
              </ItemGroup>
              <Target Name="AfterBuild"><ItemGroup><Built Include="..\**\*.*" /></ItemGroup></Target>
            </Project>
            """);
        foreach (var file in new[] { "Old/Gone.cs", "Old/deep/Gone.txt", "Old/Kept.cs", "data.json", "Only.txt", "Net48.cs", "secret.txt", "drafts/d.md" })
            Write(dir, file);
        Assert.Equal(["Kept.cs", "data.json", "Net48.cs", "Only.txt"], SolutionReader.Read(project).Files().Select(f => f.Name));
        File.WriteAllText(project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><EnableDefaultItems>false</EnableDefaultItems></PropertyGroup>
              <ItemGroup><Compile Include="O*\Kept.cs" /></ItemGroup>
            </Project>
            """);
        Assert.Equal(["Kept.cs"], SolutionReader.Read(project).Files().Select(f => f.Name));
    }

    [Fact]
    public void ImportedFiles_BringTheirItems_AndASharedProjectHasItsOwn()
    {
        string dir = NewDir();
        Write(dir, "Directory.Build.props", """
            <Project>
              <PropertyGroup><Rules>$(MSBuildThisFileDirectory)rules\</Rules></PropertyGroup>
              <ItemGroup><AdditionalFiles Include="$(Rules)style.json" Link="Properties\style.json" /></ItemGroup>
            </Project>
            """);
        Write(dir, "rules/style.json");
        const string shared = """<Import Project="..\Shared\Shared.projitems" Label="Shared" />""";
        Write(dir, "App/App.csproj", $"""
            <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <Import Project="$(MSBuildToolsPath)\Microsoft.CSharp.targets" />
              {shared}
              <ItemGroup>
                <Compile Include="Main%281%29.cs" />
                <None Include="$(SolutionDir)readme.txt" />
                <None Include="$(Unknown)other.txt" />
              </ItemGroup>
            </Project>
            """);
        Write(dir, "App/Main(1).cs");
        Write(dir, "readme.txt");
        Write(dir, "other.txt");
        Write(dir, "Shared/Shared.shproj", """<Project><Import Project="Shared.projitems" Label="Shared" /></Project>""");
        Write(dir, "Shared/Shared.projitems", """
            <Project><ItemGroup><Compile Include="$(MSBuildThisFileDirectory)Code\Common.cs" /></ItemGroup></Project>
            """);
        Write(dir, "Shared/Code/Common.cs");
        string sln = Write(dir, "All.slnx", """<Solution><Project Path="App/App.csproj" /><Project Path="Shared/Shared.shproj" /></Solution>""");
        Assert.Equal("""
            Solution All
              Project App
                Folder Properties
                  File style.json
                File Main(1).cs
                File readme.txt
              Project Shared
                Folder Code
                  File Common.cs
                Folder Properties
                  File style.json

            """.Replace("\r\n", "\n"), Shape(SolutionReader.Read(sln)));
        // Without the shared project in the solution its files are the project's.
        File.WriteAllText(sln, """<Solution><Project Path="App/App.csproj" /></Solution>""");
        Assert.Contains(SolutionReader.Read(sln).Files(), f => f.Name == "Common.cs");
    }

    [Fact]
    public void ACppProject_IsShownByItsFilters()
    {
        string dir = NewDir();
        string project = Write(dir, "build/vs/Game.vcxproj", """
            <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <ItemGroup>
                <ClCompile Include="..\..\src\main.cpp" />
                <ClCompile Include="..\..\src\net\socket.cpp" />
                <ClInclude Include="..\..\src\main.h" />
              </ItemGroup>
            </Project>
            """);
        Write(dir, "build/vs/Game.vcxproj.filters", """
            <Project xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <ItemGroup>
                <Filter Include="Source Files"><UniqueIdentifier>{1}</UniqueIdentifier></Filter>
                <Filter Include="Source Files\Net"><UniqueIdentifier>{2}</UniqueIdentifier></Filter>
              </ItemGroup>
              <ItemGroup>
                <ClCompile Include="..\..\src\main.cpp"><Filter>Source Files</Filter></ClCompile>
                <ClCompile Include="..\..\src\net\socket.cpp"><Filter>Source Files\Net</Filter></ClCompile>
              </ItemGroup>
            </Project>
            """);
        foreach (var file in new[] { "src/main.cpp", "src/net/socket.cpp", "src/main.h" }) Write(dir, file);
        Assert.Equal("""
            Project Game
              Folder Source Files
                Folder Net
                  File socket.cpp
                File main.cpp
              File main.h

            """.Replace("\r\n", "\n"), Shape(SolutionReader.Read(project)));
    }

    [Fact]
    public void AnOldStyleProject_ListsItsFiles()
    {
        string dir = NewDir();
        string project = Write(dir, "Old/Old.vcxproj", """
            <?xml version="1.0" encoding="utf-8"?>
            <Project DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
              <ItemGroup Label="ProjectConfigurations">
                <ProjectConfiguration Include="Debug|Win32" />
              </ItemGroup>
              <ItemGroup>
                <ClCompile Include="src\main.cpp" />
                <ClInclude Include="src\main.h;src\missing.h" />
                <None Include="docs\*.md" />
                <Text Include="$(SolutionDir)readme.txt" />
              </ItemGroup>
            </Project>
            """);
        Write(dir, "Old/src/main.cpp");
        Write(dir, "Old/src/main.h");
        Write(dir, "Old/src/not-listed.cpp");
        Write(dir, "Old/docs/a.md");
        Write(dir, "Old/docs/b.md");

        Assert.Equal("""
            Project Old
              Folder docs
                File a.md
                File b.md
              Folder src
                File main.cpp
                File main.h

            """.Replace("\r\n", "\n"), Shape(SolutionReader.Read(project)));
    }

    [Fact]
    public void ASln_HasItsProjectsInTheirSolutionFolders_AndItsSolutionItems()
    {
        string dir = NewDir();
        Write(dir, "src/Lib/Lib.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write(dir, "src/Lib/Lib.cs");
        Write(dir, "README.md");
        string sln = Write(dir, "All.sln", """
            Microsoft Visual Studio Solution File, Format Version 12.00
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Lib", "src\Lib\Lib.csproj", "{11111111-1111-1111-1111-111111111111}"
            EndProject
            Project("{9A19103F-16F7-4668-BE54-9A1E7A4F7556}") = "Gone", "src\Gone\Gone.csproj", "{33333333-3333-3333-3333-333333333333}"
            EndProject
            Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "Libraries", "Libraries", "{22222222-2222-2222-2222-222222222222}"
            EndProject
            Project("{2150E333-8FDC-42A3-9474-1A3956D46DE8}") = "Solution Items", "Solution Items", "{44444444-4444-4444-4444-444444444444}"
            	ProjectSection(SolutionItems) = preProject
            		README.md = README.md
            	EndProjectSection
            EndProject
            Global
            	GlobalSection(NestedProjects) = preSolution
            		{11111111-1111-1111-1111-111111111111} = {22222222-2222-2222-2222-222222222222}
            	EndGlobalSection
            EndGlobal
            """);

        Assert.Equal("""
            Solution All
              SolutionFolder Libraries
                Project Lib
                  File Lib.cs
              SolutionFolder Solution Items
                File README.md
              Project Gone

            """.Replace("\r\n", "\n"), Shape(SolutionReader.Read(sln)));
    }

    [Fact]
    public void ASlnx_HasItsFoldersProjectsAndFiles()
    {
        string dir = NewDir();
        Write(dir, "src/App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        Write(dir, "src/App/Program.cs");
        Write(dir, "Directory.Build.props");
        string slnx = Write(dir, "All.slnx", """
            <Solution>
              <Folder Name="/Solution Items/">
                <File Path="Directory.Build.props" />
              </Folder>
              <Folder Name="/src/" />
              <Folder Name="/src/apps/">
                <Project Path="src/App/App.csproj" />
              </Folder>
            </Solution>
            """);

        Assert.Equal("""
            Solution All
              SolutionFolder Solution Items
                File Directory.Build.props
              SolutionFolder src
                SolutionFolder apps
                  Project App
                    File Program.cs

            """.Replace("\r\n", "\n"), Shape(SolutionReader.Read(slnx)));
    }

    [Theory]
    [InlineData("a.sln", true)]
    [InlineData("a.SLNX", true)]
    [InlineData("a.csproj", true)]
    [InlineData("a.vcxproj", true)]
    [InlineData("a.proj", false)]
    [InlineData("a.txt", false)]
    public void WhatCanBeReadAsASolution(string file, bool expected) => Assert.Equal(expected, SolutionReader.CanRead(file));

    [Fact]
    public async Task AFolder_OutsideGit_HasItsFilesWithSubfolders_WithoutHiddenFolders()
    {
        string dir = NewDir();
        Write(dir, "a.txt");
        Write(dir, "sub/deeper/b.md");
        Write(dir, ".hidden/c.txt");
        var files = await FolderFiles.ListAsync(dir);
        Assert.Equal([Path.Combine(dir, "a.txt"), Path.Combine(dir, "sub", "deeper", "b.md")], files);
    }

    [Fact]
    public async Task AFolder_InGit_LeavesOutWhatGitIgnores()
    {
        if (!GitService.IsAvailable) return;
        string dir = NewDir();
        Assert.Equal(0, (await GitService.Run(dir, ["init", "-q"], CancellationToken.None)).ExitCode);
        Write(dir, ".gitignore", "bin/\n");
        Write(dir, "src/a.cs");
        Write(dir, "bin/a.dll");
        var files = await FolderFiles.ListAsync(Path.Combine(dir));
        Assert.Equal([Path.Combine(dir, ".gitignore"), Path.Combine(dir, "src", "a.cs")], files);
        // A subfolder: only its own files.
        Assert.Equal([Path.Combine(dir, "src", "a.cs")], await FolderFiles.ListAsync(Path.Combine(dir, "src")));
    }
}
