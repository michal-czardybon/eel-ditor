using System.Text;
using EelDitor.Core.Diff;

namespace EelDitor.Core.Git;

/// <summary>
/// A part of a file's changes to move between two versions of it: lines <paramref name="Start"/>.. (0-based,
/// <paramref name="Count"/> of them) of the version being changed give way to <paramref name="With"/>.
/// </summary>
public sealed record PartialEdit(int Start, int Count, IReadOnlyList<PartialLine> With);

/// <summary>A line put in: a line of the other version (copied byte for byte), or a text of its own (a line changed only in part).</summary>
public readonly record struct PartialLine(int OtherLine, string? Text = null);

/// <summary>
/// Builds the content of the index when only a part of a file's changes is staged or unstaged. It works on the bytes
/// git stores, line by line: what is not chosen stays exactly as it was (encoding, line endings, byte order mark).
/// </summary>
public static class PartialContent
{
    private static readonly Encoding Bytes = Encoding.Latin1; // a byte is a char and back

    private readonly record struct Line(string Content, string End);

    /// <summary>
    /// <paramref name="target"/> with the edits made (their lines are of <paramref name="target"/>, in order, not
    /// overlapping). Null when it cannot be done line by line: binary content or UTF-16.
    /// </summary>
    /// <param name="encoding">The encoding of lines given as text.</param>
    public static byte[]? Apply(byte[] target, byte[] other, IReadOnlyList<PartialEdit> edits, Encoding encoding)
    {
        if (target.AsSpan().Contains((byte)0) || other.AsSpan().Contains((byte)0)) return null;
        // The byte order mark is the file's, not its first line's (a line put above it would leave it in the middle).
        bool HasBom(byte[] content) => content.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        bool bom = HasBom(target.Length > 0 ? target : other);
        var lines = Split(HasBom(target) ? target[3..] : target);
        var source = Split(HasBom(other) ? other[3..] : other);
        // New lines take the line ending of a file that has only one: staging a line must not mix them.
        var ends = lines.Select(l => l.End).Where(e => e.Length > 0).Distinct().Take(2).ToList();
        string? only = ends.Count == 1 ? ends[0] : null;
        string usual = only ?? lines.Concat(source).Select(l => l.End).FirstOrDefault(e => e.Length > 0) ?? "\n";

        var result = new List<Line>(lines.Count);
        int at = 0;
        foreach (var edit in edits)
        {
            if (edit.Start < at || edit.Count < 0 || edit.Start + edit.Count > lines.Count) return null;
            result.AddRange(lines.Skip(at).Take(edit.Start - at));
            at = edit.Start + edit.Count;
            // A line changed only in part is written anew: only when the encoding gives its other part back as it was.
            if (edit.With.Any(w => w.Text is not null)
                && lines.Skip(edit.Start).Take(edit.Count).Any(l => !SurvivesDecoding(l.Content, encoding))) return null;
            for (int i = 0; i < edit.With.Count; i++)
            {
                var with = edit.With[i];
                if (with.Text is { } text)
                {
                    byte[] encoded;
                    try { encoded = Strict(encoding).GetBytes(text); }
                    catch (EncoderFallbackException) { return null; }
                    result.Add(new Line(Bytes.GetString(encoded), usual));
                }
                else if (with.OtherLine < 0 || with.OtherLine >= source.Count) return null;
                else
                {
                    var line = source[with.OtherLine];
                    result.Add(only is not null && line.End.Length > 0 ? line with { End = only } : line);
                }
            }
        }
        result.AddRange(lines.Skip(at));

        // The text ends where its last line does; every other line has a line ending.
        var sb = new StringBuilder(target.Length + 256);
        if (bom) sb.Append(Bytes.GetString(Encoding.UTF8.Preamble));
        for (int i = 0; i < result.Count; i++)
        {
            sb.Append(result[i].Content);
            if (i < result.Count - 1) sb.Append(result[i].End.Length > 0 ? result[i].End : usual);
        }
        return Bytes.GetBytes(sb.ToString());
    }

    /// <summary>How many lines the content has here; the same count as in the comparison, or its line numbers do not apply.</summary>
    public static int LineCount(byte[] content) => Split(content).Count;

    /// <summary>
    /// The edits that take the chosen lines of a comparison over. The comparison's left side is the older version;
    /// <paramref name="toLeft"/>: the left (index) gets lines of the right (the file), as in staging; otherwise the right
    /// (index) gets back lines of the left (HEAD), as in unstaging. In a changed block a line and the similar line it is paired
    /// with go together, so one line of a block can be taken alone; an unpaired line is an added or a removed one.
    /// </summary>
    public static List<PartialEdit> Edits(DiffResult diff, Func<int, bool> leftChosen, Func<int, bool> rightChosen, bool toLeft)
    {
        var edits = new List<PartialEdit>();
        foreach (var b in diff.Blocks)
        {
            var with = new List<PartialLine>();
            // Lines that stay are part of the edit too: kept ones of the target cannot be named as lines of the other
            // version, so the block is cut into runs around them.
            int start = toLeft ? b.OldStart : b.NewStart, count = 0;
            void Flush()
            {
                if (count > 0 || with.Count > 0) edits.Add(new PartialEdit(start, count, with.ToList()));
                start += count;
                count = 0;
                with.Clear();
            }
            void Keep() { Flush(); start++; }

            int o = b.OldStart, n = b.NewStart, oldEnd = b.OldStart + b.OldCount, newEnd = b.NewStart + b.NewCount;
            void Unpaired(int oldTo, int newTo)
            {
                if (toLeft)
                {
                    for (; o < oldTo; o++) if (leftChosen(o)) count++; else Keep();
                    for (; n < newTo; n++) if (rightChosen(n)) with.Add(new PartialLine(n));
                }
                else
                {
                    for (; o < oldTo; o++) if (leftChosen(o)) with.Add(new PartialLine(o));
                    for (; n < newTo; n++) if (rightChosen(n)) count++; else Keep();
                }
            }
            foreach (var (nl, ol) in diff.NewToOldPairs.Where(p => p.Key >= b.NewStart && p.Key < newEnd).OrderBy(p => p.Key))
            {
                Unpaired(ol, nl);
                if (leftChosen(ol) || rightChosen(nl)) { count++; with.Add(new PartialLine(toLeft ? nl : ol)); }
                else Keep();
                o = ol + 1;
                n = nl + 1;
            }
            Unpaired(oldEnd, newEnd);
            Flush();
        }
        return edits;
    }

    private static Encoding Strict(Encoding encoding) =>
        Encoding.GetEncoding(encoding.CodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    private static bool SurvivesDecoding(string content, Encoding encoding)
    {
        try { return Bytes.GetString(Strict(encoding).GetBytes(Strict(encoding).GetString(Bytes.GetBytes(content)))) == content; }
        catch (Exception ex) when (ex is EncoderFallbackException or DecoderFallbackException) { return false; }
    }

    /// <summary>
    /// The edits that take one change of the word diff over (<see cref="WordDiffResult.Reverts"/>): only its words, the rest
    /// of its lines stays. The texts are the comparison's sides; <paramref name="toLeft"/> as in <see cref="Edits"/>.
    /// </summary>
    public static List<PartialEdit> Edits(string left, string right, WordRevert change, bool toLeft)
    {
        if (change.Lines is { } block)
        {
            var diff = LineDiff.Compute(left, right);
            return Edits(diff, l => l >= block.OldStart && l < block.OldStart + block.OldCount,
                r => r >= block.NewStart && r < block.NewStart + block.NewCount, toLeft);
        }
        var lines = LineDiff.SplitLines(toLeft ? left : right);
        var (first, column, last, end, text) = toLeft
            ? (change.OldLine, change.OldColumn, change.OldEndLine, change.OldEndColumn, change.NewText)
            : (change.Line, change.Column, change.EndLine, change.EndColumn, change.OldText);
        string changed = lines[first][..column] + text + lines[last][end..];
        return [new PartialEdit(first, last - first + 1, changed.Split('\n').Select(l => new PartialLine(-1, l)).ToList())];
    }

    private static List<Line> Split(byte[] content)
    {
        string text = Bytes.GetString(content);
        var lines = new List<Line>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\n' or '\r')) continue;
            int end = text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
            lines.Add(new Line(text[start..i], text.Substring(i, end)));
            i += end - 1;
            start = i + 1;
        }
        lines.Add(new Line(text[start..], ""));
        return lines;
    }
}
