using Avalonia;
using Avalonia.Headless;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Themes.Fluent;

[assembly: AvaloniaTestApplication(typeof(EelDitor.App.Tests.TestApp))]

namespace EelDitor.App.Tests;

public sealed class TestApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        Styles.Add(new StyleInclude(new Uri("avares://EelDitor.App.Tests")) { Source = new Uri("avares://AvaloniaEdit/Themes/Fluent/AvaloniaEdit.xaml") });
        Styles.Add(new StyleInclude(new Uri("avares://EelDitor.App.Tests")) { Source = new Uri("avares://EelDitor/Views/Styles.axaml") });
        EelDitor.App.Services.Loc.Load("pl");
        EelDitor.App.Services.Shortcuts.MacForTests = false;
        EelDitor.App.Editor.MarkdownParagraphs.Register();
        EelDitor.App.Views.AccessKeys.Register();
        EelDitor.App.Views.ContextMenus.Register();
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        // Never touch the user's settings and session in %APPDATA%.
        string dir = Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Environment.ProcessId.ToString());
        Environment.SetEnvironmentVariable("EELDITOR_CONFIG_DIR", dir);
        var builder = AppBuilder.Configure<TestApp>().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });
        var headless = builder.WindowingSubsystemInitializer!;
        return builder.UseWindowingSubsystem(() => { OwnDispatcher(); headless(); OwnFonts(); }, "Headless");
    }

    /// <summary>
    /// A font manager for this test only. <b>Why:</b> Avalonia makes one when first asked and keeps it for the test, but a thread of the
    /// test before could put one where all tests look. The end of the next test closed it, and every test after that failed with
    /// "KeyNotFoundException: fonts:SystemFonts".
    /// </summary>
    private static void OwnFonts()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var fonts = typeof(Avalonia.Media.FontManager);
        var locator = typeof(AvaloniaLocator).GetProperty("CurrentMutable", hidden)?.GetValue(null);
        var platform = fonts.Assembly.GetType("Avalonia.Platform.IFontManagerImpl");
        if (platform is null || locator?.GetType().GetField("_registry", hidden)?.GetValue(locator) is not Dictionary<Type, Func<object?>> services
            || !services.TryGetValue(platform, out var made))
            throw new InvalidOperationException("Avalonia keeps its font manager in another way now: see whether this is still needed.");
        var own = Activator.CreateInstance(fonts, hidden, null, [made()], null);
        services[fonts] = () => own;
    }

    /// <summary>
    /// Makes the test's dispatcher before the platform is set up. <b>Why:</b> each test gets a new one, made without a lock by whoever
    /// asks first. A thread left by the test before (a file watched, a git command ending) that asked before the platform was there got
    /// one that runs no frames and no timers: "PlatformNotSupportedException" in 1 ms, or a window that waited 30 s for its file; about
    /// one test in a thousand. The app itself makes its dispatcher once.
    /// </summary>
    private static void OwnDispatcher()
    {
        const System.Reflection.BindingFlags hidden = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var dispatcher = typeof(Avalonia.Threading.Dispatcher);
        var kept = dispatcher.GetField("s_uiThread", hidden);
        var loop = typeof(Avalonia.Controls.Window).Assembly.GetType("Avalonia.Controls.Platform.ManagedDispatcherImpl");
        if (kept is null || loop is null) throw new InvalidOperationException("Avalonia makes its dispatcher in another way now: see whether this is still needed.");
        var own = Activator.CreateInstance(dispatcher, hidden, null, [Activator.CreateInstance(loop, hidden, null, [null], null)], null);
        kept.SetValue(null, own); // never null from here on, so nobody makes another
        Thread.Sleep(1);
        kept.SetValue(null, own); // over one that a thread was still making
    }
}

/// <summary>A fresh, empty settings folder, so a window does not restore files left by another test.</summary>
public static class TestDirs
{
    public static string New() => Path.Combine(Path.GetTempPath(), "EelDitor.Tests", Guid.NewGuid().ToString("N"));
}
