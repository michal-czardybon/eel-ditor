using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using EelDitor.App.Services;
using EelDitor.App.Views;

namespace EelDitor.App.Tests;

public class ErrorDialogTests
{
    private static MainWindow Open()
    {
        SettingsStore.UseDirectory(TestDirs.New());
        ErrorDialog.ResetForTests();
        var w = new MainWindow(new AppSettings(), []);
        w.Show();
        Until(() => w.StartupCompleted);
        return w;
    }

    private static void Until(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(30);
        while (!done() && DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
        Assert.True(done());
        Dispatcher.UIThread.RunJobs();
    }

    private static Exception Thrown(string message)
    {
        try { throw new InvalidOperationException(message); }
        catch (InvalidOperationException ex) { return ex; }
    }

    private static string Details(Window dialog) => dialog.GetVisualDescendants().OfType<TextBox>().Single().Text!;

    [AvaloniaFact]
    public async Task AnError_IsShownWithDetailsToCopy_AndNotOverAndOver()
    {
        var w = Open();
        var opened = new List<Window>();
        Dialogs.DialogOpened += opened.Add;
        try
        {
            w.RunCommand("view.splitStacked");
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var ex = Thrown("cannot read " + Path.Combine(home, "a.md"));
            w.ReportError(ex);
            Until(() => opened.Count == 1);
            var dialog = opened[0];
            string details = Details(dialog);
            Assert.Contains("Eel-ditor ", details);
            Assert.Contains("Last command: view.splitStacked", details);
            Assert.Contains("InvalidOperationException: cannot read ~", details);
            Assert.Contains(nameof(Thrown), details); // the stack
            Assert.DoesNotContain(home, details, StringComparison.OrdinalIgnoreCase);

            Assert.Equal("https://github.com/michal-czardybon/eel-ditor/issues", dialog.GetVisualDescendants().OfType<HyperlinkButton>().Single().NavigateUri!.OriginalString);

            // The same error meanwhile adds nothing, another one goes into the same dialog.
            w.ReportError(ex);
            w.ReportError(new ArgumentException("another"));
            Dispatcher.UIThread.RunJobs();
            Assert.Single(opened);
            Assert.StartsWith(details, Details(dialog));
            Assert.Contains("ArgumentException: another", Details(dialog));

            // Typing goes on when the dialog comes: a space presses no button.
            dialog.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
            dialog.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Assert.True(dialog.IsVisible);
            var copy = dialog.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, Loc.T("Error.CopyDetails")));
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => Equals(copy.Content, Loc.T("Error.DetailsCopied")));
            Assert.Equal(Details(dialog), await dialog.Clipboard!.TryGetTextAsync());

            dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Until(() => !dialog.IsVisible);
            w.ReportError(ex); // right after closing: the status bar only
            Dispatcher.UIThread.RunJobs();
            Assert.Single(opened);
        }
        finally { Dialogs.DialogOpened -= opened.Add; }
        w.Close();
    }

    [AvaloniaFact]
    public void AStartedOperation_DoesNotKeepItsErrorToItself()
    {
        var errors = new List<Exception>();
        void Handler(object sender, DispatcherUnhandledExceptionEventArgs e) { errors.Add(e.Exception); e.Handled = true; }
        Dispatcher.UIThread.UnhandledException += Handler;
        try
        {
            static async Task Fail(Exception ex) { await Task.Delay(1); throw ex; }
            Fail(new OperationCanceledException()).Watch();
            Fail(new InvalidOperationException("x")).Watch();
            Until(() => errors.Count > 0);
            Thread.Sleep(50);
            Dispatcher.UIThread.RunJobs();
            Assert.IsType<InvalidOperationException>(Assert.Single(errors));
        }
        finally { Dispatcher.UIThread.UnhandledException -= Handler; }
    }
}
