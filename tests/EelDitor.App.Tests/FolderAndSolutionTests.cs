using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Files;
using EelDitor.Core.Git;

namespace EelDitor.App.Tests;

/// <summary>A folder dropped onto the window; the window of a Visual Studio solution or project.</summary>
public class FolderAndSolutionTests
{
    private static string NewDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Write(string dir, string relative, string text = "x\n")
    {
        string path = Path.Combine(dir, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static MainWindow Open(string settingsDir, params string[] args)
    {
        SettingsStore.UseDirectory(settingsDir);
        var w = new MainWindow(new AppSettings(), args);
        w.Show();
        Until(() => w.StartupCompleted);
        return w;
    }

    private static void Until(Func<bool> done, Func<string>? what = null, int seconds = 30)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
        Assert.True(done(), "timed out: " + what?.Invoke());
    }

    private static IReadOnlyList<EditorDocument> Docs(MainWindow w) => ((OpenFilesModel)w.DataContext!).Documents;

    private static EditorDocument? Active(MainWindow w) => ((OpenFilesModel)w.DataContext!).Active;

    /// <summary>Answers the dialogs with the buttons of these names, in order, and keeps their messages.</summary>
    private sealed class Answers : IDisposable
    {
        private readonly Queue<string> _buttons;
        public List<string> Messages { get; } = [];

        public Answers(params string[] buttons)
        {
            _buttons = new Queue<string>(buttons);
            Dialogs.DialogOpened += Opened;
        }

        private void Opened(Window dialog) => Dispatcher.UIThread.Post(() =>
        {
            Messages.Add(string.Join("\n", dialog.GetVisualDescendants().OfType<SelectableTextBlock>().Select(t => t.Text)));
            string wanted = _buttons.Count > 0 ? _buttons.Dequeue() : "";
            var button = dialog.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Content as string == wanted);
            if (button is null) dialog.Close();
            else button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        });

        public void Dispose() => Dialogs.DialogOpened -= Opened;
    }

    // User's decision: files opened in bulk would soon make the main window a browser of the whole disk.
    [AvaloniaFact]
    public void ADroppedFolder_OpensAWindowOfItsOwn_AndNoFilesInThisOne()
    {
        string dir = NewDir();
        string file = Write(dir, "a.txt");
        var started = new List<string>();
        var before = MainWindow.StartSolutionWindow;
        MainWindow.StartSolutionWindow = started.Add;
        try
        {
            MainWindow.OpenDroppedFolders([file, dir]);
            Assert.Equal([dir], started);
            // A folder beside files on the command line too.
            started.Clear();
            var w = Open(TestDirs.New(), dir, file);
            Until(() => Active(w)?.FilePath == file);
            Assert.Equal([dir], started);
            Assert.Single(Docs(w));
            w.Close();
        }
        finally { MainWindow.StartSolutionWindow = before; }
        // Alone, it is the start of the folder's window, not of the main one.
        Assert.Equal([SingleInstance.SolutionArgumentPrefix + dir], SingleInstance.FolderAsItsWindow([dir]));
        Assert.Equal([file], SingleInstance.FolderAsItsWindow([file]));
    }

    [AvaloniaFact]
    public void AFolderWindow_RemembersNothing_AndAsksAboutUnsavedText()
    {
        string dir = NewDir();
        string file = Write(dir, "a.txt");
        string settings = TestDirs.New();
        string start = SingleInstance.SolutionArgumentPrefix + dir;
        var w = Open(settings, start);
        Until(() => w.SolutionPanel!.Root is not null);
        w.SolutionPanel!.RequestOpen(w.SolutionPanel.Root!.All().Single(i => i.Name == "a.txt"));
        Until(() => Active(w)?.FilePath == file);
        Active(w)!.Document.Insert(0, "unsaved ");
        bool closed = false;
        w.Closed += (_, _) => closed = true;
        using (var cancel = new Answers(Loc.T("Button.Cancel")))
        {
            w.Close();
            Until(() => cancel.Messages.Count == 1, () => "asked");
            Dispatcher.UIThread.RunJobs();
            Assert.False(closed);
        }
        using (new Answers(Loc.T("Button.DontSave")))
        {
            w.Close();
            Until(() => closed, () => "closed");
        }
        Assert.DoesNotContain("unsaved", File.ReadAllText(file));
        Assert.False(Directory.Exists(Path.Combine(settings, "solutions")));

        var again = Open(settings, start);
        Until(() => again.SolutionPanel!.Root is not null);
        Assert.Empty(Docs(again));
        again.Close();
    }

    [AvaloniaFact]
    public void AnExtraWindow_NamesItsFolderInTheTitle_AndItsModeInABadge_TheMainWindowNeither()
    {
        string dir = NewDir();
        string file = Write(dir, "a.txt");
        string sln = Solution(out _, out _);
        var cases = new (string Args, string? Mode, string? Target)[]
        {
            (file, null, null),
            (SingleInstance.SolutionArgumentPrefix + dir, "Mode.Folder", dir),
            (SingleInstance.SolutionArgumentPrefix + sln, "Mode.Solution", sln),
        };
        foreach (var (args, mode, target) in cases)
        {
            var w = Open(TestDirs.New(), args);
            Assert.Equal(mode is null ? null : Loc.T(mode), w.ModeText);
            Assert.Equal(mode is not null, w.ModeBadge is not null);
            if (target is null) Assert.StartsWith(AppInfo.Name, w.Title);
            else Assert.Equal($"{Path.GetFileName(target)} — {Path.GetDirectoryName(target)} — {AppInfo.Name}", w.Title);
            w.Close();
        }
    }

    // The window remembers no files, so its list of open files was empty at the start (user's report).
    [AvaloniaFact]
    public async Task AGitWindow_HasTheRepositorysTree_InPlaceOfTheOpenFiles_AndStartsOnTheGitTab()
    {
        if (!GitService.IsAvailable) return;
        string dir = NewDir(), second = NewDir();
        string file = Write(dir, "src/a.txt");
        Write(dir, "out/made.txt");
        Write(dir, ".gitignore", "out/\n");
        Write(second, "b.txt");
        foreach (string repository in new[] { dir, second })
            Assert.Equal(0, (await GitService.Run(repository, ["init", "-q"], CancellationToken.None)).ExitCode);
        var w = Open(TestDirs.New(), SingleInstance.GitArgumentPrefix + dir);
        Until(() => w.SolutionPanel?.Root is not null, () => "tree");
        Assert.Same(w.GitTab, w.SideTabs.SelectedItem);
        Assert.Equal(Loc.T("Mode.Git"), w.ModeText);
        var tabs = w.SideTabs.Items.OfType<TabItem>().Where(t => t.IsVisible).Select(t => t.Header as string).ToList();
        Assert.Equal(Loc.T("Side.Folder"), tabs[0]);
        Assert.DoesNotContain(Loc.T("Side.Files"), tabs);
        List<string> Names() => w.SolutionPanel!.Root!.All().Select(i => i.Name).ToList();
        Assert.Contains("a.txt", Names());
        Assert.DoesNotContain("made.txt", Names()); // ignored by git
        // First seen after the files were read, the tree is unfolded as a folder window's.
        w.SideTabs.SelectedIndex = w.SideTabs.Items.IndexOf(w.SideTabs.Items.OfType<TabItem>().First(t => t.IsVisible));
        Until(() => w.SolutionPanel!.Tree.ContainerFromIndex(0) is TreeViewItem { IsExpanded: true }, () => "unfolded");
        w.SolutionPanel!.RequestOpen(w.SolutionPanel.Root!.All().Single(i => i.Name == "a.txt"));
        Until(() => Active(w)?.FilePath == file);

        // Another repository chosen in the Git tab changes the tree too.
        await w.OpenFromOtherInstanceAsync([Path.Combine(second, "b.txt")]);
        var list = w.GitTab.GetLogicalDescendants().OfType<ComboBox>().Single(c => c.Name == "GitRepositories");
        w.SideTabs.SelectedItem = w.GitTab;
        Until(() => list.ItemsSource?.OfType<string>().Contains(second) == true, () => "repositories");
        list.SelectedItem = second;
        Until(() => Names().Contains("b.txt"), () => string.Join(", ", Names()));
        Assert.DoesNotContain("a.txt", Names());
        w.Close();
    }

    private static string Solution(out string program, out string readme)
    {
        string dir = NewDir();
        Write(dir, "src/App/App.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        program = Write(dir, "src/App/Program.cs", "class Program {}\n");
        Write(dir, "src/App/bin/App.dll");
        readme = Write(dir, "README.md", "# All\n");
        return Write(dir, "All.slnx", """
            <Solution>
              <Folder Name="/Solution Items/">
                <File Path="README.md" />
              </Folder>
              <Project Path="src/App/App.csproj" />
            </Solution>
            """);
    }

    // The tree was read once: a file made later, here or in Visual Studio, never appeared in it (user's report).
    [AvaloniaFact]
    public async Task TheTree_FollowsTheFilesOnTheDisk_AndKeepsItsFoldersUnfolded()
    {
        string sln = Solution(out string program, out _);
        string app = Path.GetDirectoryName(program)!;
        Write(app, "Views/Main.cs");
        var w = Open(TestDirs.New(), SingleInstance.SolutionArgumentPrefix + sln);
        var panel = w.SolutionPanel!;
        Until(() => panel.Root is not null, () => "solution");
        List<string> Names() => panel.Root!.All().Select(i => i.Name).ToList();
        TreeViewItem Row(string name) => panel.Tree.GetVisualDescendants().OfType<TreeViewItem>().Single(i => (i.DataContext as SolutionItem)?.Name == name);
        Until(() => panel.Tree.ContainerFromIndex(0) is TreeViewItem { IsExpanded: true }, () => "unfolded");
        Row("App").IsExpanded = true;
        Until(() => panel.Tree.GetVisualDescendants().OfType<TreeViewItem>().Any(i => (i.DataContext as SolutionItem)?.Name == "Views"), () => "project");
        Row("Views").IsExpanded = true;
        var views = Row("Views");

        // Outside the editor: seen when the window is activated.
        Write(app, "Views/Other.cs");
        Write(app, "New/One.cs");
        File.Delete(program);
        var other = new Window();
        other.Show();
        other.Activate();
        Dispatcher.UIThread.RunJobs();
        Until(() => { if (!Names().Contains("Other.cs")) { other.Activate(); Dispatcher.UIThread.RunJobs(); w.Activate(); } return Names().Contains("Other.cs"); }, () => string.Join(", ", Names()));
        other.Close();
        Assert.Contains("One.cs", Names());
        Assert.DoesNotContain("Program.cs", Names());
        Assert.Same(views, Row("Views"));
        Assert.True(views.IsExpanded);
        Assert.True(Row("App").IsExpanded);

        // Here: saved under a new name.
        var doc = await w.OpenFileAsync(Path.Combine(app, "New", "One.cs"));
        Assert.True(await w.SaveToAsync(doc!, Path.Combine(app, "New", "Two.cs")));
        Until(() => Names().Contains("Two.cs"), () => string.Join(", ", Names()));
        w.Close();
    }

    [AvaloniaFact]
    public void TheFilter_NamesTheProjectAndFolderOfAFile_NotTheWayToItOnTheDisk()
    {
        string dir = NewDir();
        Write(dir, "sln/All.slnx", """<Solution><Project Path="../src/App/App.csproj" /></Solution>""");
        Write(dir, "src/App/App.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Compile Include="..\..\Common\**\*.cs" LinkBase="Shared" /></ItemGroup></Project>""");
        Write(dir, "Common/Text/Words.cs");
        var w = Open(TestDirs.New(), SingleInstance.SolutionArgumentPrefix + Path.Combine(dir, "sln", "All.slnx"));
        var panel = w.SolutionPanel!;
        Until(() => panel.Root is not null, () => "solution");
        Assert.DoesNotContain(panel.Root!.All(), i => i.Name.Contains(".."));
        panel.Filter.Text = "words";
        Dispatcher.UIThread.RunJobs();
        var shown = Assert.Single(panel.Tree.ItemsSource!.OfType<SolutionItem>());
        Assert.Equal(Path.Combine("App", "Shared", "Text"), shown.Location);
        w.Close();
    }

    // User's request: Ctrl+Shift+F in a solution searches the solution or the current project.
    [AvaloniaFact]
    public async Task FindInFiles_InASolutionWindow_SearchesTheSolutionOrTheCurrentProject()
    {
        string dir = NewDir();
        string a = Write(dir, "A/a.cs", "needle\n"), b = Write(dir, "B/b.cs", "needle\n"), shared = Write(dir, "Shared/s.cs", "needle\n");
        Write(dir, "A/A.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Compile Include="..\Shared\*.cs" /></ItemGroup></Project>""");
        Write(dir, "B/B.csproj", """<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><Compile Include="..\Shared\*.cs" /></ItemGroup></Project>""");
        string alone = Write(dir, "alone.txt", "needle\n");
        string sln = Write(dir, "All.slnx", """<Solution><Project Path="A/A.csproj" /><Project Path="B/B.csproj" /></Solution>""");
        var w = Open(TestDirs.New(), SingleInstance.SolutionArgumentPrefix + sln);
        Until(() => w.SolutionPanel!.Root is not null, () => "solution");
        w.RunCommand("search.findInFiles");
        Dispatcher.UIThread.RunJobs();
        var dlg = w.OwnedWindows.OfType<FindWindow>().Single();
        Assert.Equal([FilesScope.Solution, FilesScope.Project, FilesScope.Folder, FilesScope.OpenDocuments, FilesScope.CurrentDocument], dlg.Scopes);
        Assert.Equal(FilesScope.Solution, dlg.Scope);
        Assert.Equal(dir, dlg.Directory);
        dlg.FindText = "needle";
        string Message() => dlg.GetVisualDescendants().OfType<ScrollViewer>().Select(s => s.Content).OfType<SelectableTextBlock>().Single().Text ?? "";
        async Task<List<string>> Found(FilesScope scope)
        {
            dlg.Scope = scope;
            await w.RunFindForTests(FindAction.FindAll);
            return w.ResultsControl!.Current!.Headers.Keys.OfType<string>().Order(StringComparer.Ordinal).ToList();
        }
        Assert.Equal([a, b, shared], await Found(FilesScope.Solution)); // a shared file once
        // No project is current: it says so, and searches nothing.
        dlg.Scope = FilesScope.Project;
        await w.RunFindForTests(FindAction.FindAll);
        Assert.Equal(Loc.T("Find.NoProject"), Message());
        await w.OpenFileAsync(b);
        Assert.Equal([b, shared], await Found(FilesScope.Project));
        // A file made a moment ago is searched too.
        string late = Write(dir, "B/late.cs", "needle\n");
        Assert.Equal([b, late, shared], await Found(FilesScope.Project));
        Assert.Equal([a, b, late, shared, alone], await Found(FilesScope.Folder));
        w.Close();

        // The window of one project has no solution to search; the ordinary window has neither.
        var one = Open(TestDirs.New(), SingleInstance.SolutionArgumentPrefix + Path.Combine(dir, "A", "A.csproj"));
        one.RunCommand("search.findInFiles");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(FilesScope.Project, one.OwnedWindows.OfType<FindWindow>().Single().Scopes[0]);
        one.Close();
        var plain = Open(TestDirs.New());
        plain.RunCommand("search.findInFiles");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(FilesScope.Folder, plain.OwnedWindows.OfType<FindWindow>().Single().Scopes[0]);
        plain.Close();
    }

    [AvaloniaFact]
    public void ASolutionWindow_ListsTheSolution_InPlaceOfTheOpenFiles_AndOpensItsFiles()
    {
        string sln = Solution(out string program, out _);
        var w = Open(TestDirs.New(), SingleInstance.SolutionArgumentPrefix + sln);
        var panel = w.SolutionPanel!;
        Until(() => panel.Root is not null, () => "solution");
        Assert.Equal(sln, w.SolutionPath);
        Assert.Empty(Docs(w));                                   // no untitled document of its own
        var tabs = w.SideTabs.Items.OfType<TabItem>().Where(t => t.IsVisible).Select(t => t.Header as string).ToList();
        Assert.Equal(Loc.T("Side.Solution"), tabs[0]);
        Assert.DoesNotContain(Loc.T("Side.Files"), tabs);
        Assert.Same(w.SideTabs.SelectedItem, w.SideTabs.Items.OfType<TabItem>().First(t => t.IsVisible));

        var names = panel.Root!.All().Select(i => i.Name).ToList();
        Assert.Contains("App", names);
        Assert.Contains("Program.cs", names);
        Assert.DoesNotContain("App.dll", names);

        Until(() => panel.Tree.ContainerFromIndex(0) is TreeViewItem { IsExpanded: true }, () => "unfolded");
        var item = panel.Root.All().Single(i => i.Name == "Program.cs");
        panel.RequestOpen(item);
        Until(() => Active(w)?.FilePath == program);
        Until(() => item.IsOpen && item.IsActive);
        Assert.StartsWith("All.slnx — ", w.Title);
        Assert.DoesNotContain("Program.cs", w.Title);

        // The filter lists the matching files.
        panel.Filter.Text = "prog";
        Until(() => panel.Tree.ItemsSource is List<SolutionItem>);
        var shown = Assert.IsAssignableFrom<IEnumerable<SolutionItem>>(panel.Tree.ItemsSource).ToList();
        Assert.Equal("Program.cs", Assert.Single(shown).Name);
        panel.Filter.Text = "";
        Until(() => panel.Tree.ContainerFromIndex(0) is TreeViewItem { IsExpanded: true }, () => "unfolded again");
        w.Close();
    }

    [AvaloniaFact]
    public void ASolutionWindow_KeepsItsOwnSession_ApartFromTheOrdinaryWindows()
    {
        string sln = Solution(out string program, out string readme);
        string settings = TestDirs.New();
        string other = Write(NewDir(), "mine.txt");

        var plain = Open(settings, other);
        Until(() => Active(plain)?.FilePath == other);
        plain.Close();

        var w = Open(settings, SingleInstance.SolutionArgumentPrefix + sln);
        Until(() => w.SolutionPanel!.Root is not null);
        Assert.Empty(Docs(w));                                   // the ordinary window's files are not the solution's
        var item = w.SolutionPanel!.Root!.All().Single(i => i.Name == "README.md");
        w.SolutionPanel.RequestOpen(item);
        Until(() => Active(w)?.FilePath == readme);
        w.Close();

        var again = Open(settings, SingleInstance.SolutionArgumentPrefix + sln);
        Until(() => Active(again)?.FilePath == readme, () => string.Join(", ", Docs(again).Select(d => d.FileName)));
        again.Close();
        var plainAgain = Open(settings);
        Until(() => Active(plainAgain)?.FilePath == other, () => string.Join(", ", Docs(plainAgain).Select(d => d.FileName)));
        Assert.DoesNotContain(Docs(plainAgain), d => d.FilePath == readme || d.FilePath == program);
        plainAgain.Close();
    }

    [Fact]
    public void ASolutionStart_NeitherHandsOverNorTakesFiles()
    {
        string[] args = [SingleInstance.SolutionArgumentPrefix + "C:\\x\\All.sln"];
        Assert.True(SingleInstance.IsSolutionStart(args));
        Assert.False(SingleInstance.IsSolutionStart(["C:\\x\\All.sln"]));
        // Returns at once, without looking for a running window.
        var started = DateTime.UtcNow;
        Assert.False(SingleInstance.TryHandOver(args, "EelDitor-test-" + Guid.NewGuid().ToString("N"), checkMutex: false));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(1));
        Assert.Equal(Path.GetFullPath("C:\\x\\All.sln"), MainWindow.RequestedSolution(args));
        Assert.Null(MainWindow.RequestedSolution(["--git=C:\\x"]));
        // As Explorer's command for a folder gives it.
        string dir = NewDir();
        Assert.Equal(dir, MainWindow.RequestedSolution([SingleInstance.SolutionArgumentPrefix + dir + Path.DirectorySeparatorChar + "."]));
    }
}
