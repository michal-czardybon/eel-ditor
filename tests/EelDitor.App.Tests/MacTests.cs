using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Platform;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>
/// macOS, reported by a macOS user: shortcuts wanted Ctrl instead of Cmd, Cmd cleared a table selection before Cmd+C,
/// the menu sat inside the window, and files opened from Finder did nothing. Run here as if on macOS.
/// </summary>
public class MacTests
{
    private static void Pump(int ms = 100)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
    }

    private static (MainWindow W, EditorDocument Doc) Open(string name, string text)
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, name);
        File.WriteAllText(path, text);
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Pump(200);
        return (w, ((OpenFilesModel)w.DataContext!).Documents.Single(d => d.FilePath == path));
    }

    /// <summary>What macOS does before it shows a native menu (asks it to update itself).</summary>
    private static void Opening(NativeMenu menu) =>
        typeof(NativeMenu).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
            .Single(m => m.Name.EndsWith("RaiseNeedsUpdate", StringComparison.Ordinal)).Invoke(menu, null);

    private static void Press(MainWindow w, Key key, RawInputModifiers mods)
    {
        w.KeyPress(key, mods, PhysicalKey.None, null);
        w.KeyRelease(key, mods, PhysicalKey.None, null);
        Pump(30);
    }

    [AvaloniaFact]
    public void OnMacOS_TheCommandsAreCmd_NotCtrl()
    {
        bool? previous = Shortcuts.MacForTests;
        Shortcuts.MacForTests = true;
        try
        {
            var (w, doc) = Open("a.md", "one word\n");
            w.Editor.TextArea.Focus();
            w.Editor.Select(4, 4);
            Press(w, Key.B, RawInputModifiers.Control);     // Ctrl+B is not Bold on a Mac
            Assert.Equal("one word\n", doc.Document.Text);
            Press(w, Key.B, RawInputModifiers.Meta);        // Cmd+B is
            Assert.Equal("one **word**\n", doc.Document.Text);
            // Shown as a Mac shows them.
            Assert.Equal("⌘+⇧+V", ShortcutsPopup.Pretty("Ctrl+Shift+V"));
            Assert.Equal("⌘+K, ⌘+C", ShortcutsPopup.Pretty("Ctrl+K, Ctrl+C"));
            doc.Document.UndoStack.MarkAsOriginalFile();
            w.Close();
        }
        finally { Shortcuts.MacForTests = previous; }
        Shortcuts.MacForTests = false;
        try
        {
            Assert.Equal("Ctrl+Shift+V", ShortcutsPopup.Pretty("Ctrl+Shift+V"));
        }
        finally { Shortcuts.MacForTests = previous; }
    }

    [AvaloniaFact]
    public void OnMacOS_TheMenuIsInTheBarAtTheTop_AndItsItemsRunTheCommands()
    {
        bool? previous = Shortcuts.MacForTests;
        Shortcuts.MacForTests = true;
        try
        {
            var (w, doc) = Open("a.txt", "one\n");
            var menu = NativeMenu.GetMenu(w);
            Assert.NotNull(menu);
            Assert.False(w.MainMenu.IsVisible);
            Assert.Equal(w.MainMenu.Items.OfType<MenuItem>().Select(MacMenu.Header), menu!.Items.OfType<NativeMenuItem>().Select(i => i.Header));
            // Edit → Duplicate line, with its shortcut as Cmd+D, runs the command.
            var edit = menu.Items.OfType<NativeMenuItem>().Single(i => i.Header == Loc.T("Menu.Edit"));
            Opening(edit.Menu!);
            var lines = edit.Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == Loc.T("Menu.Edit.Lines"));
            Opening(lines.Menu!);
            var duplicate = lines.Menu!.Items.OfType<NativeMenuItem>().Single(i => i.Header == Loc.T("Menu.Edit.Duplicate"));
            Assert.Equal(new KeyGesture(Key.D, KeyModifiers.Meta), duplicate.Gesture);
            Assert.True(duplicate.IsEnabled);
            w.Editor.CaretOffset = 0;
            ((INativeMenuItemExporterEventsImplBridge)duplicate).RaiseClicked();
            Pump(50);
            Assert.Equal("one\none\n", doc.Document.Text);
            // About and Settings are in the program's menu.
            var program = NativeMenu.GetMenu(Avalonia.Application.Current!);
            Assert.Contains(program!.Items.OfType<NativeMenuItem>(), i => i.Header == Loc.T("Menu.Help.About"));
            doc.Document.UndoStack.MarkAsOriginalFile();
            w.Close();
        }
        finally { Shortcuts.MacForTests = previous; }
    }

    [AvaloniaFact]
    public void OnMacOS_CmdAlone_KeepsASelectionOfCells_ForCmdC()
    {
        bool? previous = Shortcuts.MacForTests;
        Shortcuts.MacForTests = true;
        try
        {
            var (w, _) = Open("t.md", "| a | b |\n|---|---|\n| left | right |\n");
            var grid = w.MarkdownViewForTests!.GridSelection;
            grid.Select(new(3, 0, 0), new(3, 1, 2));
            Assert.True(grid.HasSelection);
            w.Editor.TextArea.Focus();
            Press(w, Key.LWin, RawInputModifiers.Meta);     // Cmd pressed alone, before C
            Assert.True(grid.HasSelection);
            w.Close();
        }
        finally { Shortcuts.MacForTests = previous; }
    }

    [Fact]
    public void FilesOpenedFromFinder_AreTheActivationsLocalPaths()
    {
        string path = Path.Combine(Path.GetTempPath(), "z Findera.md");
        Assert.Equal([path], App.FinderFiles(new FileActivatedEventArgs([LocalFile(path)])));
        Assert.Empty(App.FinderFiles(new ActivatedEventArgs(ActivationKind.Background)));
    }

    /// <summary>A file as Avalonia hands it over (its own class for local files; the interface cannot be implemented).</summary>
    private static IStorageItem LocalFile(string path) =>
        (IStorageItem)Activator.CreateInstance(typeof(StorageProviderExtensions).Assembly.GetType("Avalonia.Platform.Storage.FileIO.BclStorageFile")!,
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
            null, [new FileInfo(path)], null)!;
}
