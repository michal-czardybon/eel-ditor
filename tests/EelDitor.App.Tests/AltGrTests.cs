using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>AltGr (= Ctrl+Alt on Windows) types letters such as ł ę ś; it must never trigger a Ctrl+Alt shortcut.</summary>
public class AltGrTests
{
    private static MainWindow Open()
    {
        string dir = TestDirs.New();
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "a.txt");
        File.WriteAllText(path, "x");
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), [path]);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        w.Editor.Focus();
        Dispatcher.UIThread.RunJobs();
        return w;
    }

    private static bool SidebarVisible(MainWindow w) => w.MainGrid.ColumnDefinitions[0].Width.Value > 0;

    [AvaloniaTheory]
    [InlineData(Key.L, PhysicalKey.L, "ł")]
    [InlineData(Key.E, PhysicalKey.E, "ę")]
    [InlineData(Key.S, PhysicalKey.S, "ś")]
    public void AltGrLetters_AreText_NotShortcuts(Key key, PhysicalKey physical, string symbol)
    {
        var w = Open();
        bool sidebar = SidebarVisible(w);
        w.KeyPress(key, RawInputModifiers.Control | RawInputModifiers.Alt, physical, symbol);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(sidebar, SidebarVisible(w));
        Assert.Null(w.OwnedWindows.FirstOrDefault()); // no "Save as" dialog either
    }

    [AvaloniaFact]
    public void CtrlAltShortcuts_StillWork_WhenTheKeyTypesNothing()
    {
        var w = Open();
        bool sidebar = SidebarVisible(w);
        w.KeyPress(Key.L, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.L, "\u000C"); // a layout where it types nothing
        Dispatcher.UIThread.RunJobs();
        Assert.NotEqual(sidebar, SidebarVisible(w));
        w.KeyPress(Key.B, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.B, null);   // the new shortcut
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(sidebar, SidebarVisible(w));
    }

    [AvaloniaFact]
    public void AltGrAlone_DoesNotOpenTheMenu_AndTypingGoesOn()
    {
        // User's report: in fast typing the caret vanished; AltGr released without a letter moved to the File menu.
        const RawInputModifiers ctrl = RawInputModifiers.Control, alt = RawInputModifiers.Alt;
        var w = Open();
        void Tap(Key key, PhysicalKey physical, RawInputModifiers with)
        {
            w.KeyPress(key, with | alt, physical, null);
            w.KeyRelease(key, RawInputModifiers.None, physical, null);
            Dispatcher.UIThread.RunJobs();
        }
        void AltGr()
        {
            w.KeyPress(Key.LeftCtrl, ctrl, PhysicalKey.ControlLeft, null); // what Windows sends for AltGr
            w.KeyPress(Key.RightAlt, ctrl | alt, PhysicalKey.AltRight, null);
            w.KeyPress(Key.RightAlt, ctrl | alt, PhysicalKey.AltRight, null); // held: repeated
            w.KeyRelease(Key.LeftCtrl, alt, PhysicalKey.ControlLeft, null);
            w.KeyRelease(Key.RightAlt, RawInputModifiers.None, PhysicalKey.AltRight, null);
            Dispatcher.UIThread.RunJobs();
        }
        w.Editor.TextArea.Focus();
        w.Editor.CaretOffset = 1;
        for (int i = 0; i < 2; i++)
        {
            AltGr();
            Assert.False(w.MainMenu.IsOpen);
            Assert.True(w.Editor.TextArea.IsFocused);
            w.KeyTextInput("y");
        }
        Assert.Equal("xyy", w.Editor.Document.Text);

        // In a text box the focus stays there.
        w.RunCommand("search.find");
        Dispatcher.UIThread.RunJobs();
        var box = Assert.IsType<Avalonia.Controls.TextBox>(w.FocusManager!.GetFocusedElement());
        AltGr();
        Assert.False(w.MainMenu.IsOpen);
        Assert.Same(box, w.FocusManager!.GetFocusedElement());

        // The right Alt of a layout without AltGr, and the left Alt after an AltGr, still open the menu.
        Tap(Key.RightAlt, PhysicalKey.AltRight, RawInputModifiers.None);
        Assert.True(w.MainMenu.IsOpen);
        w.MainMenu.Close();
        AltGr();
        Tap(Key.LeftAlt, PhysicalKey.AltLeft, RawInputModifiers.None);
        Assert.True(w.MainMenu.IsOpen);
        w.Close();
    }

    [Fact]
    public void IsAltGrText()
    {
        Assert.True(KeyMap.IsAltGrText(new KeyEventArgs { Key = Key.L, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt, KeySymbol = "ł" }));
        Assert.False(KeyMap.IsAltGrText(new KeyEventArgs { Key = Key.Left, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt, KeySymbol = null }));
        Assert.False(KeyMap.IsAltGrText(new KeyEventArgs { Key = Key.L, KeyModifiers = KeyModifiers.Control, KeySymbol = "\f" }));
    }

    [Fact]
    public void AltGrWithAKeyThatTypesNothing_IsNoShortcutEither_ButTheLeftCtrlAndAltAre()
    {
        // "ą" and at once Backspace, with AltGr still down, deleted a table row (Ctrl+Alt+Backspace).
        var before = KeyMap.AltGrIsDown;
        try
        {
            int ran = 0;
            var map = new KeyMap();
            map.Register(new AppCommand { Id = "test", LabelKey = "test", Execute = () => ran++, Gestures = ["Ctrl+Alt+Back", "Ctrl+Alt+Left"] });
            KeyEventArgs Key_(Key key) => new() { Key = key, KeyModifiers = KeyModifiers.Control | KeyModifiers.Alt };
            KeyMap.AltGrIsDown = () => true;
            Assert.False(map.Handle(Key_(Key.Back)));
            Assert.False(map.Handle(Key_(Key.Left)));
            Assert.Equal(0, ran);
            KeyMap.AltGrIsDown = () => false;
            Assert.True(map.Handle(Key_(Key.Back)));
            Assert.Equal(1, ran);
        }
        finally { KeyMap.AltGrIsDown = before; }
        Assert.False(WindowsKeyboard.AltGrIsDown()); // asking the system works, and nobody holds it
    }

    [AvaloniaFact]
    public void OnMacOS_OptionWithALetter_IsText_NotAShortcut()
    {
        // Reported by a macOS user: Option+Z (ż in the Polish layout) and Option+C (ć) ran shortcuts.
        KeyEventArgs Option(Key key, string? symbol, KeyModifiers more = KeyModifiers.None) =>
            new() { Key = key, KeyModifiers = KeyModifiers.Alt | more, KeySymbol = symbol };
        Assert.True(KeyMap.IsOptionText(Option(Key.Z, "ż"), macOS: true));
        Assert.True(KeyMap.IsOptionText(Option(Key.C, "Ć", KeyModifiers.Shift), macOS: true));
        Assert.True(KeyMap.IsOptionText(Option(Key.Z, "Ω"), macOS: true));
        Assert.False(KeyMap.IsOptionText(Option(Key.Up, null), macOS: true));          // Option+Up moves lines
        Assert.False(KeyMap.IsOptionText(Option(Key.Enter, "\r"), macOS: true));      // Option+Enter: Find all
        Assert.False(KeyMap.IsOptionText(Option(Key.Z, "z", KeyModifiers.Meta), macOS: true));
        Assert.False(KeyMap.IsOptionText(Option(Key.Z, "ż"), macOS: false));           // Windows: Alt+Z is a shortcut

        // The find bar leaves such a key to its text box.
        var bar = new EelDitor.App.Views.FindBar([], []);
        bool wasChecked = bar.Options.MatchCase;
        Assert.Equal(!OperatingSystem.IsMacOS(), bar.HandleKey(Option(Key.C, OperatingSystem.IsMacOS() ? "ć" : "c")));
        Assert.Equal(!OperatingSystem.IsMacOS(), bar.Options.MatchCase != wasChecked);
    }
}
