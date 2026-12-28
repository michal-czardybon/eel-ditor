using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace EelDitor.App.Services;

/// <summary>
/// Deleting a file the user asked to delete (the open files' and the Git tab's menu): into the Recycle Bin on Windows,
/// the Trash on macOS and Linux, so a wrong click can be undone (on macOS and Linux files were deleted for good: a
/// user's report); for good only on another system (the question says which).
/// </summary>
internal static class RecycleBin
{
    /// <summary>Whether a deleted file can be brought back (the question before deleting says so).</summary>
    public static bool Available => OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();

    /// <summary>Tests delete for good: their temporary files do not belong in the user's Recycle Bin.</summary>
    internal static bool DeleteForGoodForTests { get; set; }

    /// <summary>
    /// <see cref="Delete"/> beside the window's thread: the Recycle Bin can take a second for a small file. On Windows on a thread
    /// of the kind the shell and its extensions expect.
    /// </summary>
    public static Task DeleteAsync(string path)
    {
        if (!OperatingSystem.IsWindows()) return Task.Run(() => Delete(path));
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { Delete(path); done.SetResult(); }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = false }; // closing the program does not stop it half way
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>Deletes the file; throws <see cref="IOException"/> when it could not be.</summary>
    public static void Delete(string path)
    {
        if (!Available || DeleteForGoodForTests)
        {
            File.Delete(path);
            return;
        }
        if (OperatingSystem.IsMacOS()) { MacTrash(path); return; }
        if (OperatingSystem.IsLinux()) { LinuxTrash(path); return; }
        var op = new ShFileOpStruct
        {
            wFunc = FO_DELETE,
            pFrom = Path.GetFullPath(path) + "\0\0", // a list ended by an empty string
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
        };
        int result = SHFileOperationW(ref op);
        if (result != 0 || op.fAnyOperationsAborted) throw new IOException(Loc.T("Panel.DeleteFailed", path, $"0x{result:X}"));
        if (File.Exists(path)) throw new IOException(Loc.T("Panel.DeleteFailed", path, "?"));
    }

    // ---------------------------------------------------------------- macOS: NSFileManager's Trash (Finder can put it back)

    private static void MacTrash(string path)
    {
        IntPtr utf8 = Marshal.StringToCoTaskMemUTF8(Path.GetFullPath(path));
        try
        {
            IntPtr text = Send(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), utf8);
            IntPtr url = Send(objc_getClass("NSURL"), sel_registerName("fileURLWithPath:"), text);
            IntPtr manager = Send(objc_getClass("NSFileManager"), sel_registerName("defaultManager"));
            if (!SendTrash(manager, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, IntPtr.Zero, out _) || File.Exists(path))
                throw new IOException(Loc.T("Panel.DeleteFailed", path, "?"));
        }
        finally { Marshal.FreeCoTaskMem(utf8); }
    }

    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    [DllImport(ObjC)] private static extern IntPtr objc_getClass(string name);
    [DllImport(ObjC)] private static extern IntPtr sel_registerName(string name);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")] private static extern IntPtr Send(IntPtr receiver, IntPtr selector, IntPtr argument);
    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendTrash(IntPtr receiver, IntPtr selector, IntPtr url, IntPtr resultingUrl, out IntPtr error);

    // ---------------------------------------------------------------- Linux: the freedesktop.org Trash

    /// <summary>
    /// <c>gio trash</c> (GNOME's tool, also on other desktops) knows the Trash of every disk; without it the file goes
    /// to the user's own Trash as the freedesktop.org specification says, where file managers find it.
    /// </summary>
    private static void LinuxTrash(string path)
    {
        if (File.Exists("/usr/bin/gio"))
        {
            try
            {
                using var gio = Process.Start(new ProcessStartInfo("/usr/bin/gio") { ArgumentList = { "trash", "--", Path.GetFullPath(path) },
                    UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true, CreateNoWindow = true });
                if (gio is not null && gio.WaitForExit(10_000) && gio.ExitCode == 0 && !File.Exists(path)) return;
            }
            catch (System.ComponentModel.Win32Exception) { }
        }
        string data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } xdg ? xdg
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        MoveToTrash(path, Path.Combine(data, "Trash"), DateTime.Now);
    }

    /// <summary>
    /// Moves the file into a freedesktop.org Trash folder: <c>info/NAME.trashinfo</c> (where it came from, when) is
    /// written first, then the file goes to <c>files/NAME</c>, NAME made unique.
    /// </summary>
    internal static void MoveToTrash(string path, string trash, DateTime now)
    {
        string full = Path.GetFullPath(path);
        string files = Path.Combine(trash, "files"), info = Path.Combine(trash, "info");
        Directory.CreateDirectory(files);
        Directory.CreateDirectory(info);
        string name = Path.GetFileName(full), stem = Path.GetFileNameWithoutExtension(full), extension = Path.GetExtension(full);
        for (int i = 2; ; i++)
        {
            string infoPath = Path.Combine(info, name + ".trashinfo");
            if (File.Exists(Path.Combine(files, name)) || Directory.Exists(Path.Combine(files, name)))
            {
                name = stem + "." + i + extension;
                continue;
            }
            try
            {
                // CreateNew: two deletions at once never take the same name.
                using (var stream = new FileStream(infoPath, FileMode.CreateNew, FileAccess.Write))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    writer.Write("[Trash Info]\nPath=" + EscapePath(full) + "\nDeletionDate=" + now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "\n");
            }
            catch (IOException) when (File.Exists(infoPath))
            {
                name = stem + "." + i + extension;
                continue;
            }
            try { File.Move(full, Path.Combine(files, name)); }
            catch { File.Delete(infoPath); throw; }
            return;
        }
    }

    /// <summary>The path as the specification writes it: each part percent-encoded, the slashes kept.</summary>
    private static string EscapePath(string path) =>
        string.Join('/', path.Replace('\\', '/').Split('/').Select(Uri.EscapeDataString));

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x4, FOF_NOCONFIRMATION = 0x10, FOF_ALLOWUNDO = 0x40, FOF_NOERRORUI = 0x400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOpStruct
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref ShFileOpStruct lpFileOp);
}
