using System.Runtime.InteropServices;
using System.Text;
using EelDitor.Core.Text;

namespace EelDitor.Core.Svn;

/// <summary>
/// How names are given to svn on Windows. It takes its arguments in the system's code page and reads them in the one of
/// the user's locale, which are not always the same (English Windows with Polish settings: "zażółć.txt" arrived as
/// "zaz\xF3lc.txt"); a letter outside them arrives as "?", which svn then takes for a wildcard and finds other files.
/// So a name goes in the bytes svn will read, else as the short (8.3) name Windows keeps for the file, else not at all.
/// </summary>
internal static class SvnText
{
    /// <summary>The code page svn reads names in and prints them in.</summary>
    internal static readonly Encoding Locale = Strict(OperatingSystem.IsWindows() ? LocaleCodePage() : TextEncoding.Utf8CodePage);

    private static readonly Encoding System = Strict(OperatingSystem.IsWindows() ? (int)GetACP() : TextEncoding.Utf8CodePage);

    private static Encoding Strict(int codePage)
    {
        TextEncoding.EnsureInitialized();
        return codePage == TextEncoding.Utf8CodePage ? new UTF8Encoding(false, true)
            : Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
    }

    /// <summary>
    /// The name for a line of a "--targets" file (in <see cref="Locale"/>) for a path relative to <paramref name="root"/>, or null
    /// when svn cannot be told it.
    /// </summary>
    internal static string? Target(string root, string relativePath) =>
        Bytes(Locale, relativePath) is not null ? relativePath
            : ShortName(root, relativePath) is { } shorter && Bytes(Locale, shorter) is not null ? shorter : null;

    /// <summary>An argument that svn reads as <paramref name="text"/>, or null when there is none.</summary>
    internal static string? Argument(string text)
    {
        if (!OperatingSystem.IsWindows()) return text;
        if (Bytes(Locale, text) is not { } bytes) return null;
        try
        {
            string typed = System.GetString(bytes);
            return Bytes(System, typed) is { } back && back.AsSpan().SequenceEqual(bytes) ? typed : null;
        }
        catch (ArgumentException) { return null; }
    }

    /// <summary>The argument for a path; by its short name when the letters cannot be given.</summary>
    internal static string? PathArgument(string root, string relativePath) =>
        Argument(relativePath) ?? (ShortName(root, relativePath) is { } shorter ? Argument(shorter) : null);

    private static byte[]? Bytes(Encoding encoding, string text)
    {
        try { return encoding.GetBytes(text); }
        catch (EncoderFallbackException) { return null; }
    }

    /// <summary>Windows' short name of an existing file or folder (svn turns it back into the long one); null when there is none.</summary>
    private static string? ShortName(string root, string relativePath)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var buffer = new char[1024];
        uint length = GetShortPathName(Path.GetFullPath(relativePath, root), buffer, (uint)buffer.Length);
        return length > 0 && length < buffer.Length ? new string(buffer, 0, (int)length) : null;
    }

    private static int LocaleCodePage()
    {
        var text = new char[9];
        int length = GetLocaleInfo(GetUserDefaultLCID(), 0x1004 /* LOCALE_IDEFAULTANSICODEPAGE */, text, text.Length);
        return length > 1 && int.TryParse(text.AsSpan(0, length - 1), out int page) && page > 0 ? page : (int)GetACP();
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetACP();

    [DllImport("kernel32.dll")]
    private static extern uint GetUserDefaultLCID();

    [DllImport("kernel32.dll", EntryPoint = "GetLocaleInfoW", CharSet = CharSet.Unicode)]
    private static extern int GetLocaleInfo(uint locale, uint type, [Out] char[] data, int length);

    [DllImport("kernel32.dll", EntryPoint = "GetShortPathNameW", CharSet = CharSet.Unicode)]
    private static extern uint GetShortPathName(string path, [Out] char[] buffer, uint length);
}
