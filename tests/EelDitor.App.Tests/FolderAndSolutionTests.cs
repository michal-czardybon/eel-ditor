using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Files;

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

    private static string FolderWithABinaryFile()
    {
        string dir = NewDir();
        Write(dir, "a.txt");
        Write(dir, "sub/deeper/b.md", "# b\n");
        Write(dir, ".hidden/c.txt");
        File.WriteAllBytes(Path.Combine(dir, "sub", "tool.exe"), [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00, 0x04, 0x00, 0x00, 0x00, 0xFF, 0xFF]);
        return dir;
    }

    [AvaloniaTheory]
    [InlineData("Folder.SkipBinary", false)]
    [InlineData("Folder.OpenBinary", true)]
    public async Task AFolder_OpensItsTextFilesWithSubfolders_AndBinaryFilesOnlyWhenAskedTo(string answer, bool binaryOpened)
    {
        string dir = FolderWithABinaryFile();
        var w = Open(TestDirs.New());
        using var dialogs = new Answers(Loc.T(answer));
        var opening = w.OpenFolderAsync(dir);
        Until(() => opening.IsCompleted, () => "open");
        await opening;

        var paths = Docs(w).Select(d => d.FilePath).OfType<string>().ToList();
        Assert.Contains(Path.Combine(dir, "a.txt"), paths);
        Assert.Contains(Path.Combine(dir, "sub", "deeper", "b.md"), paths);
        Assert.DoesNotContain(Path.Combine(dir, ".hidden", "c.txt"), paths);
        Assert.Equal(binaryOpened, paths.Contains(Path.Combine(dir, "sub", "tool.exe")));
        if (binaryOpened) Assert.True(Docs(w).Single(d => d.FileName == "tool.exe").IsHex);
        string message = Assert.Single(dialogs.Messages);
        Assert.Contains(Path.Combine("sub", "tool.exe"), message);
        Assert.Equal(Path.Combine(dir, "a.txt"), Active(w)!.FilePath);
        w.Close();
    }

    [AvaloniaFact]
    public async Task AFolder_CanBeCancelled_AndWithoutBinaryFilesNothingIsAsked()
    {
        string dir = FolderWithABinaryFile();
        var w = Open(TestDirs.New());
        int before = Docs(w).Count;
        using (new Answers(Loc.T("Button.Cancel")))
        {
            var opening = w.OpenFolderAsync(dir);
            Until(() => opening.IsCompleted);
            await opening;
        }
        Assert.Equal(before, Docs(w).Count);

        string text = NewDir();
        Write(text, "one.txt");
        Write(text, "two/two.cs", "class A {}\n");
        using var none = new Answers();
        var second = w.OpenFolderAsync(text);
        Until(() => second.IsCompleted);
        await second;
        Assert.Empty(none.Messages);
        Assert.Contains(Docs(w), d => d.FileName == "two.cs");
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

        var item = panel.Root.All().Single(i => i.Name == "Program.cs");
        panel.RequestOpen(item);
        Until(() => Active(w)?.FilePath == program);
        Until(() => item.IsOpen && item.IsActive);
        Assert.StartsWith("All.slnx — " + AppInfo.Name, w.Title);

        // The filter lists the matching files.
        panel.Filter.Text = "prog";
        Until(() => panel.Tree.ItemsSource is List<SolutionItem>);
        var shown = Assert.IsAssignableFrom<IEnumerable<SolutionItem>>(panel.Tree.ItemsSource).ToList();
        Assert.Equal("Program.cs", Assert.Single(shown).Name);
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
    }
}
