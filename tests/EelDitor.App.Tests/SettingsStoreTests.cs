using Avalonia.Headless.XUnit;
using EelDitor.App.Services;

namespace EelDitor.App.Tests;

public class SettingsStoreTests
{
    [AvaloniaFact]
    public void TwoWindows_KeepEachOthersChanges()
    {
        // Each window wrote its whole copy, loaded at its start: a theme set in one window was undone when another
        // (a solution window, a --new-window) saved, and so were the recent files (docs/CODE_REVIEW.md, 5).
        SettingsStore.UseDirectory(TestDirs.New());
        var first = new AppSettings { FontSize = 15 };
        first.RecentFiles.Add("old.md");
        SettingsStore.Save(first); // what both windows start from
        var main = SettingsStore.Load();
        var solution = SettingsStore.Load();

        main.Theme = AppTheme.Light;
        main.RecentFiles.Insert(0, "main.md");
        SettingsStore.Save(main);
        solution.FindHistory.Insert(0, "needle");
        solution.RecentFiles.Insert(0, "solution.md");
        solution.RecentFiles.Remove("old.md");
        SettingsStore.Save(solution);
        main.FontSize = 16;
        SettingsStore.Save(main); // writes its font size only: the solution window's changes stay

        var next = SettingsStore.Load();
        Assert.Equal(AppTheme.Light, next.Theme);
        Assert.Equal(16, next.FontSize);
        Assert.Equal(["needle"], next.FindHistory);
        Assert.Equal(["solution.md", "main.md"], next.RecentFiles); // "old.md" was removed by the solution window
        Assert.Empty(Directory.GetFiles(SettingsStore.Directory, "*.tmp"));
    }

    [AvaloniaFact]
    public void TwoWindowsAddingToOneList_KeepBothAdditions()
    {
        // The merged list was cut to the longer of the two windows' lists: when each window added one entry, the other
        // window's entry was dropped (a recent file; a hint, which then came up again).
        SettingsStore.UseDirectory(TestDirs.New());
        var first = new AppSettings();
        first.RecentFiles.Add("old.md");
        first.SeenHints.Add("h1");
        SettingsStore.Save(first);
        var main = SettingsStore.Load();
        var solution = SettingsStore.Load();

        main.RecentFiles.Insert(0, "main.md");
        main.SeenHints.Add("h2");
        SettingsStore.Save(main);
        solution.RecentFiles.Insert(0, "solution.md");
        solution.SeenHints.Add("h3");
        SettingsStore.Save(solution);

        var next = SettingsStore.Load();
        Assert.Equal(["solution.md", "main.md", "old.md"], next.RecentFiles); // what both added before the older ones
        Assert.Equal(["h1", "h2", "h3"], next.SeenHints.Order());
    }

    [AvaloniaFact]
    public void AMergedList_KeepsItsLimit()
    {
        // Each list keeps no more entries than the editor keeps in it.
        SettingsStore.UseDirectory(TestDirs.New());
        var first = new AppSettings();
        for (int i = 0; i < AppSettings.MaxRecentFiles; i++) first.RecentFiles.Add($"f{i}.md");
        SettingsStore.Save(first);
        var main = SettingsStore.Load();
        var solution = SettingsStore.Load();

        main.RecentFiles.Insert(0, "main.md");
        main.RecentFiles.RemoveAt(main.RecentFiles.Count - 1);
        SettingsStore.Save(main);
        solution.RecentFiles.Insert(0, "solution.md");
        solution.RecentFiles.RemoveAt(solution.RecentFiles.Count - 1);
        SettingsStore.Save(solution);

        var next = SettingsStore.Load();
        Assert.Equal(AppSettings.MaxRecentFiles, next.RecentFiles.Count);
        Assert.Equal(["solution.md", "main.md", "f0.md"], next.RecentFiles[..3]); // the oldest one goes
    }
}
