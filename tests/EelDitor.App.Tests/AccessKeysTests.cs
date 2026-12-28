using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>The underlined letters of menus and dialogs.</summary>
public class AccessKeysTests
{
    private static void Jobs() { for (int i = 0; i < 5; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(2); } }

    private static MainWindow Open(AppSettings? settings = null)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(settings ?? new AppSettings(), []);
        w.Show();
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!w.StartupCompleted && DateTime.UtcNow < until) Jobs();
        Assert.True(w.StartupCompleted);
        w.Editor.TextArea.Focus();
        Jobs();
        return w;
    }

    private static MenuItem Top(MainWindow w, string key) => w.MainMenu.Items.OfType<MenuItem>().Single(i => (string?)i.Header == Loc.T(key));

    private static void Key_(MainWindow w, Key key, RawInputModifiers with, string? symbol)
    {
        w.KeyPress(key, with, PhysicalKey.None, symbol);
        w.KeyRelease(key, with, PhysicalKey.None, symbol);
        Jobs();
    }

    private static string Letters(params string[] labels) =>
        string.Concat(AccessKeys.Choose([.. labels.Select(l => (l, '\0'))]).Select((at, i) => at < 0 ? '-' : labels[i][at]));

    [Fact]
    public void Letters_AreTheFirstOnes_ThenOfOtherWords_ThenAny_AndNeverTwice()
    {
        Assert.Equal("Sav", Letters("Save", "Save as", "Save v"));
        Assert.Equal("Pom", Letters("Plik", "Porównaj", "Pomoc"));
        // Paste takes a letter that another can do without; Cut keeps its first one.
        Assert.Equal("CBxa", Letters("Cx", "B", "Bax", "Ca"));
        Assert.Equal("H12", Letters("Heading", "Heading 1", "Heading 2"));
        Assert.Equal("--", Letters("Файл", "ąęł"));     // nothing a Latin keyboard types without AltGr
        Assert.Equal("a-", Letters("ła", "ąa"));
        Assert.Equal([0, -1], AccessKeys.Choose([("Alfa", '\0'), ("Beta", 'C')])); // its key is C: no other letter
    }

    [AvaloniaFact]
    public void AltWithALetter_OpensItsMenu_AndTheLetterRunsTheCommand_ButAltGrDoesNot()
    {
        var w = Open();
        var file = Top(w, "Menu.File");
        char letter = AccessKeys.LetterOf(file)!.Value;
        Key KeyOf(char c) => Key.A + (c - 'A');
        Key_(w, KeyOf(letter), RawInputModifiers.Control | RawInputModifiers.Alt, "ś");
        Assert.False(w.MainMenu.IsOpen);
        Key_(w, KeyOf(letter), RawInputModifiers.Alt, char.ToLowerInvariant(letter).ToString());
        Assert.True(file.IsSubMenuOpen);
        var item = file.Items.OfType<MenuItem>().Single(i => (string?)i.Header == Loc.T("Menu.File.New"));
        char newLetter = AccessKeys.LetterOf(item)!.Value;
        var text = item.GetVisualDescendants().OfType<AccessText>().First();
        Assert.True(text.ShowAccessKey); // underlined in an open menu
        int before = ((OpenFilesModel)w.DataContext!).Documents.Count;
        Key_(w, KeyOf(newLetter), RawInputModifiers.None, char.ToLowerInvariant(newLetter).ToString());
        Assert.Equal(before + 1, ((OpenFilesModel)w.DataContext!).Documents.Count);
        w.Close();
    }

    [AvaloniaFact]
    public void TheLettersOfTheBar_ShowWhileAltIsHeld_NotForAltGr()
    {
        var w = Open();
        bool Shown() => Top(w, "Menu.File").GetVisualDescendants().OfType<AccessText>().First().ShowAccessKey;
        w.KeyPress(Key.RightAlt, RawInputModifiers.Control | RawInputModifiers.Alt, PhysicalKey.AltRight, null);
        Assert.False(Shown());
        w.KeyRelease(Key.RightAlt, RawInputModifiers.None, PhysicalKey.AltRight, null);
        Jobs();
        w.KeyPress(Key.LeftAlt, RawInputModifiers.Alt, PhysicalKey.AltLeft, null);
        Assert.True(Shown());
        w.Close();
    }

    [AvaloniaFact]
    public void EveryLanguage_HasLettersInTheBar_NoneTwice_NoneOfTheAltShortcuts()
    {
        string before = Loc.Language;
        try
        {
            foreach (string language in new[] { "pl", "en", "isv", "neolatino", "folkspraak" })
            {
                Loc.Load(language);
                var w = Open(new AppSettings { Language = language });
                var letters = w.MainMenu.Items.OfType<MenuItem>().Select(AccessKeys.LetterOf).ToList();
                Assert.DoesNotContain(null, letters);
                Assert.Equal(letters.Count, letters.Distinct().Count());
                Assert.DoesNotContain('Z', letters); // Alt+Z: word wrap
                Assert.DoesNotContain('Q', letters);
                w.Close();
            }
        }
        finally { Loc.Load(before); }
    }

    [AvaloniaFact]
    public void ARecentFile_KeepsTheUnderscoresOfItsName_AndHasNoLetter()
    {
        var w = Open(new AppSettings { RecentFiles = ["C:/x/my_long_name.txt"] });
        var file = Top(w, "Menu.File");
        file.IsSubMenuOpen = true;
        Jobs();
        var recent = file.Items.OfType<MenuItem>().Single(i => (string?)i.Header == Loc.T("Menu.File.Recent"));
        recent.IsSubMenuOpen = true;
        Jobs();
        var item = recent.Items.OfType<MenuItem>().First();
        Assert.Null(AccessKeys.LetterOf(item));
        Assert.Equal("my__long__name.txt", item.GetVisualDescendants().OfType<AccessText>().First().Text); // "__" is drawn as "_"
        w.Close();
    }

    [AvaloniaFact]
    public void AContextMenu_RunsTheItemOfALetter()
    {
        var w = Open();
        int ran = 0;
        var item = new MenuItem { Header = "Copy" };
        item.Click += (_, _) => ran++;
        var inner = new MenuItem { Header = "Paste" };
        inner.Click += (_, _) => ran += 10;
        var sub = new MenuItem { Header = "More", Items = { inner } };
        var menu = new ContextMenu { Items = { item, sub } };
        void Letter(Key key) { menu.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key }); Jobs(); }
        menu.Open(w.Editor);
        Jobs();
        Letter(Key.X);
        Assert.True(menu.IsOpen);
        Letter(Key.M);
        Assert.True(sub.IsSubMenuOpen);
        Letter(Key.P);
        Assert.Equal(10, ran);
        Assert.False(menu.IsOpen);
        menu.Open(w.Editor);
        Jobs();
        Letter(Key.C);
        Assert.Equal(11, ran);
        w.Close();
    }

    [AvaloniaFact]
    public void TheFilesWindow_HasTheSameLettersInEveryLanguage_AndAltRIsNoneOfThem()
    {
        // User's decision: the search shortcuts are those of Visual Studio, not chosen anew for each language.
        string before = Loc.Language;
        try
        {
            foreach (string language in new[] { "en", "pl", "isv", "isv-Cyrl", "neolatino", "folkspraak" })
            {
                Loc.Load(language);
                var w = Open(new AppSettings { Language = language });
                w.RunCommand("search.findInFiles");
                Jobs();
                var dlg = w.OwnedWindows.OfType<FindWindow>().Single();
                var controls = dlg.GetVisualDescendants().OfType<ContentControl>().Where(c => c.Content is string).ToList();
                foreach (var c in controls)
                    if (AccessKeys.LetterOf(c) is { } shown) Assert.Equal(c.GetValue(AccessKeys.FixedProperty), shown);
                Assert.Equal("ABCDEFHILMNOPSTUWXY", string.Concat(controls.Select(c => c.GetValue(AccessKeys.FixedProperty)).Where(c => c != '\0').Order()));
                if (language == "en") // underlined, every one of them
                    Assert.All(controls.Where(c => c.GetValue(AccessKeys.FixedProperty) != '\0'), c => Assert.NotNull(AccessKeys.LetterOf(c)));
                // It works also where the label does not have the letter.
                void Press(Key key) { dlg.KeyPress(key, RawInputModifiers.Alt, PhysicalKey.None, null); Jobs(); }
                Press(Key.T);
                Assert.Equal(FilesScope.CurrentDocument, dlg.Scope);
                Press(Key.S); // off for the current document
                Press(Key.O);
                Assert.Equal(FilesScope.Folder, dlg.Scope);
                Assert.True(dlg.FileOptions.Recursive);
                Press(Key.S);
                Assert.False(dlg.FileOptions.Recursive);
                w.Close();
            }
        }
        finally { Loc.Load(before); }
    }

    [AvaloniaFact]
    public void TheFilesWindow_UnderlinesItsAltKeys_AndALabelsLetterGoesToItsField()
    {
        string before = Loc.Language;
        try
        {
            Loc.Load("en");
            var w = Open(new AppSettings { Language = "en" });
            w.RunCommand("search.findInFiles");
            Jobs();
            var dlg = w.OwnedWindows.OfType<FindWindow>().Single();
            char? Of(string key) => AccessKeys.LetterOf(dlg.GetVisualDescendants().OfType<ContentControl>().First(c => c.Content as string == Loc.T(key)));
            Assert.Equal('C', Of("Find.MatchCase"));
            Assert.Equal('W', Of("Find.WholeWord"));
            Assert.Equal('X', Of("Find.ModeExtended"));
            Assert.Equal('E', Of("Find.ModeRegex"));
            Assert.Equal('A', Of("Find.ReplaceAll"));
            char letter = Of("Find.Directory")!.Value;
            dlg.KeyPress(Key.A + (letter - 'A'), RawInputModifiers.Alt, PhysicalKey.None, char.ToLowerInvariant(letter).ToString());
            Jobs();
            Assert.Equal(dlg.GetVisualDescendants().OfType<Label>().First(l => l.Content as string == Loc.T("Find.Directory")).Target, dlg.FocusManager!.GetFocusedElement());
            var all = dlg.GetVisualDescendants().OfType<ContentControl>().Select(AccessKeys.LetterOf).Where(c => c is not null).ToList();
            Assert.Equal(all.Count, all.Distinct().Count());
            w.Close();
        }
        finally { Loc.Load(before); }
    }
}
