using System.Text;
using System.Text.RegularExpressions;
using EelDitor.Core.Text;

namespace EelDitor.Core.Search;

public enum SearchMode
{
    /// <summary>Literal text.</summary>
    Normal,

    /// <summary>Literal text with escapes \n \r \t \0 \\ \xNN \uNNNN (Notepad++ "Extended").</summary>
    Extended,

    /// <summary>.NET regular expression.</summary>
    Regex,
}

public sealed record SearchOptions(
    string Pattern,
    bool MatchCase = false,
    bool WholeWord = false,
    SearchMode Mode = SearchMode.Normal,
    bool WrapAround = true)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>Builds the regex for these options. Throws <see cref="ArgumentException"/> for an invalid pattern.</summary>
    public Regex ToRegex(bool rightToLeft = false)
    {
        string pattern = Mode switch
        {
            SearchMode.Normal => System.Text.RegularExpressions.Regex.Escape(Pattern),
            SearchMode.Extended => System.Text.RegularExpressions.Regex.Escape(Unescape(Pattern)),
            _ => WithEditorLines(Pattern),
        };
        // A word edge only where the match's own edge is a letter or digit (as in VS Code and Notepad++): "inc=" is a
        // whole word in "inc=5", whose "=" ends no word; it was never found there.
        const string w = @"[\p{L}\p{N}_]";
        if (WholeWord) pattern = $@"(?:(?<!{w})|(?!{w}))(?:{pattern})(?:(?!{w})|(?<!{w}))";
        var options = RegexOptions.Multiline | RegexOptions.CultureInvariant;
        if (!MatchCase) options |= RegexOptions.IgnoreCase;
        if (rightToLeft) options |= RegexOptions.RightToLeft;
        return new Regex(pattern, options, Timeout);
    }

    /// <summary>
    /// .NET's multiline <c>^</c>, <c>$</c> and <c>.</c> know only "\n" as a line break: in a file with "\r\n" lines,
    /// <c>$</c> stands between "\r" and "\n" and <c>.</c> takes the "\r". They are given the editor's lines instead,
    /// which end at "\r\n", "\n" or "\r". Escapes and character classes are copied as they are; with the inline
    /// option (?s) the dot is left matching everything, as asked.
    /// </summary>
    internal static string WithEditorLines(string pattern)
    {
        bool singleLine = System.Text.RegularExpressions.Regex.IsMatch(pattern, @"\(\?[imnx]*s[imnsx]*[:)]");
        var sb = new StringBuilder(pattern.Length + 16);
        bool inClass = false;
        for (int i = 0; i < pattern.Length; i++)
        {
            char c = pattern[i];
            if (c == '\\' && i + 1 < pattern.Length) { sb.Append(c).Append(pattern[++i]); continue; }
            if (inClass)
            {
                if (c == ']') inClass = false;
                sb.Append(c);
                continue;
            }
            switch (c)
            {
                case '[':
                    inClass = true;
                    sb.Append(c);
                    if (i + 1 < pattern.Length && pattern[i + 1] == '^') sb.Append(pattern[++i]);
                    if (i + 1 < pattern.Length && pattern[i + 1] == ']') sb.Append(pattern[++i]); // a literal "]" first
                    break;
                case '$': sb.Append(@"(?=\r|(?<!\r)\n|\z)"); break;
                case '^': sb.Append(@"(?:^|(?<=\r)(?!\n))"); break;
                case '.' when !singleLine: sb.Append(@"[^\r\n]"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// The pattern that finds <paramref name="text"/> as it is in this mode: a selection taken as the pattern while
    /// "Regular expression" is on is not an expression ("a.b(" was an invalid one).
    /// </summary>
    public static string Literal(string text, SearchMode mode) => mode switch
    {
        SearchMode.Regex => System.Text.RegularExpressions.Regex.Replace(text, @"[\\*+?|{}\[\]()^$.]", @"\$0"),
        SearchMode.Extended => text.Replace(@"\", @"\\"),
        _ => text,
    };

    /// <summary>
    /// The regex for bytes read as Latin-1 (a character is a byte): a text is looked for as it is written in UTF-8 and
    /// in the system's code page, with ASCII letters in either case unless the case counts.
    /// </summary>
    internal Regex ToBytesRegex()
    {
        if (Mode == SearchMode.Regex) return ToRegex();
        TextEncoding.EnsureInitialized();
        string literal = Mode == SearchMode.Extended ? Unescape(Pattern) : Pattern;
        var written = new[] { Encoding.UTF8, Encoding.GetEncoding(TextEncoding.AnsiCodePage) }
            .Select(e => Encoding.Latin1.GetString(e.GetBytes(literal))).Distinct()
            .Select(s => string.Concat(s.Select(c => !MatchCase && char.IsAsciiLetter(c)
                ? $"[{char.ToLowerInvariant(c)}{char.ToUpperInvariant(c)}]" : System.Text.RegularExpressions.Regex.Escape(c.ToString()))));
        string pattern = "(?:" + string.Join('|', written) + ")";
        const string w = "[A-Za-z0-9_]";
        if (WholeWord) pattern = $"(?:(?<!{w})|(?!{w})){pattern}(?:(?!{w})|(?<!{w}))";
        return new Regex(pattern, RegexOptions.CultureInvariant, Timeout);
    }

    /// <summary>Expands replacement text for the current mode (regex substitutions stay as-is).</summary>
    public string PrepareReplacement(string replacement) => Mode switch
    {
        SearchMode.Normal => replacement.Replace("$", "$$"),
        SearchMode.Extended => Unescape(replacement).Replace("$", "$$"),
        _ => Unescape(replacement, regexReplacement: true),
    };

    public static string Unescape(string s, bool regexReplacement = false)
    {
        if (!s.Contains('\\')) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c != '\\' || i + 1 >= s.Length) { sb.Append(c); continue; }
            char n = s[++i];
            switch (n)
            {
                case 'n': sb.Append('\n'); break;
                case 'r': sb.Append('\r'); break;
                case 't': sb.Append('\t'); break;
                case '0': sb.Append('\0'); break;
                case '\\': sb.Append(regexReplacement ? "\\" : "\\"); break;
                case 'x' when i + 2 < s.Length && IsHex(s.AsSpan(i + 1, 2)):
                    sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 2), 16)); i += 2; break;
                case 'u' when i + 4 < s.Length && IsHex(s.AsSpan(i + 1, 4)):
                    sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16)); i += 4; break;
                default: sb.Append('\\').Append(n); break;
            }
        }
        return sb.ToString();
    }

    private static bool IsHex(ReadOnlySpan<char> s)
    {
        foreach (char c in s) if (!char.IsAsciiHexDigit(c)) return false;
        return true;
    }
}

/// <summary>One match, with the line it is on for display in the results table.</summary>
public sealed record SearchHit(string? FilePath, int Offset, int Length, int Line, int Column, string LineText, int LineMatchStart, int LineMatchLength)
{
    /// <summary>Identifies the open document when <see cref="FilePath"/> is null (untitled buffers).</summary>
    public object? DocumentKey { get; init; }

    /// <summary>In a binary file: <see cref="Offset"/> and <see cref="Length"/> are bytes, there are no lines.</summary>
    public bool IsBytes { get; init; }

    /// <summary>What the match becomes, when it was looked for to be replaced (shortened for display).</summary>
    public string? Replacement { get; init; }
}

public static class TextSearch
{
    public const int MaxHitsPerFile = 10_000;
    private const int MaxPreview = 300;

    /// <summary>
    /// Finds the next match starting at <paramref name="start"/> (forward) or ending before it (backward), inside
    /// <paramref name="ranges"/> if given (in text order, not overlapping: the lines of a block selection). The whole
    /// text is searched, never a cut-out part: Whole word, <c>^</c>, <c>$</c> and lookarounds see the text beyond the
    /// caret and the ranges (a cut-out part ends there, so <c>foo</c> searched backward from inside "foobar" was taken
    /// for a whole word).
    /// </summary>
    public static Match? FindNext(string text, SearchOptions options, int start, bool forward,
        IReadOnlyList<(int Start, int End)>? ranges = null)
    {
        if (options.Pattern.Length == 0) return null;
        var regex = options.ToRegex(rightToLeft: !forward);
        var list = (ranges ?? [(0, text.Length)])
            .Select(r => (Start: Math.Clamp(r.Start, 0, text.Length), End: Math.Clamp(r.End, Math.Clamp(r.Start, 0, text.Length), text.Length)))
            .ToList();
        if (!forward) list.Reverse();
        foreach (var r in list)
        {
            if (forward ? r.End < start : r.Start > start) continue;
            if (In(r, Math.Clamp(start, r.Start, r.End), skipAtStart: true) is { } m) return m;
        }
        if (!options.WrapAround) return null;
        // Wrapped, the match at the caret counts again: it may be the only one.
        foreach (var r in list)
            if (In(r, forward ? r.Start : r.End, skipAtStart: false) is { } m) return m;
        return null;

        Match? In((int Start, int End) r, int from, bool skipAtStart)
        {
            // Right to left, a match found from "from" ends at or before it.
            var m = Inside(regex.Match(text, from));
            // An empty match at the caret is where the last search stopped: go on past it, in the search's
            // direction ("^" searched backward found the same line start again and again). At the end of the range
            // there is nothing past it: on to the next range, or wrap ("$" at the end of the text stayed there).
            if (m is { Length: 0 } && skipAtStart && m.Index == start)
                m = forward ? from < r.End ? Inside(regex.Match(text, from + 1)) : null
                    : from > r.Start ? Inside(regex.Match(text, from - 1)) : null;
            return m;

            Match? Inside(Match found) => found.Success && found.Index >= r.Start && found.Index + found.Length <= r.End ? found : null;
        }
    }

    /// <summary>
    /// The matches lying wholly in [<paramref name="start"/>, <paramref name="end"/>) of <paramref name="text"/>. They
    /// are found in the whole text, so that Whole word, <c>^</c>, <c>$</c> and lookarounds see the text around the range.
    /// </summary>
    public static IEnumerable<Match> MatchesIn(Regex regex, string text, int start, int end)
    {
        for (var m = regex.Match(text, start); m.Success; m = m.NextMatch())
        {
            if (m.Index + m.Length > end) yield break; // the next ones start after this one
            yield return m;
        }
    }

    /// <summary>The matches lying wholly in one of <paramref name="ranges"/> (in text order; empty ones are skipped).</summary>
    public static IEnumerable<Match> MatchesIn(Regex regex, string text, IReadOnlyList<(int Start, int End)> ranges) =>
        ranges.Where(r => r.End > r.Start).SelectMany(r => MatchesIn(regex, text, r.Start, r.End));

    public static List<SearchHit> FindAll(string text, SearchOptions options, string? filePath = null, object? key = null,
        CancellationToken ct = default, IReadOnlyList<(int Start, int End)>? ranges = null, string? replacement = null)
    {
        string? repl = replacement is null ? null : options.PrepareReplacement(replacement);
        var hits = new List<SearchHit>();
        if (options.Pattern.Length == 0) return hits;
        var regex = options.ToRegex();
        var lineStarts = LineIndex.Build(text);
        foreach (Match m in ranges is null ? MatchesIn(regex, text, 0, text.Length) : MatchesIn(regex, text, ranges))
        {
            ct.ThrowIfCancellationRequested();
            int offset = m.Index;
            if (m.Length == 0 && options.Mode == SearchMode.Regex && hits.Count > 0 && hits[^1].Offset == offset) continue;
            int line = lineStarts.LineOf(offset);
            int ls = lineStarts.Start(line);
            int le = lineStarts.End(line, text);
            int col = offset - ls;
            // Long lines: show a window around the match.
            int previewStart = ls, previewEnd = le;
            if (le - ls > MaxPreview)
            {
                previewStart = Math.Max(ls, offset - 80);
                previewEnd = Math.Min(le, previewStart + MaxPreview);
            }
            string preview = text[previewStart..previewEnd].Replace('\t', ' ');
            int ms = offset - previewStart;
            int ml = Math.Min(m.Length, Math.Max(0, previewEnd - offset));
            hits.Add(new SearchHit(filePath, offset, m.Length, line + 1, col + 1, preview, ms, ml)
            {
                DocumentKey = key,
                Replacement = repl is null ? null : m.Result(repl) is { Length: > MaxPreview } r ? r[..MaxPreview] + "…" : m.Result(repl),
            });
            if (hits.Count >= MaxHitsPerFile) break;
        }
        return hits;
    }

    /// <summary>Finds the matches in a binary file's bytes (see <see cref="SearchOptions.ToBytesRegex"/>).</summary>
    public static List<SearchHit> FindAllBytes(ReadOnlySpan<byte> bytes, SearchOptions options, string? filePath = null, object? key = null, CancellationToken ct = default)
    {
        var hits = new List<SearchHit>();
        if (options.Pattern.Length == 0) return hits;
        string text = Encoding.Latin1.GetString(bytes);
        foreach (Match m in MatchesIn(options.ToBytesRegex(), text, 0, text.Length))
        {
            ct.ThrowIfCancellationRequested();
            if (m.Length == 0) continue;
            int from = Math.Max(0, m.Index - 24), to = Math.Min(text.Length, Math.Max(m.Index + Math.Min(m.Length, MaxPreview), from + 120));
            // Only ASCII is shown: other bytes have no one meaning.
            string preview = string.Concat(text[from..to].Select(c => c is >= ' ' and <= '~' ? c : '·'));
            hits.Add(new SearchHit(filePath, m.Index, m.Length, 0, 0, preview, m.Index - from, Math.Min(m.Length, to - m.Index)) { DocumentKey = key, IsBytes = true });
            if (hits.Count >= MaxHitsPerFile) break;
        }
        return hits;
    }

    /// <summary>
    /// The text still has the matches found before (in the same places, in the same lines): what was chosen among them
    /// can be replaced. The search may have stopped at its limit, so there may be more of them now.
    /// </summary>
    public static bool StillThere(string text, SearchOptions options, IReadOnlyList<SearchHit> found)
    {
        var now = FindAll(text, options);
        return now.Count >= found.Count && found.Zip(now).All(p =>
            (p.First.Offset, p.First.Length, p.First.LineText) == (p.Second.Offset, p.Second.Length, p.Second.LineText));
    }

    /// <summary>Replaces all matches; returns the new text and the count.</summary>
    public static (string Text, int Count) ReplaceAll(string text, SearchOptions options, string replacement)
    {
        int caret = 0;
        return ReplaceIn(text, options, replacement, 0, text.Length, ref caret);
    }

    /// <summary>
    /// Replaces the matches lying wholly in [<paramref name="start"/>, <paramref name="end"/>) (see
    /// <see cref="MatchesIn"/>); returns the new text of that range and the count.
    /// </summary>
    public static (string Text, int Count) ReplaceIn(string text, SearchOptions options, string replacement, int start, int end)
    {
        int caret = 0;
        return ReplaceIn(text, options, replacement, start, end, ref caret);
    }

    /// <summary>
    /// As above; <paramref name="caret"/> (an offset in the whole text) is moved to where its text is after the
    /// replacement: to the end of the replacement if it was inside a match. With <paramref name="only"/>, only the
    /// matches at these offsets are replaced.
    /// </summary>
    public static (string Text, int Count) ReplaceIn(string text, SearchOptions options, string replacement, int start, int end, ref int caret,
        IReadOnlySet<int>? only = null)
    {
        if (options.Pattern.Length == 0) return (text[start..end], 0);
        var regex = options.ToRegex();
        string repl = options.PrepareReplacement(replacement);
        var sb = new StringBuilder(end - start);
        int pos = start, count = 0, moved = caret;
        foreach (Match m in MatchesIn(regex, text, start, end))
        {
            if (only?.Contains(m.Index) == false) continue;
            string r = m.Result(repl);
            sb.Append(text, pos, m.Index - pos).Append(r);
            pos = m.Index + m.Length;
            count++;
            if (pos <= caret && m.Index < caret) moved += r.Length - m.Length;
            else if (m.Index < caret) moved = start + sb.Length;
        }
        sb.Append(text, pos, end - pos);
        caret = moved;
        return (sb.ToString(), count);
    }

    /// <summary>Line start offsets for mapping match positions to line numbers.</summary>
    public sealed class LineIndex
    {
        private readonly List<int> _starts;

        private LineIndex(List<int> starts) => _starts = starts;

        public static LineIndex Build(string text)
        {
            var starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c == '\r')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\n') i++;
                    starts.Add(i + 1);
                }
                else if (c == '\n') starts.Add(i + 1);
            }
            return new LineIndex(starts);
        }

        public int LineOf(int offset)
        {
            int i = _starts.BinarySearch(offset);
            return i >= 0 ? i : ~i - 1;
        }

        public int Start(int line) => _starts[line];

        public int End(int line, string text)
        {
            int end = line + 1 < _starts.Count ? _starts[line + 1] : text.Length;
            while (end > _starts[line] && text[end - 1] is '\n' or '\r') end--;
            return end;
        }
    }
}

public sealed record FileSearchOptions(
    string Directory,
    string Include = "*.*",
    string Exclude = "bin;obj;.git;node_modules;.vs",
    bool Recursive = true,
    bool IncludeHidden = false,
    bool IncludeBinary = false)
{
    /// <summary>Files left out and counted as skipped (confidential documents, ones that cannot be edited).</summary>
    public IReadOnlySet<string>? LeaveOut { get; init; }

    /// <summary>
    /// These files instead of those of the folder (a solution's or project's): the filters are applied to them, and the
    /// exclusions to their paths from <see cref="Directory"/>. All of them are searched, hidden ones too: they are listed.
    /// </summary>
    public IReadOnlyList<string>? Files { get; init; }
}

/// <summary>
/// What a search in files did. Skipped: files left out, that could not be read, are too large, or took the expression
/// too long. Limited: it stopped at <see cref="FileSearch.MaxHits"/>.
/// </summary>
public readonly record struct FileSearchOutcome(int Files, int Hits, int Skipped, bool Limited);

/// <summary>Searches files on disk in parallel. Binary files are skipped unless asked for; encodings are detected per file.</summary>
public static class FileSearch
{
    /// <summary>A search stops here: "e" in a large folder has millions of matches, which nobody reads and which fill the memory.</summary>
    public const int MaxHits = 10_000;

    public static IEnumerable<string> EnumerateFiles(FileSearchOptions options, CancellationToken ct)
    {
        var include = Globs(options.Include);
        var exclude = options.Exclude.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(GlobToRegex).ToList();
        if (options.Files is { } listed)
        {
            foreach (var f in listed)
            {
                ct.ThrowIfCancellationRequested();
                if (include.Count > 0 && !include.Any(r => r.IsMatch(Path.GetFileName(f)))) continue;
                if (Path.GetRelativePath(options.Directory, f).Split(['\\', '/']).Any(part => exclude.Any(r => r.IsMatch(part)))) continue;
                yield return f;
            }
            yield break;
        }
        var pending = new Stack<string>();
        pending.Push(options.Directory);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string dir = pending.Pop();
            IEnumerable<string> files, dirs;
            try
            {
                files = Directory.EnumerateFiles(dir);
                dirs = options.Recursive ? Directory.EnumerateDirectories(dir) : [];
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }

            foreach (var f in SafeList(files))
            {
                string name = Path.GetFileName(f);
                if (!options.IncludeHidden && IsHidden(f, name)) continue;
                if (exclude.Any(r => r.IsMatch(name))) continue;
                if (include.Count > 0 && !include.Any(r => r.IsMatch(name))) continue;
                yield return f;
            }
            foreach (var d in SafeList(dirs).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string name = Path.GetFileName(d);
                if (exclude.Any(r => r.IsMatch(name))) continue;
                if (!options.IncludeHidden && IsHidden(d, name)) continue;
                if (Files.FolderFiles.IsLink(d)) continue;
                pending.Push(d);
            }
        }
    }

    private static List<string> SafeList(IEnumerable<string> items)
    {
        var list = new List<string>();
        try { list.AddRange(items); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    private static bool IsHidden(string path, string name)
    {
        if (name.StartsWith('.')) return true;
        try { return File.GetAttributes(path).HasFlag(FileAttributes.Hidden); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The filters; none (every file) also when "all files" is one of several ("*.cs;*.*" found only *.cs).</summary>
    private static List<Regex> Globs(string patterns)
    {
        var list = patterns.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return list.Any(p => p is "*" or "*.*") ? [] : list.Select(GlobToRegex).ToList();
    }

    /// <summary>The bytes of a file, also of one another program has open for writing (a log), as grep reads it.</summary>
    private static async Task<byte[]> ReadSharedAsync(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
        // It may grow meanwhile: read up to its length now; if it was cut short, what there is.
        var bytes = new byte[stream.Length];
        int read = await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, ct);
        return read == bytes.Length ? bytes : bytes[..read];
    }

    public static Regex GlobToRegex(string glob) =>
        new("^" + Regex.Escape(glob).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Searches files in parallel and reports hits per file as they are found.
    /// <paramref name="openDocumentText"/> supplies the current buffer for files open in the editor.
    /// With <paramref name="replacement"/> the hits say what they become.
    /// </summary>
    public static async Task<FileSearchOutcome> SearchAsync(
        FileSearchOptions fileOptions,
        SearchOptions searchOptions,
        Func<string, string?> openDocumentText,
        Action<IReadOnlyList<SearchHit>> onHits,
        CancellationToken ct,
        string? replacement = null)
    {
        searchOptions.ToRegex(); // validate early
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var gate = new object();
        bool limited = false;
        int files = 0, hits = 0, skipped = 0;
        try
        {
            await Parallel.ForEachAsync(EnumerateFiles(fileOptions, stop.Token),
                new ParallelOptions { CancellationToken = stop.Token, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
                async (path, token) =>
                {
                    if (fileOptions.LeaveOut?.Contains(path) == true) { Interlocked.Increment(ref skipped); return; }
                    Interlocked.Increment(ref files);
                    byte[]? binary = null;
                    string? text = openDocumentText(path);
                    if (text is null)
                    {
                        byte[] bytes;
                        try
                        {
                            var info = new FileInfo(path);
                            if (info.Length > 256L * 1024 * 1024) { Interlocked.Increment(ref skipped); return; }
                            bytes = await ReadSharedAsync(path, token);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Interlocked.Increment(ref skipped); return; }
                        var decoded = TextFile.Decode(bytes);
                        if (decoded.LooksBinary && !fileOptions.IncludeBinary) return;
                        if (decoded.LooksBinary) binary = bytes;
                        text = decoded.Text;
                    }
                    List<SearchHit> found;
                    try
                    {
                        found = binary is not null ? TextSearch.FindAllBytes(binary, searchOptions, path, ct: token)
                            : TextSearch.FindAll(text, searchOptions, path, ct: token, replacement: replacement);
                    }
                    catch (RegexMatchTimeoutException) { Interlocked.Increment(ref skipped); return; }
                    if (found.Count == 0) return;
                    lock (gate)
                    {
                        if (limited) return;
                        if (found.Count >= MaxHits - hits)
                        {
                            found = found.GetRange(0, MaxHits - hits);
                            limited = true;
                        }
                        hits += found.Count;
                        onHits(found);
                        if (limited) stop.Cancel();
                    }
                });
        }
        catch (OperationCanceledException) when (limited && !ct.IsCancellationRequested) { }
        return new(files, hits, skipped, limited);
    }
}
