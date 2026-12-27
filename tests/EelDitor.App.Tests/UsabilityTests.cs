using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>What the usability review of 2026-12-26 found.</summary>
public class UsabilityTests
{
    private static MainWindow Open(params string[] files)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), files);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    [AvaloniaFact]
    public void AllCharacters_AreShownWithCtrlShift8_AndWithCapsLock()
    {
        var w = Open();
        foreach (var (key, physical) in new[] { (Key.D8, PhysicalKey.Digit8), (Key.CapsLock, PhysicalKey.CapsLock) })
        {
            bool before = w.IsCommandChecked("view.allChars");
            w.KeyPress(key, RawInputModifiers.Control | RawInputModifiers.Shift, physical, null);
            Dispatcher.UIThread.RunJobs();
            Assert.NotEqual(before, w.IsCommandChecked("view.allChars"));
        }
        // The one shown in the menu and the tooltip (user's choice).
        Assert.Equal("Ctrl+Shift+CapsLock", w.CommandGestures().Single(c => c.Key == "view.allChars").Value[0]);
        w.Close();
    }

    [AvaloniaFact]
    public void NoShortcut_IsWrittenWithABareDigit()
    {
        // "Ctrl+Shift+8" is read as the key number 8, which is CapsLock; the digit's key is D8.
        var w = Open();
        foreach (var (id, gestures) in w.CommandGestures())
            foreach (string key in gestures.SelectMany(g => g.Split(',')).Select(g => g.Split('+')[^1].Trim()))
                Assert.False(key.All(char.IsDigit), $"{id}: {key}");
        w.Close();
    }

    [AvaloniaFact]
    public void Shortcuts_AreListedUnderTheMenuTheyAreIn()
    {
        var w = Open();
        var listed = w.CommandsByMenu();
        string MenuOf(string id) => listed.Single(c => c.Command.Id == id).Menu;
        Assert.Equal(Loc.T("Menu.Navigate"), MenuOf("nav.back"));
        Assert.Equal(Loc.T("Menu.Navigate"), MenuOf("search.nextBookmark"));
        Assert.Equal(Loc.T("Menu.Compare"), MenuOf("conflict.next"));
        Assert.Equal(Loc.T("Menu.Edit"), MenuOf("wrap.reflow"));
        Assert.Equal(["help.palette", "help.shortcuts"], listed.Where(c => c.Menu == Loc.T("Menu.Help") && c.Command.Gestures.Length > 0).Select(c => c.Command.Id));
        // A command with a shortcut and no menu would be missing in the list.
        Assert.Empty(w.CommandGestures().Where(c => c.Value.Length > 0).Select(c => c.Key).Except(listed.Select(c => c.Command.Id)));
        w.Close();
    }

    [AvaloniaFact]
    public void ToolbarButtonsThatCannotBeUsed_HaveNoBox()
    {
        var w = Open();
        var off = w.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("tool") && b.IsVisible && !b.IsEffectivelyEnabled).ToList();
        Assert.Contains(off, b => b.Tag as string == "edit.undo");
        Assert.All(off, b => Assert.Equal(Colors.Transparent, ((ISolidColorBrush)b.GetVisualDescendants().OfType<ContentPresenter>().First().Background!).Color));
        w.Close();
    }

    [AvaloniaFact]
    public void TheQuickIntroduction_NamesTheOptionsAsTheWindowDoes_AndClosesWithEscape()
    {
        var w = Open();
        w.RunCommand("help.intro");
        w.RunCommand("help.intro"); // the open one comes to the front, no second window
        Dispatcher.UIThread.RunJobs();
        var intro = Assert.Single(w.OwnedWindows.OfType<QuickStartWindow>());
        Assert.Equal(6, intro.Sections.Children.Count);
        // All on one screen, also a small one (1366 × 768).
        Assert.InRange(intro.Bounds.Height, 200, 680);
        string text = QuickStartWindow.Text();
        Assert.Contains(Loc.T("Menu.View.WordWrap"), text);
        Assert.Contains("Ctrl+Space", text);
        Assert.DoesNotContain("{", text);
        intro.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(w.OwnedWindows.OfType<QuickStartWindow>());
        w.Close();
    }

    private static void Until(Func<bool> done, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(15);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(done(), what);
    }

    private static string FileWith(string name, string text)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    [AvaloniaFact]
    public void CtrlSpace_FindsACommandByWords_WithoutDiacritics_AndRunsItInTheDocument()
    {
        var w = Open(FileWith("a.txt", "abc"));
        w.Editor.Focus();
        w.Editor.SelectAll();
        w.KeyPress(Key.Space, RawInputModifiers.Control, PhysicalKey.Space, " ");
        Dispatcher.UIThread.RunJobs();
        var list = w.CommandList!;
        Assert.True(list.Popup.IsOpen);
        Assert.True(list.Shown.Count > 100);
        // Commands that cannot run now (no table here) are listed, last.
        Assert.Contains(list.Shown, r => r.Item.Command.Id == "md.table.rowAbove" && !r.Enabled);
        Assert.False(list.Shown[^1].Enabled);

        list.Filter.Text = CommandPalette.Plain(Loc.T("Menu.Edit.Upper"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("edit.upper", list.Shown[0].Item.Command.Id);
        list.Filter.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
        Until(() => w.Editor.Text == "ABC", "the command ran on the selection: " + w.Editor.Text);
        Assert.False(list.Popup.IsOpen);
        Assert.Equal("zamien lamanie", CommandPalette.Plain("Zamień Łamanie"));
        w.Close();
    }

    [AvaloniaFact]
    public void TheContentsTab_ListsTheHeadings_FollowsTheCaretAndTheText_AndGoesToThem()
    {
        string body = string.Join("\n\n", Enumerable.Range(1, 60).Select(i => "tekst " + i));
        var w = Open(FileWith("a.md", "# Tytuł **ważny**\n\n" + body + "\n\n## Druga\n\n```\n# nie nagłówek\n```\n\n" + body + "\n\nPodkreślony\n===\n\nkoniec\n"));
        w.RunCommand("view.outline");
        Until(() => w.Outline!.Headings.Count == 3, "three headings");
        Assert.Equal(["1 Tytuł ważny", "2 Druga", "1 Podkreślony"], w.Outline!.Headings.Select(h => h.Level + " " + h.Text));
        Assert.Equal("Tytuł ważny", w.Outline.Current?.Text);

        w.Editor.CaretOffset = w.Editor.Document.TextLength;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Podkreślony", w.Outline.Current?.Text);

        var row = w.Outline.GetVisualDescendants().OfType<ListBoxItem>().Single(i => (i.DataContext as EelDitor.Markdown.Heading)?.Text == "Druga");
        row.RaiseEvent(new TappedEventArgs(InputElement.TappedEvent, null!) { Source = row });
        Until(() => w.Editor.Document.GetText(w.Editor.Document.GetLineByOffset(w.Editor.CaretOffset)) == "## Druga", "the caret is at the heading");
        Assert.True(w.Editor.TextArea.IsKeyboardFocusWithin);
        // At the top of the view, not in its middle (user's report).
        var view = w.Editor.TextArea.TextView;
        double Top() => view.GetVisualTopByDocumentLine(w.Editor.TextArea.Caret.Line) - view.VerticalOffset;
        Until(() => Math.Abs(Top()) < 1, "the heading is at the top: " + Top());

        w.Editor.Document.Insert(0, "# Nowy\n\n");
        Until(() => w.Outline.Headings.Count == 4, "the new heading");
        w.NewDocument();
        w.Close();
    }

    [AvaloniaFact]
    public void TheContentsTab_SaysWhichFilesHaveThem()
    {
        var w = Open(FileWith("a.lua", "-- x\n"));
        w.RunCommand("view.outline");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Loc.T("Outline.NotAvailable"), w.Outline!.Message);
        w.Close();
    }

    [AvaloniaFact]
    public void TheContentsTab_ListsCppHtmlAndXml_FollowsTheTextAndTheDocument()
    {
        string cpp = FileWith("a.cpp", "namespace n {\nclass A {\n  void f();\n};\n}\n" + new string('\n', 80) + "int main() {\n}\n");
        var w = Open(cpp);
        string[] Shown() => [.. w.Outline!.Headings.Select(h => h.Level + " " + h.Text)];
        w.RunCommand("view.outline");
        Until(() => Shown().Length == 4, "C++");
        Assert.Equal(["1 namespace n", "2 class A", "3 f()", "1 main()"], Shown());
        Assert.Null(w.Outline!.Message);
        Assert.Equal("namespace n", w.Outline.Current?.Text);

        ListBoxItem Row(string text) => w.Outline.GetVisualDescendants().OfType<ListBoxItem>().Single(i => (i.DataContext as EelDitor.Markdown.Heading)?.Text == text);
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        // Functions of the first level are not titles.
        Assert.Equal(Avalonia.Media.FontWeight.Normal, Row("main()").GetVisualDescendants().OfType<TextBlock>().First().FontWeight);
        Row("main()").RaiseEvent(new TappedEventArgs(InputElement.TappedEvent, null!) { Source = Row("main()") });
        Until(() => w.Editor.TextArea.Caret.Line == 86, "at main: " + w.Editor.TextArea.Caret.Line);
        Assert.Equal("main()", w.Outline.Current?.Text);

        w.Editor.Document.Insert(0, "struct S {};\n");
        Until(() => Shown().Contains("1 struct S"), "typed");
        Assert.Equal(5, Shown().Length);

        foreach (var (name, text, expected) in new[]
        {
            ("a.html", "<html><body><h1>Tytuł</h1></body></html>", "1 html,2 body,3 h1: Tytuł"),
            ("a.csproj", "<Project><ItemGroup/></Project>", "1 Project,2 ItemGroup"),
            ("a.svg", "<svg><g id='x'/></svg>", "1 svg,2 g \"x\""),
            ("a.h", "int f();", "1 f()"),
            ("a.py", "class A:\n  def f(self): pass", "1 class A,2 f()"),
            ("a.js", "function f() {}", "1 f()"),
            ("a.tsx", "type A = 1", "1 type A"),
            ("a.cs", "class A { void F() { } }", "1 class A,2 F()"),
            ("a.java", "class A { void f() { } }", "1 class A,2 f()"),
            ("a.rs", "mod a { fn f() {} }", "1 mod a,2 f()"),
            ("a.sql", "create table t (x int);", "1 table t"),
            ("a.c", "typedef struct { int x; } P;", "1 struct P"),
            ("a.md", "# T", "1 T"),
        })
        {
            _ = w.OpenFileAsync(FileWith(name, text));
            Until(() => string.Join(",", Shown()) == expected, name + ": " + string.Join(",", Shown()));
        }
        w.Activate(((OpenFilesModel)w.DataContext!).FindByPath(cpp)!);
        Until(() => Shown().Length == 5, "C++ again");
        // "Display as" decides, not the extension.
        w.SetSyntax(((OpenFilesModel)w.DataContext!).Active!, EditorDocument.PlainTextSyntax);
        Until(() => w.Outline.Message == Loc.T("Outline.NotAvailable"), "plain text");
        w.Close();
    }

    [AvaloniaFact]
    public void AFolderWindow_ShowsTheTree_AndOpensNoFileByItself()
    {
        string a = FileWith("a.txt", "a");
        string dir = Path.GetDirectoryName(a)!;
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        string b = Path.Combine(dir, "sub", "b.txt");
        File.WriteAllText(b, "b");
        var w = Open(SingleInstance.SolutionArgumentPrefix + dir + Path.DirectorySeparatorChar);
        Until(() => w.SolutionPanel?.Root is not null, "the tree");
        var documents = ((EelDitor.App.Documents.OpenFilesModel)w.DataContext!).Documents;
        Assert.Empty(documents);
        // Without a document there is nothing to set (both the combo box and its button were shown).
        Assert.False(w.ParagraphButton!.IsVisible || w.ParagraphCombo!.IsVisible);
        Assert.Equal(Loc.T("Side.Folder"), w.SideTabs.Items.OfType<TabItem>().First(t => t.IsVisible).Header);
        Assert.StartsWith(Path.GetFileName(dir) + " — ", w.Title);
        Assert.Equal(["sub", "a.txt"], w.SolutionPanel!.Root!.Children.Select(c => c.Name));
        w.SolutionPanel.RequestOpen(w.SolutionPanel.Root.All().Single(i => i.Name == "b.txt"));
        Until(() => documents.Count == 1 && documents[0].FilePath == b, "only the clicked file");
        w.Close();
    }

    [AvaloniaFact]
    public void TheWelcomeScreen_IsShownOnce_AndNeverOverAFile()
    {
        var withFile = Open(FileWith("a.txt", "abc"));
        withFile.WelcomeOnce();
        Assert.Empty(withFile.OwnedWindows.OfType<QuickStartWindow>());
        withFile.Close();

        var w = Open();
        w.WelcomeOnce();
        Assert.Single(w.OwnedWindows.OfType<QuickStartWindow>()).Close();
        w.WelcomeOnce();
        Assert.Empty(w.OwnedWindows.OfType<QuickStartWindow>());
        Assert.Contains(MainWindow.WelcomeHint, SettingsStore.Load().SeenHints);
        w.Close();
    }

    [AvaloniaFact]
    public void TheSelectedFile_IsReadableOnItsBackground()
    {
        var w = Open(FileWith("a.txt", "abc"));
        TextBlock? Name() => w.FilesTree.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Text == "a.txt" && t.Classes.Contains("active"));
        Until(() => Name()?.GetVisualAncestors().OfType<TreeViewItem>().First().IsSelected == true, "the open file is selected");
        Dispatcher.UIThread.RunJobs();
        w.TryFindResource("AccentTextBrush", w.ActualThemeVariant, out var accent);
        Assert.NotEqual(((ISolidColorBrush)accent!).Color, ((ISolidColorBrush)Name()!.Foreground!).Color);
        w.Close();
    }

    [AvaloniaFact]
    public void CtrlP_Prints()
    {
        var w = Open();
        Assert.Equal(["file.print"], w.CommandGestures().Where(c => c.Value.Contains("Ctrl+P")).Select(c => c.Key));
        w.Close();
    }

    // User's decision: the button takes the combo box's place only where the toolbar has no room for it.
    [AvaloniaFact]
    public void TheLineBreaksSetting_IsAButton_OnlyWhenTheToolbarHasNoRoom()
    {
        var w = Open(FileWith("a.md", "| a | b |\n|---|---|\n| c | d |\n\ntekst\n"));
        void Expect(bool narrow, string when) =>
            Until(() => w.ParagraphButton!.IsVisible == narrow && w.ParagraphCombo!.IsVisible == !narrow, when);
        w.Width = 1280;
        Expect(false, "a wide window");
        w.Editor.CaretOffset = w.Editor.Document.TextLength;
        w.Width = 960;
        Expect(false, "960 px without the table's buttons");
        w.Editor.CaretOffset = w.Editor.Text.IndexOf('c');
        Expect(true, "960 px with the table's buttons");
        Assert.True(w.ParagraphButton!.Bounds.Width < 45);
        w.Width = 1280;
        Expect(false, "wide again");
        w.Close();
    }

    // The label was short in every window, not only where the room ends.
    [AvaloniaFact]
    public void TheLineBreaksLabel_IsShort_OnlyWhenTheToolbarHasNoRoomForAllOfIt()
    {
        var w = Open(FileWith("a.md", "tekst\n"));
        string full = Loc.T("Wrap.Menu") + ":", brief = Loc.T("Wrap.ComboLabel");
        w.Width = 1600;
        Until(() => w.ParagraphCombo!.IsVisible && w.ParagraphLabel == full, "a wide window");
        // Narrower step by step: the full label, then the short one, then the button; and back in the opposite order.
        var seen = new List<string>();
        void Look()
        {
            for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs();
            string now = w.ParagraphButton!.IsVisible ? "button" : w.ParagraphLabel!;
            if (seen.Count == 0 || seen[^1] != now) seen.Add(now);
        }
        for (int width = 1600; width >= 700; width -= 20) { w.Width = width; Look(); }
        for (int width = 700; width <= 1600; width += 20) { w.Width = width; Look(); }
        Assert.Equal([full, brief, "button", brief, full], seen);
        w.Close();
    }
}
