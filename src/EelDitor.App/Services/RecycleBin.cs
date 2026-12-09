using System.Runtime.InteropServices;

namespace EelDitor.App.Services;

/// <summary>
/// Deleting a file the user asked to delete (the open files' and the Git tab's menu): into the Recycle Bin on Windows,
/// so a wrong click can be undone; elsewhere for good (the question says which).
/// </summary>
internal static class RecycleBin
{
    /// <summary>Whether a deleted file can be brought back (the question before deleting says so).</summary>
    public static bool Available => OperatingSystem.IsWindows();

    /// <summary>Tests delete for good: their temporary files do not belong in the user's Recycle Bin.</summary>
    internal static bool DeleteForGoodForTests { get; set; }

    /// <summary>Deletes the file; throws <see cref="IOException"/> when it could not be.</summary>
    public static void Delete(string path)
    {
        if (!Available || DeleteForGoodForTests)
        {
            File.Delete(path);
            return;
        }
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
