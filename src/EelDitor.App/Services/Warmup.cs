using EelDitor.App.Editor;
using EelDitor.App.Documents;
using EelDitor.App.Syntax;
using TextMateSharp.Grammars;

namespace EelDitor.App.Services;

/// <summary>
/// Work started at the very beginning of Main on a background thread, while Avalonia initializes on the
/// UI thread: the code page provider and the TextMate theme/grammar registry (JSON parsing). Only objects
/// that do not belong to the UI are prepared here.
/// </summary>
internal static class Warmup
{
    private static Task<EelRegistryOptions>? _registry;

    public static void Start()
    {
        _registry ??= Task.Run(() =>
        {
            EelDitor.Core.Text.TextEncoding.EnsureInitialized();
            var options = new EelRegistryOptions(ThemeName.DarkPlus);
            options.LoadTheme(ThemeName.DarkPlus);
            options.GetScopeByLanguageId("csharp"); // reads the grammar index
            StartupTrace.Mark("warm-up done (background)");
            return options;
        });
    }

    /// <summary>
    /// The file about to be shown, the one the user opens or the last session's: read, and the rules of its language prepared.
    /// Both waited until the window was open, and the text for them.
    /// </summary>
    public static void PrepareFile(string[] args, bool wrap) => Task.Run(() =>
    {
        try
        {
            string? launched = args.FirstOrDefault(a => !a.StartsWith('-'));
            var session = launched is null ? SettingsStore.LoadSession() : null;
            if ((launched ?? session?.ActivePath) is not { Length: > 0 } name) return;
            string path = Path.GetFullPath(name);
            if (!File.Exists(path)) return;
            var encoding = session?.Files.FirstOrDefault(f => f.Path == name)?.EncodingCodePage is int page ? new EelDitor.Core.Text.TextEncoding(page, false) : (EelDitor.Core.Text.TextEncoding?)null;
            EelDitor.Core.Text.TextEncoding.EnsureInitialized();
            FileReading.ReadAhead(path, encoding, wrap, Views.MainWindow.HexSizeLimit);
            if (Path.GetExtension(path) is not { Length: > 0 } extension || EditorDocument.IsMarkdownPath(path) || EditorDocument.IsCsvPath(path)) return;
            var registry = TextMateRegistry();
            if (registry.GetLanguageByExtension(extension) is not { } language || registry.GetScopeByLanguageId(language.Id) is not { } scope) return;
            var lines = new System.Text.StringBuilder();
            foreach (var line in File.ReadLines(path).Take(100))
            {
                if (line.Length > LongLines.LineColouringLimit) return; // maybe not text
                lines.Append(line).Append('\n');
            }
            Grammars.Prepare(scope, lines.ToString()).ContinueWith(_ => StartupTrace.Mark("language of the file ready (background)"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    });

    /// <summary>The registry prepared in the background (waits for it if it is not ready yet).</summary>
    public static EelRegistryOptions TextMateRegistry()
    {
        Start();
        return _registry!.GetAwaiter().GetResult();
    }
}
