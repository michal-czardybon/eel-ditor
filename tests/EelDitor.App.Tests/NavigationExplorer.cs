using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.App.Views;
using EelDitor.Core.Git;
using Xunit;

namespace EelDitor.App.Tests;

/// <summary>
/// Random walks between files, comparisons and views, drawing a frame after every step (exceptions of the renderer
/// only show then). Nothing may throw, and after a walk the editor must show the active file again. Slow and dependent
/// on timing, so it runs only with EELDITOR_EXPLORE=1 (EELDITOR_EXPLORE_SEED, _COUNT, _REPORT narrow or record a run);
/// what it finds gets its own test.
/// </summary>
public class NavigationExplorer
{
    private static readonly string[] Excluded =
    [
        "file.open", "file.openFolder", "file.openSolution", "file.saveAs", "file.saveAll", "file.exit", "file.exportPdf", "file.exportHtml", "file.print", "file.reveal",
        "file.console", "file.new", "diff.file", "diff.files", "diff.folders", "settings.open", "help.about", "git.log", "git.repoLog", "git.fileRepoLog", "md.image",
    ];

    private static async Task Git(string dir, params string[] args)
    {
        var r = await GitService.Run(dir, args, CancellationToken.None);
        Assert.True(r.ExitCode == 0, r.Error);
    }

    private static async Task<string> Repository()
    {
        string root = TestDirs.New();
        Directory.CreateDirectory(root);
        await Git(root, "init", "-q", "-b", "main");
        await Git(root, "config", "user.email", "t@example.invalid");
        await Git(root, "config", "user.name", "T");
        await Git(root, "config", "core.autocrlf", "false");
        string lines = string.Concat(Enumerable.Range(1, 60).Select(i => $"line {i} with some words in it\n"));
        var files = new Dictionary<string, string>
        {
            ["a.txt"] = lines,
            ["b.md"] = "# Title\n\nSome **bold** text.\n\n| A | B |\n|---|---|\n| 1 | 2 |\n\n- one\n- two\n\n" + lines,
            ["c.csv"] = "name,count\nx,1\ny,2\n",
            ["d.cs"] = "class A\n{\n    // comment\n    int x = 1;\n}\n",
            ["short.txt"] = "one\n",
        };
        foreach (var (name, text) in files) File.WriteAllText(Path.Combine(root, name), text);
        File.WriteAllBytes(Path.Combine(root, "e.bin"), [1, 2, 0, 3, 4, 5, 6, 7]);
        await Git(root, "add", ".");
        await Git(root, "commit", "-q", "-m", "init");
        foreach (var (name, text) in files) File.WriteAllText(Path.Combine(root, name), text.Replace("1", "one") + "added\n");
        await Git(root, "add", "d.cs");
        File.WriteAllText(Path.Combine(root, "new.txt"), "new\n");
        File.Delete(Path.Combine(root, "short.txt"));
        return root;
    }

    /// <summary>Looking around: nothing here edits, so no text may change and a comparison shows the active file.</summary>
    private static readonly string[] Looking =
    [
        "nav.back", "nav.forward", "view.nextDoc", "view.prevDoc", "view.map", "view.gitPanel", "view.filesPanel", "view.preview",
        "view.secondary", "view.swapPanes", "view.sidebar", "view.wrap", "view.whitespace", "diff.head", "diff.disk", "diff.close",
        "diff.words", "diff.sync", "diff.next", "diff.prev", "edit.selectAll", "edit.copy", "search.next", "git.blame", "view.hex",
    ];

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RandomWalks_BetweenFilesAndComparisons_NeverThrow(bool onlyLooking)
    {
        if (Environment.GetEnvironmentVariable("EELDITOR_EXPLORE") != "1" || !GitService.IsAvailable) return;
        int first = int.TryParse(Environment.GetEnvironmentVariable("EELDITOR_EXPLORE_SEED"), out int s) ? s : 0;
        var failures = new Dictionary<string, string>();
        // Delayed jobs (also of a window already closed) are collected too, not left to end the test.
        var errors = new List<Exception>();
        void Unhandled(object sender, DispatcherUnhandledExceptionEventArgs e) { errors.Add(e.Exception); e.Handled = true; }
        Dispatcher.UIThread.UnhandledException += Unhandled;
        string? report = Environment.GetEnvironmentVariable("EELDITOR_EXPLORE_REPORT");
        try
        {
            int count = int.TryParse(Environment.GetEnvironmentVariable("EELDITOR_EXPLORE_COUNT"), out int c) ? c : 150;
            for (int seed = first; seed < first + count; seed++)
            {
                string root = await Repository();
                Walk(seed, root, 90, onlyLooking, errors, failures);
                if (report is not null) File.WriteAllText(report, $"seeds up to {seed}\n\n" + string.Join("\n\n", failures.Values));
                if (failures.Count >= 12) break;
            }
        }
        finally { Dispatcher.UIThread.UnhandledException -= Unhandled; }
        Assert.True(failures.Count == 0, string.Join("\n\n", failures.Values));
    }

    private static void Walk(int seed, string root, int steps, bool onlyLooking, List<Exception> errors, Dictionary<string, string> failures)
    {
        SettingsStore.UseDirectory(TestDirs.New());
        var random = new Random(seed);
        var trail = new List<string>();
        void Opened(Window dialog) => Dispatcher.UIThread.Post(() =>
        {
            var buttons = dialog.GetVisualDescendants().OfType<Button>().ToList();
            if (buttons.Count == 0) dialog.Close();
            else buttons[random.Next(buttons.Count)].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        });
        Dialogs.DialogOpened += Opened;
        MainWindow? w = null;
        try
        {
            string[] names = ["a.txt", "b.md", "c.csv", "d.cs", "e.bin", "new.txt"];
            w = new MainWindow(new AppSettings(), [.. names.Select(n => Path.Combine(root, n))]);
            w.Show();
            var until = DateTime.UtcNow.AddSeconds(30);
            while (!w.StartupCompleted && DateTime.UtcNow < until) Frame();
            var window = w;
            var files = (OpenFilesModel)window.DataContext!;
            var commands = window.CommandGestures().Keys.Where(k => onlyLooking ? Looking.Contains(k) : !Excluded.Contains(k)).Order().ToList();
            var texts = files.Documents.ToDictionary(d => d, d => d.Document.Text);

            for (int step = 0; step < steps && errors.Count == 0; step++)
            {
                trail.Add(Act(window, files, commands, random, root, onlyLooking));
                Frame();
                if (random.Next(3) == 0) { Thread.Sleep(60); Frame(); }
                foreach (var owned in window.OwnedWindows.ToList())
                    if (random.Next(4) == 0) owned.Close();
                var diff = window.CurrentDiffView;
                var active = files.Active;
                if (diff is null && active is { IsHex: false } && (!window.Editor.IsVisible || !ReferenceEquals(window.Editor.Document, active.Document)))
                    errors.Add(new Exception($"the editor does not show the active file {active.FileName} (visible={window.Editor.IsVisible})"));
                if (!window.Editor.IsVisible && window.Editor.SelectionLength > 0)
                    errors.Add(new Exception("a hidden editor holds a selection"));
                if (!onlyLooking) continue;
                foreach (var d in files.Documents)
                {
                    // (A file shown as bytes at first has no text to compare with.)
                    if (texts.TryGetValue(d, out var original) && original.Length > 0 && d.Document.Text != original && !d.IsHex)
                        errors.Add(new Exception($"{d.FileName} changed by looking around"));
                    if (d.IsDirty) errors.Add(new Exception($"{d.FileName} became unsaved by looking around"));
                }
                // A comparison with an editable side belongs to the file the header and the commands are about.
                if (diff is { RightEditable: true } && active is not null && !ReferenceEquals(diff.RightEditor.Document, active.Document))
                    errors.Add(new Exception($"the comparison's working side is not the active file {active.FileName}"));
            }
        }
        catch (Exception ex)
        {
            errors.Add(ex);
        }
        finally
        {
            Dialogs.DialogOpened -= Opened;
            try
            {
                w?.SimulateCrashForTests();
                foreach (var owned in w?.OwnedWindows.ToList() ?? []) owned.Close();
                w?.Close();
                Dispatcher.UIThread.RunJobs();
            }
            catch (Exception ex) { errors.Add(ex); }
            App.ApplyTheme(AppTheme.Dark);
        }
        foreach (var thrown in errors)
        {
            var error = thrown;
            while (error is System.Reflection.TargetInvocationException { InnerException: { } inner }) error = inner;
            var at = (error.StackTrace ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("at ")).Take(14);
            string key = error.GetType().Name + string.Join("|", at.Take(3)) + (error.GetType() == typeof(Exception) ? error.Message : "");
            if (!failures.ContainsKey(key))
                failures[key] = $"seed {seed}: {error.GetType().Name}: {error.Message}\n  {string.Join("\n  ", at)}\n  last steps: {string.Join(" / ", trail.TakeLast(10))}";
        }
        errors.Clear();

        static void Frame()
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>One random thing a user can do; returns its description.</summary>
    private static string Act(MainWindow w, OpenFilesModel files, List<string> commands, Random random, string root, bool onlyLooking)
    {
        var diff = w.CurrentDiffView;
        int what = random.Next(16);
        if (onlyLooking && what is 8 or 9 or 10) what = 12;     // no disk changes, typing or editing keys
        switch (what)
        {
            case 0 or 1 when files.Documents.Count > 0:
                var doc = files.Documents[random.Next(files.Documents.Count)];
                w.Activate(doc);
                return "activate " + doc.FileName;
            case 2 or 3:
                var editors = w.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().Where(e => e.IsEffectivelyVisible && e.Document.TextLength > 0).ToList();
                if (editors.Count == 0) return "no editor";
                var editor = editors[random.Next(editors.Count)];
                int start = random.Next(editor.Document.TextLength);
                editor.Select(start, random.Next(1, Math.Min(300, editor.Document.TextLength - start) + 1));
                if (random.Next(2) == 0) editor.TextArea.Focus();
                return $"select in {(ReferenceEquals(editor, w.Editor) ? "editor" : "another editor")} {start}";
            case 4 or 5:
                w.SideTabs.SelectedItem = w.GitTab;
                var panel = w.GetVisualDescendants().OfType<GitPanel>().SingleOrDefault();
                if (panel is null) return "git tab";
                bool staged = random.Next(3) == 0;
                string[] changed = ["a.txt", "b.md", "c.csv", "d.cs", "new.txt", "short.txt"];
                string name = changed[random.Next(changed.Length)];
                panel.SelectRows(staged, r => r.Name == name);
                return $"git row {name}{(staged ? " (staged)" : "")}";
            case 6:
                string compare = random.Next(2) == 0 ? "diff.head" : "diff.disk";
                if (w.CommandCanExecute(compare)) w.RunCommand(compare);
                return compare;
            case 7:
                if (diff is null) return "no diff";
                switch (random.Next(4))
                {
                    case 0: diff.WordMode = !diff.WordMode; return "word mode";
                    case 1: w.CloseDiff(); return "close diff";
                    case 2: diff.GoToChange(random.Next(2) * 2 - 1); return "go to change";
                    default: diff.SyncScroll = !diff.SyncScroll; return "sync scroll";
                }
            case 8:
                string file = Path.Combine(root, new[] { "a.txt", "b.md", "c.csv", "d.cs", "e.bin" }[random.Next(5)]);
                try
                {
                    if (random.Next(5) == 0) File.Delete(file);
                    else File.WriteAllText(file, random.Next(3) == 0 ? "short\n" : "changed outside\n" + new string('x', random.Next(200)) + "\n");
                }
                catch (IOException) { }
                return "disk change " + Path.GetFileName(file);
            case 9:
                string text = new[] { "x", "**", "|", "\n", "abc " }[random.Next(5)];
                w.KeyTextInput(text);
                return "type";
            case 10:
                var key = new[] { Key.Escape, Key.Enter, Key.Delete, Key.Back, Key.Tab, Key.PageDown, Key.End, Key.Home, Key.Down, Key.Up }[random.Next(10)];
                var modifiers = random.Next(4) == 0 ? RawInputModifiers.Shift : random.Next(6) == 0 ? RawInputModifiers.Control : RawInputModifiers.None;
                w.KeyPress(key, modifiers, PhysicalKey.None, null);
                return $"key {modifiers}+{key}";
            case 11:
                w.Width = random.Next(2) == 0 ? 500 : 1200;
                w.Height = random.Next(2) == 0 ? 300 : 800;
                return "resize";
            default:
                string id = commands[random.Next(commands.Count)];
                if (!w.CommandCanExecute(id)) return "off " + id;
                w.RunCommand(id);
                return id;
        }
    }
}
