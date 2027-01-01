using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;

namespace EelDitor.App.Services;

/// <summary>
/// One window per user: a second start (double click in Explorer, "Open with", the context menu) passes its files
/// to the running instance over a named pipe and exits. <c>--new-window</c> starts a separate instance anyway.
/// </summary>
internal static class SingleInstance
{
    // Per user and per settings folder, so test and portable setups (EELDITOR_CONFIG_DIR) do not collide.
    // (string.GetHashCode is randomized per process, so a stable hash is needed; FNV-1a avoids loading the
    // cryptography libraries at startup.)
    // The build is part of the name: a newly built or installed version never hands its files to an older
    // window that is still open (it opens its own window instead).
    private static string PipeName =>
        PipeNameFor(Environment.UserName, SettingsStore.Directory, typeof(SingleInstance).Assembly.ManifestModule.ModuleVersionId);

    /// <summary>
    /// A short name of a fixed length (29 characters), whatever the user's name: on macOS and Linux .NET makes the pipe a
    /// Unix socket at <c>$TMPDIR/CoreFxPipe_&lt;name&gt;</c>, and a socket's path may have at most 104 bytes (macOS; 108 on
    /// Linux). macOS's TMPDIR alone has about 49, so a name with the whole user name in it was too long, and the
    /// window went down as it opened (reported by a macOS user).
    /// </summary>
    internal static string PipeNameFor(string user, string settingsDirectory, Guid build) =>
        "Eel-" + StableHash(user + "\n" + settingsDirectory.ToLowerInvariant()).ToString("X16") + "-" + build.ToString("N")[..8];

    internal static ulong StableHash(string text)
    {
        ulong hash = 14695981039346656037;
        foreach (char c in text)
        {
            hash = (hash ^ (byte)c) * 1099511628211;
            hash = (hash ^ (byte)(c >> 8)) * 1099511628211;
        }
        return hash;
    }

    public const string NewWindowSwitch = "--new-window";

    /// <summary>A window of its own on a repository (Explorer's "Open Git"): it neither hands over nor takes files.</summary>
    internal const string GitArgumentPrefix = "--git=";

    internal static bool IsGitStart(IEnumerable<string> args) => args.Any(a => a.StartsWith(GitArgumentPrefix, StringComparison.Ordinal));

    /// <summary>A window of its own on a Visual Studio solution or project: it neither hands over nor takes files.</summary>
    internal const string SolutionArgumentPrefix = "--solution=";

    internal static bool IsSolutionStart(IEnumerable<string> args) => args.Any(a => a.StartsWith(SolutionArgumentPrefix, StringComparison.Ordinal));

    /// <summary>
    /// A window of its own that compares two files or two folders: <c>--compare left right</c>. With one path, or with
    /// <see cref="AskSwitch"/> (Explorer's command), it first asks what to compare and how. It neither hands over nor takes files.
    /// </summary>
    internal const string CompareSwitch = "--compare";

    internal const string AskSwitch = "--ask";

    /// <summary>
    /// A window of its own for a program that waits for the editor (git's <c>core.editor</c>): the process ends when its
    /// files are closed. It neither hands over nor takes files, and keeps no session and no backups.
    /// </summary>
    public const string WaitSwitch = "--wait";

    internal static bool IsWaitStart(IEnumerable<string> args) => args.Contains(WaitSwitch);

    /// <summary>
    /// Whether this start is the window later starts hand their files to (and so hands its own files over when one
    /// runs already): not a <c>--new-window</c>, <c>--wait</c>, solution, folder, git or comparison window. A <c>--new-window</c> window listened
    /// on the same pipe as the main one and took some of the files meant for it.
    /// </summary>
    internal static bool TakesFilesFromOtherStarts(IEnumerable<string> args) =>
        !args.Contains(NewWindowSwitch) && !IsWaitStart(args) && !IsSolutionStart(args) && !IsGitStart(args) && !args.Contains(CompareSwitch);

    /// <summary>A start with only a folder is a start of the folder's window (<c>--solution=folder</c>).</summary>
    internal static string[] FolderAsItsWindow(string[] args) =>
        args is [var folder] && !folder.StartsWith('-') && Directory.Exists(folder) ? [SolutionArgumentPrefix + Path.GetFullPath(folder)] : args;

    /// <summary>Sends the files to a running instance. True when it took them (this process should exit).</summary>
    public static bool TryHandOver(string[] args) => TryHandOver(args, PipeName);

    // Held for the lifetime of the first instance: later starts see it and connect; the first one does not wait at all.
    private static Mutex? _instanceMutex;

    /// <summary>The name of the mutex the main window (the one taking files from later starts) holds while it runs.</summary>
    internal static string MainWindowMutexName => @"Local\" + PipeName;

    /// <summary>
    /// True while a main window (not this process) runs: it holds the mutex. Probed by taking and giving back the
    /// mutex at once; an abandoned one (a crashed window) counts as free.
    /// </summary>
    internal static bool AnotherMainWindowRuns()
    {
        try
        {
            using var mutex = new Mutex(initiallyOwned: false, MainWindowMutexName, out _);
            bool taken;
            try { taken = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { taken = true; }
            if (taken) mutex.ReleaseMutex();
            return !taken;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException)
        {
            return true; // cannot tell: do not overwrite what may be the main window's session
        }
    }

    internal static bool TryHandOver(string[] args, string pipeName, bool checkMutex = true)
    {
        if (!TakesFilesFromOtherStarts(args)) return false;
        if (checkMutex)
        {
            _instanceMutex ??= new Mutex(initiallyOwned: false, @"Local\" + pipeName, out _); // = MainWindowMutexName
            bool first;
            try { first = _instanceMutex.WaitOne(0); }
            catch (AbandonedMutexException) { first = true; } // the previous instance crashed
            if (first) return false;
        }
        try
        {
            // Only to a window of this user (another user could have taken the name first and been given the paths).
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            // The first instance holds the mutex, so it is starting or running: wait for it longer than its start
            // takes (3 s were too short on a slow disk, and the file then came up in a window of its own).
            client.Connect(ConnectTimeoutMs);
            // We were started by the user, so we may bring a window to the front; let the running instance do it.
            if (OperatingSystem.IsWindows() && GetNamedPipeServerProcessId(client.SafePipeHandle.DangerousGetHandle(), out uint pid))
                AllowSetForegroundWindow(pid);
            var targets = args.Where(arg => !arg.StartsWith("--", StringComparison.Ordinal)).Select(Path.GetFullPath);
            byte[] message = Encoding.UTF8.GetBytes(string.Join('\n', targets) + "\n\n");
            client.Write(message);
            client.Flush();
            // Wait for the acknowledgement, so the files are not lost if the other instance is closing.
            return client.ReadByte() == 1;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException
            or ArgumentException or PlatformNotSupportedException or System.Net.Sockets.SocketException)
        {
            // No hand-over (a name the system refuses included): this start opens a window of its own.
            return false;
        }
    }

    internal static int ConnectTimeoutMs = 15_000;

    /// <summary>How long a connected start may take to send its files; one that sends nothing is dropped then.</summary>
    internal static TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    /// <summary>The most a start may send (paths, one per line).</summary>
    private const int MaxMessageBytes = 1 << 20;

    /// <summary>Accepts files from later starts and passes them to <paramref name="open"/> (called on a background thread).</summary>
    public static void Listen(Action<string[]> open, CancellationToken ct) => Listen(open, ct, PipeName);

    /// <summary>
    /// Each start is served on its own, with a time limit: one read without a limit on a single pipe instance let a
    /// start that connected and sent nothing (hung, a debugger) stop every later hand-over for good.
    /// </summary>
    internal static void Listen(Action<string[]> open, CancellationToken ct, string pipeName)
    {
        var thread = new Thread(() =>
        {
            while (!ct.IsCancellationRequested)
            {
                // Only this user may connect.
                NamedPipeServerStream server;
                try
                {
                    server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                }
                catch (Exception ex) when (ex is ArgumentException or PlatformNotSupportedException or System.Net.Sockets.SocketException)
                {
                    // The system refuses the pipe (on a background thread, uncaught, this took the whole program down):
                    // the window works on, only later starts open windows of their own.
                    ErrorLog.Write(ex);
                    return;
                }
                try
                {
                    server.WaitForConnectionAsync(ct).GetAwaiter().GetResult();
                }
                catch (OperationCanceledException) { server.Dispose(); return; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Another instance already listens (started at the same moment) or a client went away: retry.
                    server.Dispose();
                    Thread.Sleep(200);
                    continue;
                }
                _ = ServeAsync(server, open, ct);
            }
        })
        { IsBackground = true, Name = "SingleInstance" };
        thread.Start();
    }

    private static async Task ServeAsync(NamedPipeServerStream server, Action<string[]> open, CancellationToken ct)
    {
        await using var _ = server;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(ReadTimeout);
        try
        {
            var buffer = new MemoryStream();
            var chunk = new byte[4096];
            while (buffer.Length < MaxMessageBytes)
            {
                int n = await server.ReadAsync(chunk, limit.Token).ConfigureAwait(false);
                if (n <= 0) break;
                buffer.Write(chunk, 0, n);
                if (buffer.Length >= 2 && buffer.GetBuffer()[buffer.Length - 1] == '\n' && buffer.GetBuffer()[buffer.Length - 2] == '\n') break;
            }
            if (buffer.Length >= MaxMessageBytes) return;
            var files = Encoding.UTF8.GetString(buffer.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            open(files);
            await server.WriteAsync(new byte[] { 1 }, limit.Token).ConfigureAwait(false);
            await server.FlushAsync(limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException) { }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeServerProcessId(IntPtr pipe, out uint serverProcessId);

    [DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(uint processId);
}
