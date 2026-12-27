using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        if (Shortcuts.IsMac) Avalonia.Controls.NativeMenu.SetMenu(this, MacMenu.ProgramMenu());
        Editor.MarkdownParagraphs.Register();
        Views.AccessKeys.Register();
        Views.ContextMenus.Register();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        StartupTrace.Mark("framework initialized");
        _ = EelDitor.Core.Git.GitService.AvailableAsync(); // probe git in the background, never on the UI thread
        var settings = SettingsStore.Load();
        Loc.Load(settings.Language);
        ApplyTheme(settings.Theme);
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // A bug in one command must not take the whole editor (and unsaved work) down with it.
            Avalonia.Threading.Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                ErrorLog.Write(e.Exception);
                e.Handled = true;
                (desktop.MainWindow as MainWindow)?.ReportError(e.Exception);
            };
            TaskScheduler.UnobservedTaskException += (_, e) => { ErrorLog.Write(e.Exception); e.SetObserved(); };
            // The process is going down: a last backup of the unsaved documents.
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (e.ExceptionObject is Exception ex) ErrorLog.Write(ex);
                (desktop.MainWindow as MainWindow)?.BackUpBeforeCrash();
            };
            desktop.ShutdownMode = Avalonia.Controls.ShutdownMode.OnMainWindowClose;
            var stop = new CancellationTokenSource();
            desktop.Exit += (_, _) => stop.Cancel();
            // Listening starts before the window is made (restoring backups can take seconds): files handed over
            // meanwhile are posted to the UI thread, which runs them once the window exists.
            MainWindow? window = null;
            // A solution, folder, git, --new-window or --wait window takes no files from other starts: they go to the main window.
            if (SingleInstance.TakesFilesFromOtherStarts(Program.StartupArgs))
                SingleInstance.Listen(files => Avalonia.Threading.Dispatcher.UIThread.Post(() => window?.OpenFromOtherInstanceAsync(files).Watch()), stop.Token);
            StartupTrace.Mark("main window: create");
            window = new MainWindow(settings, Program.StartupArgs) { GreetsNewUsers = true };
            StartupTrace.Mark("main window: created");
            desktop.MainWindow = window;
            // macOS hands the files opened from Finder (Open With, a double click, a drop on the Dock icon) to the
            // running program, not as arguments (reported by a macOS user: nothing happened).
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
                activatable.Activated += (_, e) =>
                {
                    if (FinderFiles(e) is { Length: > 0 } files)
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => window?.OpenFromOtherInstanceAsync(files).Watch());
                };
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>The local paths of the files an activation opens (Finder on macOS); empty for another activation.</summary>
    internal static string[] FinderFiles(ActivatedEventArgs e) =>
        e is FileActivatedEventArgs opened ? [.. opened.Files.Select(f => f.TryGetLocalPath()).OfType<string>()] : [];

    public static void ApplyTheme(AppTheme theme)
    {
        if (Current is null) return;
        Current.RequestedThemeVariant = theme switch
        {
            AppTheme.Dark => ThemeVariant.Dark,
            AppTheme.Light => ThemeVariant.Light,
            _ => ThemeVariant.Default,
        };
    }
}
