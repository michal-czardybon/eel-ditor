using DiffPlex;
using DiffPlex.Chunkers;

namespace EelDitor.Core.Diff;

public enum DiffKind { Deleted, Inserted, Modified }

/// <summary>A changed region. Line numbers are 0-based; a count of 0 means "nothing on this side".</summary>
public sealed record DiffBlock(DiffKind Kind, int OldStart, int OldCount, int NewStart, int NewCount);

/// <summary>A changed character range inside one line.</summary>
public readonly record struct InlineChange(int Line, int Start, int Length);

public sealed class DiffResult
{
    public required IReadOnlyList<DiffBlock> Blocks { get; init; }
    public required IReadOnlyList<InlineChange> OldInline { get; init; }
    public required IReadOnlyList<InlineChange> NewInline { get; init; }
    public required int OldLineCount { get; init; }
    public required int NewLineCount { get; init; }

    /// <summary>
    /// Inside modified blocks, the old line each new line is paired with (by similarity, see
    /// <see cref="LineDiff.PairLines"/>). A line of a modified block without a pair was deleted or inserted there.
    /// </summary>
    public IReadOnlyDictionary<int, int> NewToOldPairs { get; init; } = new Dictionary<int, int>();

    /// <summary>The reverse of <see cref="NewToOldPairs"/>.</summary>
    public IReadOnlyDictionary<int, int> OldToNewPairs { get; init; } = new Dictionary<int, int>();

    public bool Identical => Blocks.Count == 0;

    /// <summary>Whether a line of a modified block has a similar line on the other side (shown as changed, not as deleted or inserted).</summary>
    public bool IsPaired(int line, bool fromNew) => (fromNew ? NewToOldPairs : OldToNewPairs).ContainsKey(line);

    /// <summary>Maps a line of the new text to the corresponding line of the old text (for synchronized scrolling).</summary>
    public int MapNewToOld(int newLine) => Map(newLine, fromNew: true);

    public int MapOldToNew(int oldLine) => Map(oldLine, fromNew: false);

    /// <summary>
    /// The line on the other side that corresponds to <paramref name="line"/>: the same line for unchanged text,
    /// the paired line inside a modified block, or null when the line has no counterpart (inserted/deleted).
    /// </summary>
    public int? Counterpart(int line, bool fromNew)
    {
        foreach (var b in Blocks)
        {
            int start = fromNew ? b.NewStart : b.OldStart;
            int count = fromNew ? b.NewCount : b.OldCount;
            int otherStart = fromNew ? b.OldStart : b.NewStart;
            int otherCount = fromNew ? b.OldCount : b.NewCount;
            if (line < start) break;
            if (line < start + count)
                return (fromNew ? NewToOldPairs : OldToNewPairs).TryGetValue(line, out int paired) ? paired : null;
        }
        int mapped = Map(line, fromNew);
        int max = fromNew ? OldLineCount : NewLineCount;
        return mapped < max ? mapped : null;
    }

    /// <summary>The block containing <paramref name="line"/> on the given side, or null for an unchanged line.</summary>
    public DiffBlock? BlockAt(int line, bool fromNew) =>
        Blocks.FirstOrDefault(b => fromNew
            ? line >= b.NewStart && line < b.NewStart + b.NewCount
            : line >= b.OldStart && line < b.OldStart + b.OldCount);

    private int Map(int line, bool fromNew)
    {
        int delta = 0;
        foreach (var b in Blocks)
        {
            int start = fromNew ? b.NewStart : b.OldStart;
            int count = fromNew ? b.NewCount : b.OldCount;
            int otherStart = fromNew ? b.OldStart : b.NewStart;
            int otherCount = fromNew ? b.OldCount : b.NewCount;
            if (line < start) break;
            if (line < start + count)
            {
                if ((fromNew ? NewToOldPairs : OldToNewPairs).TryGetValue(line, out int paired)) return paired;
                return otherStart + (otherCount == 0 ? 0 : Math.Min(otherCount - 1, (line - start) * otherCount / Math.Max(1, count)));
            }
            delta = (otherStart + otherCount) - (start + count);
        }
        int max = fromNew ? OldLineCount : NewLineCount;
        return Math.Clamp(line + delta, 0, Math.Max(0, max - 1));
    }
}

public static class LineDiff
{
    /// <summary>A modified block larger than this (old lines × new lines) keeps its lines paired in order.</summary>
    private const int MaxPairingCells = 250_000;

    /// <summary>Lines this similar (0..1, see <see cref="Similarity"/>) are one line changed; less, one deleted and one inserted.</summary>
    private const double SimilarLines = 0.5;

    /// <summary>
    /// Line diff with character-level detail for modified lines. Line terminators are ignored.
    /// Two steps after the plain diff (as WinMerge and git do): an inserted or deleted block that could equally stand
    /// a line higher or lower is placed where its edge is a blank line (a new method ends with its own blank line, not
    /// the previous one's), and a modified block's lines are paired by similarity, not by position: with lines
    /// deleted and others inserted in one place, the first old line was compared with the first new one whatever
    /// they were, and the character changes marked nonsense.
    /// </summary>
    public static DiffResult Compute(string oldText, string newText, bool ignoreWhitespace = false)
    {
        var oldLines = SplitLines(oldText);
        var newLines = SplitLines(newText);
        var differ = new Differ();
        // Against an empty text (a new or a deleted file) all is one change: its one empty line is the end of the other
        // text, not the first blank line in it, which would cut the change in two.
        var lineBlocks = oldText.Length == 0 && newLines.Length > 1 && newLines[^1].Length == 0 ? [new ItemBlock(0, 0, 0, newLines.Length - 1)]
            : newText.Length == 0 && oldLines.Length > 1 && oldLines[^1].Length == 0 ? [new ItemBlock(0, oldLines.Length - 1, 0, 0)]
            : ignoreWhitespace
            ? SharedItemsDiff.Compute(oldLines.Select(Squeeze).ToArray(), newLines.Select(Squeeze).ToArray())
            : SharedItemsDiff.Compute(oldLines, newLines);

        var blocks = new List<DiffBlock>();
        foreach (var b in lineBlocks)
        {
            var kind = b.OldCount == 0 ? DiffKind.Inserted : b.NewCount == 0 ? DiffKind.Deleted : DiffKind.Modified;
            blocks.Add(new DiffBlock(kind, b.OldStart, b.OldCount, b.NewStart, b.NewCount));
        }
        Func<string, string, bool> same = ignoreWhitespace
            ? (a, b) => string.Equals(Squeeze(a), Squeeze(b), StringComparison.Ordinal)
            : (a, b) => string.Equals(a, b, StringComparison.Ordinal);
        SlideToBlankLines(blocks, oldLines, newLines, same);

        var oldInline = new List<InlineChange>();
        var newInline = new List<InlineChange>();
        var newToOld = new Dictionary<int, int>();
        var oldToNew = new Dictionary<int, int>();
        foreach (var b in blocks)
        {
            if (b.Kind != DiffKind.Modified) continue;
            foreach (var (ol, nl) in PairLines(oldLines, b.OldStart, b.OldCount, newLines, b.NewStart, b.NewCount))
            {
                newToOld[nl] = ol;
                oldToNew[ol] = nl;
                if (oldLines[ol].Length + newLines[nl].Length > 4000) continue;
                var chars = differ.CreateDiffs(oldLines[ol], newLines[nl], false, false, new CharacterChunker());
                foreach (var c in chars.DiffBlocks)
                {
                    if (c.DeleteCountA > 0) oldInline.Add(new InlineChange(ol, c.DeleteStartA, c.DeleteCountA));
                    if (c.InsertCountB > 0) newInline.Add(new InlineChange(nl, c.InsertStartB, c.InsertCountB));
                }
            }
        }
        return new DiffResult
        {
            Blocks = blocks,
            OldInline = oldInline,
            NewInline = newInline,
            OldLineCount = oldLines.Length,
            NewLineCount = newLines.Length,
            NewToOldPairs = newToOld,
            OldToNewPairs = oldToNew,
        };
    }

    public static string[] SplitLines(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    /// <summary>The same lines when spaces and tabs are left out: what <see cref="Compute"/> then finds no difference in.</summary>
    public static bool SameButWhitespace(string[] oldLines, string[] newLines) =>
        oldLines.Length == newLines.Length && oldLines.Zip(newLines).All(p => p.First == p.Second || Squeeze(p.First) == Squeeze(p.Second));

    private static string Squeeze(string s) => string.Concat(s.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>
    /// Moves each inserted or deleted block, among the places it could equally stand (the line after it is the same
    /// as its first, or the line before it the same as its last), to the one whose edges are blank lines.
    /// </summary>
    private static void SlideToBlankLines(List<DiffBlock> blocks, string[] oldLines, string[] newLines, Func<string, string, bool> same)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            if (b.Kind == DiffKind.Modified) continue;
            bool inserted = b.Kind == DiffKind.Inserted;
            string[] lines = inserted ? newLines : oldLines;
            int start = inserted ? b.NewStart : b.OldStart;
            int count = inserted ? b.NewCount : b.OldCount;
            // How far the block may move without touching its neighbours (on both sides: unchanged lines pair up).
            int previousEnd = i == 0 ? 0 : inserted ? blocks[i - 1].NewStart + blocks[i - 1].NewCount : blocks[i - 1].OldStart + blocks[i - 1].OldCount;
            int previousOtherEnd = i == 0 ? 0 : inserted ? blocks[i - 1].OldStart + blocks[i - 1].OldCount : blocks[i - 1].NewStart + blocks[i - 1].NewCount;
            int nextStart = i + 1 < blocks.Count ? (inserted ? blocks[i + 1].NewStart : blocks[i + 1].OldStart) : lines.Length;
            int nextOtherStart = i + 1 < blocks.Count ? (inserted ? blocks[i + 1].OldStart : blocks[i + 1].NewStart) : (inserted ? oldLines : newLines).Length;
            int otherStart = inserted ? b.OldStart : b.NewStart;

            int up = 0;
            while (start - up - 1 >= previousEnd && otherStart - up - 1 >= previousOtherEnd
                   && same(lines[start - up - 1], lines[start - up - 1 + count])) up++;
            int down = 0;
            while (start + count + down < nextStart && otherStart + down < nextOtherStart
                   && same(lines[start + down], lines[start + count + down])) down++;
            if (up == 0 && down == 0) continue;

            int best = 0, bestScore = int.MinValue;
            for (int shift = -up; shift <= down; shift++)
            {
                int s = start + shift;
                bool Blank(int line) => line < 0 || line >= lines.Length || string.IsNullOrWhiteSpace(lines[line]);
                // A block that ends with a blank line and starts with text, after a blank line or the file's start.
                int score = (Blank(s + count - 1) ? 2 : 0) + (!Blank(s) ? 1 : 0) + (Blank(s - 1) ? 1 : 0);
                if (score > bestScore || (score == bestScore && shift == 0)) { best = shift; bestScore = score; }
            }
            if (best != 0)
                blocks[i] = b with { OldStart = b.OldStart + best, NewStart = b.NewStart + best };
        }
    }

    /// <summary>
    /// Pairs the lines of a modified block by similarity, in order (no crossing), most similar overall: a line with
    /// no similar line on the other side stays unpaired (deleted or inserted). A very large block, and one with no
    /// lines alike at all, pairs in order.
    /// </summary>
    public static IReadOnlyList<(int Old, int New)> PairLines(string[] oldLines, int oldStart, int oldCount,
        string[] newLines, int newStart, int newCount)
    {
        var pairs = new List<(int, int)>();
        if (oldCount == 0 || newCount == 0) return pairs;
        if ((long)oldCount * newCount > MaxPairingCells || (oldCount == 1 && newCount == 1))
        {
            for (int i = 0; i < Math.Min(oldCount, newCount); i++) pairs.Add((oldStart + i, newStart + i));
            return pairs;
        }
        var oldGrams = Enumerable.Range(oldStart, oldCount).Select(l => Bigrams(oldLines[l])).ToArray();
        var newGrams = Enumerable.Range(newStart, newCount).Select(l => Bigrams(newLines[l])).ToArray();
        // score[i, j]: the best total similarity of the first i old and j new lines.
        var score = new double[oldCount + 1, newCount + 1];
        var sim = new double[oldCount, newCount];
        for (int i = 1; i <= oldCount; i++)
            for (int j = 1; j <= newCount; j++)
            {
                double s = sim[i - 1, j - 1] = Similarity(oldLines[oldStart + i - 1], newLines[newStart + j - 1], oldGrams[i - 1], newGrams[j - 1]);
                double best = Math.Max(score[i - 1, j], score[i, j - 1]);
                if (s >= SimilarLines) best = Math.Max(best, score[i - 1, j - 1] + s);
                score[i, j] = best;
            }
        for (int i = oldCount, j = newCount; i > 0 && j > 0;)
        {
            if (sim[i - 1, j - 1] >= SimilarLines && score[i, j] == score[i - 1, j - 1] + sim[i - 1, j - 1])
            {
                pairs.Add((oldStart + i - 1, newStart + j - 1));
                i--; j--;
            }
            else if (score[i, j] == score[i - 1, j]) i--;
            else j--;
        }
        pairs.Reverse();
        // Nothing alike at all (a block rewritten): its lines are compared in order, as before.
        if (pairs.Count == 0)
            for (int i = 0; i < Math.Min(oldCount, newCount); i++) pairs.Add((oldStart + i, newStart + i));
        return pairs;
    }

    /// <summary>
    /// How alike two lines are, 0..1: the Dice coefficient of their character pairs, indentation and case left out. Blank
    /// lines are alike only a little (they pair when nothing better does, not across text).
    /// </summary>
    private static double Similarity(string a, string b, Dictionary<int, int> gramsA, Dictionary<int, int> gramsB)
    {
        string ta = a.Trim(), tb = b.Trim();
        if (ta.Length == 0 || tb.Length == 0) return ta.Length == tb.Length ? SimilarLines : 0;
        if (string.Equals(ta, tb, StringComparison.OrdinalIgnoreCase)) return 1;
        int total = Math.Max(1, ta.Length - 1) + Math.Max(1, tb.Length - 1);
        int common = 0;
        foreach (var (gram, n) in gramsA)
            if (gramsB.TryGetValue(gram, out int m)) common += Math.Min(n, m);
        return 2.0 * common / total;
    }

    private static Dictionary<int, int> Bigrams(string line)
    {
        string t = line.Trim().ToLowerInvariant();
        var grams = new Dictionary<int, int>();
        if (t.Length == 1) grams[t[0]] = 1;
        for (int i = 0; i + 1 < t.Length; i++)
        {
            int key = (t[i] << 16) | t[i + 1];
            grams[key] = grams.GetValueOrDefault(key) + 1;
        }
        return grams;
    }
}
