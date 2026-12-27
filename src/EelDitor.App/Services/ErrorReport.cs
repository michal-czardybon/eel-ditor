using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Threading;

namespace EelDitor.App.Services;

/// <summary>What is told about an unexpected error: the text the user can send to the developer.</summary>
public static class ErrorReport
{
    /// <summary>The command run last (its id, as in the code): often the one that failed.</summary>
    public static string? LastCommand { get; set; }

    /// <summary>The error with what is needed to look into it. The user's folder is written as "~": its name is a person's.</summary>
    public static string Details(Exception ex, DateTime time)
    {
        var sb = new StringBuilder();
        sb.Append(AppInfo.Name).Append(' ').Append(typeof(ErrorReport).Assembly.GetName().Version?.ToString(3)).Append('\n');
        sb.Append(RuntimeInformation.OSDescription).Append(", ").Append(RuntimeInformation.ProcessArchitecture)
            .Append(", ").Append(RuntimeInformation.FrameworkDescription).Append('\n');
        sb.Append("Time: ").Append(time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n');
        if (LastCommand is { } command) sb.Append("Last command: ").Append(command).Append('\n');
        sb.Append('\n').Append(ex.ToString().Replace("\r\n", "\n"));
        return WithoutHome(sb.ToString());
    }

    internal static string WithoutHome(string text)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/');
        if (home.Length < 4) return text;
        return text.Replace(home, "~", StringComparison.OrdinalIgnoreCase)
            .Replace(home.Replace('\\', '/'), "~", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The same error again: of the same type from the same place.</summary>
    internal static string Signature(Exception ex)
    {
        var inner = ex.GetBaseException();
        return inner.GetType().FullName + "\n" + string.Join("\n", (inner.StackTrace ?? inner.Message).Split('\n').Take(4));
    }
}

/// <summary>Operations started without waiting for them (a command, a click).</summary>
internal static class StartedTask
{
    /// <summary>
    /// Used in place of <c>_ = SomethingAsync()</c>, which kept an error to itself: nothing happened, and nothing said why. The
    /// error goes to the window's thread as any other unexpected one (logged and shown). A cancelled operation is no error.
    /// </summary>
    public static async void Watch(this Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Dispatcher.UIThread.Post(() => ExceptionDispatchInfo.Capture(ex).Throw());
        }
    }
}
