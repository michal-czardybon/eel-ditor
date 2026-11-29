using System.Runtime.InteropServices;

namespace EelDitor.App.Services;

/// <summary>
/// Asks Windows to start Eel-ditor again after a restart for updates (and after an installer closes it), when the
/// user has "restart apps" on: the window comes back with the unsaved documents from their backups. Not after a crash
/// or a hang: a program that fails at start would come back in a loop.
/// </summary>
internal static class RestartRegistration
{
    private const int RestartNoCrash = 1, RestartNoHang = 2;

    public static void Register()
    {
        if (!OperatingSystem.IsWindows()) return;
        try { RegisterApplicationRestart("", RestartNoCrash | RestartNoHang); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string commandLine, int flags);
}
