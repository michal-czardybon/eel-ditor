using System.Runtime.InteropServices;
using Avalonia.Threading;
using Microsoft.Win32;

namespace EelDitor.App.Services;

/// <summary>
/// Says when confidential documents must be hidden: after a minute with no keyboard or mouse input (in any program,
/// so a user who walked away is covered too), and when a Teams call starts. Both are moments ("edges"): a document
/// shown again during a call stays shown until the next one.
/// </summary>
public sealed class ConfidentialGuard : IDisposable
{
    /// <summary>How long without input before the documents are hidden.</summary>
    public static readonly TimeSpan IdleLimit = TimeSpan.FromMinutes(1);

    private readonly DispatcherTimer _timer;
    private readonly Func<TimeSpan> _idle;
    private readonly Func<bool> _inCall;
    private bool _wasIdle, _wasInCall;

    /// <summary>Raised on the UI thread when the documents must be hidden.</summary>
    public event Action? HideRequested;

    /// <param name="idle">The time since the last input (tests give their own).</param>
    /// <param name="inCall">Whether a Teams call is going on (tests give their own).</param>
    public ConfidentialGuard(Func<TimeSpan>? idle = null, Func<bool>? inCall = null, TimeSpan? interval = null)
    {
        _idle = idle ?? SystemIdle;
        _inCall = inCall ?? TeamsCallActive;
        _timer = new DispatcherTimer(interval ?? TimeSpan.FromSeconds(3), DispatcherPriority.Background, (_, _) => Check());
    }

    /// <summary>Starts watching (only while some document is confidential: nothing is polled otherwise).</summary>
    public bool Enabled
    {
        get => _timer.IsEnabled;
        set
        {
            if (value == _timer.IsEnabled) return;
            if (value)
            {
                // A call already going on when watching starts is not a new one.
                _wasInCall = SafeInCall();
                _wasIdle = false;
                _timer.Start();
            }
            else _timer.Stop();
        }
    }

    /// <summary>One check (the timer calls it; tests too).</summary>
    public void Check()
    {
        bool idle = _idle() >= IdleLimit;
        bool call = SafeInCall();
        bool hide = idle && !_wasIdle || call && !_wasInCall;
        _wasIdle = idle;
        _wasInCall = call;
        if (hide) HideRequested?.Invoke();
    }

    private bool SafeInCall()
    {
        try { return _inCall(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { return false; }
    }

    public void Dispose() => _timer.Stop();

    // ---------------------------------------------------------------- the system

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    private static DateTime _lastAppInput = DateTime.UtcNow;

    /// <summary>Input in the program itself: the idle time where the system's is not available.</summary>
    public static void NoteInput() => _lastAppInput = DateTime.UtcNow;

    /// <summary>The time since the last keyboard or mouse input in the whole session (Windows), else in this program.</summary>
    public static TimeSpan SystemIdle()
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
            if (GetLastInputInfo(ref info)) return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time));
        }
        return DateTime.UtcNow - _lastAppInput;
    }

    /// <summary>
    /// A Teams call is going on: Teams (new or classic) is using the microphone now. Windows records it for every
    /// program under CapabilityAccessManager\ConsentStore\microphone: LastUsedTimeStop is 0 while it is in use.
    /// </summary>
    public static bool TeamsCallActive()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var store = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone");
        if (store is null) return false;
        static bool InUse(RegistryKey key) =>
            key.GetValue("LastUsedTimeStart") is long start && start > 0 && key.GetValue("LastUsedTimeStop") is long stop && stop == 0;
        foreach (string name in store.GetSubKeyNames())
        {
            using var app = store.OpenSubKey(name);
            if (app is null) continue;
            if (name.Contains("Teams", StringComparison.OrdinalIgnoreCase) && InUse(app)) return true;
            if (!name.Equals("NonPackaged", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (string exe in app.GetSubKeyNames())
            {
                if (!exe.Contains("teams", StringComparison.OrdinalIgnoreCase)) continue;
                using var program = app.OpenSubKey(exe);
                if (program is not null && InUse(program)) return true;
            }
        }
        return false;
    }
}
