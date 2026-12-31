using System.Security.Cryptography;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.Core.Text;
using EelDitor.Markdown;

namespace EelDitor.App.Services;

/// <summary>A file read for showing: its text, or its bytes when it is binary, and the document no thread owns yet.</summary>
internal sealed record FileRead(LoadedText Loaded, string Hash, byte[]? Binary, TextDocument Document);

/// <summary>Reading a file into a document, all of it beside the window's thread.</summary>
internal static class FileReading
{
    /// <param name="wrap">The text is wrapped, so a CSV file is shown as a grid.</param>
    public static FileRead Read(string path, TextEncoding? encoding, bool wrap, long hexSizeLimit)
    {
        var bytes = TextFile.ReadShared(path);
        // A binary file is shown as its bytes: there is no text to decode.
        bool asBytes = encoding is null && bytes.LongLength <= hexSizeLimit && TextFile.LooksBinary(bytes);
        var loaded = asBytes
            ? new LoadedText { Text = "", Encoding = TextEncoding.Utf8, Eol = EolStats.Analyze(""), LooksBinary = true, FileSize = bytes.LongLength }
            : TextFile.Decode(bytes, encoding);
        string hash = Convert.ToHexString(SHA1.HashData(bytes));
        var document = new TextDocument(loaded.Text);
        // The view's model too: a table of 40 000 rows held the window up for 0.8 s.
        if (!asBytes && EditorDocument.IsMarkdownPath(path)) ModelMemory.Prepare(document, null, false, loaded.Text);
        else if (!asBytes && EditorDocument.IsCsvPath(path))
            ModelMemory.Prepare(document, new CsvOptions(CsvDocument.DetectDelimiter(new DocumentLineSource(document), Path.GetExtension(path)), null), wrap, loaded.Text);
        document.SetOwnerThread(null);
        return new(loaded, hash, asBytes ? bytes : null, document);
    }

    private sealed record Ahead(string Path, TextEncoding? Encoding, DateTime Written, long Size, Task<FileRead> Reading);

    private static volatile Ahead? _ahead;

    /// <summary>
    /// The file the window will show first, read while the window is being made: it was read when the window was open, and
    /// waited for the picture of the empty window, 0.2 s. Now the first picture has the text.
    /// </summary>
    public static void ReadAhead(string path, TextEncoding? encoding, bool wrap, long hexSizeLimit)
    {
        var info = new FileInfo(path);
        var reading = Task.Run(() => Read(path, encoding, wrap, hexSizeLimit));
        // A file that cannot be read is read again when it is opened, and the error shown then.
        reading.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
        _ahead = new(path, encoding, info.LastWriteTimeUtc, info.Length, reading);
    }

    /// <summary>The file read ahead, once, when it is this one and did not change since; else null.</summary>
    public static Task<FileRead>? TakeAhead(string path, TextEncoding? encoding)
    {
        if (_ahead is not { } ahead || !EelDitor.Core.Files.FolderFiles.PathComparer.Equals(ahead.Path, path)) return null;
        _ahead = null;
        var info = new FileInfo(path);
        return ahead.Encoding == encoding && info.Exists && info.LastWriteTimeUtc == ahead.Written && info.Length == ahead.Size && !ahead.Reading.IsFaulted
            ? ahead.Reading : null;
    }

    /// <summary>The window has its files: what was read ahead and not used is let go.</summary>
    public static void ForgetAhead() => _ahead = null;
}
