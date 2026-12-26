using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

/// <summary>What the usability review of 2026-12-26 found.</summary>
public class UsabilityTests
{
    private static MainWindow Open()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var w = new MainWindow(new AppSettings(), []);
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
        var menus = w.CommandsByMenu();
        string MenuOf(string id) => menus.Single(m => m.Commands.Any(c => c.Id == id)).Menu;
        Assert.Equal(Loc.T("Menu.Navigate"), MenuOf("nav.back"));
        Assert.Equal(Loc.T("Menu.Navigate"), MenuOf("search.nextBookmark"));
        Assert.Equal(Loc.T("Menu.Compare"), MenuOf("conflict.next"));
        Assert.Equal(Loc.T("Menu.Edit"), MenuOf("wrap.reflow"));
        Assert.Equal(["help.shortcuts"], menus[^1].Commands.Where(c => c.Gestures.Length > 0).Select(c => c.Id));
        // A command with a shortcut and no menu would be missing in the list.
        var listed = menus.SelectMany(m => m.Commands).Select(c => c.Id).ToHashSet();
        Assert.Empty(w.CommandGestures().Where(c => c.Value.Length > 0 && !listed.Contains(c.Key)).Select(c => c.Key));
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
        Assert.True(intro.Page.Children.Count > 10);
        string text = QuickStartWindow.Text();
        Assert.Contains(Loc.T("Side.Files"), text);
        Assert.Contains(Loc.T("Menu.View.WordWrap"), text);
        intro.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(w.OwnedWindows.OfType<QuickStartWindow>());
        w.Close();
    }
}
