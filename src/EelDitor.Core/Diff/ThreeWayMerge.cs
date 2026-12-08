using EelDitor.Core.Text;

namespace EelDitor.Core.Diff;

/// <summary>The merged text, and how many places both sides changed differently (marked in the text).</summary>
public sealed record MergeResult(string Text, int Conflicts);

/// <summary>
/// Three-way merge by lines, as <c>git merge-file</c> does it: a change made by one side only is taken; places both
/// sides changed (or neighbouring lines) become a conflict between <c>&lt;&lt;&lt;&lt;&lt;&lt;&lt;</c> and
/// <c>&gt;&gt;&gt;&gt;&gt;&gt;&gt;</c> markers, unless both made the same change. Each line keeps its own ending.
/// </summary>
public static class ThreeWayMerge
{
    public static MergeResult Merge(string baseText, string mine, string theirs, string mineLabel, string theirsLabel)
    {
        var mineLines = LineDiff.SplitLines(mine);
        var theirLines = LineDiff.SplitLines(theirs);
        var mineEnds = Endings(mine);
        var theirEnds = Endings(theirs);
        string newLine = mineEnds.Concat(theirEnds).Concat(Endings(baseText)).FirstOrDefault(e => e.Length > 0) ?? "\n";

        var blocks = LineDiff.Compute(baseText, mine).Blocks.Select(b => (Block: b, Mine: true))
            .Concat(LineDiff.Compute(baseText, theirs).Blocks.Select(b => (Block: b, Mine: false)))
            .OrderBy(b => b.Block.OldStart).ThenBy(b => b.Block.OldStart + b.Block.OldCount)
            .ToList();

        var output = new List<(string Text, string End)>();
        int conflicts = 0;
        // How far each side's line numbers are from the base's, after the blocks handled so far.
        int mineShift = 0, theirShift = 0, done = 0;
        void FromMine(int first, int count)
        {
            for (int i = first; i < first + count; i++) output.Add((mineLines[i], mineEnds[i]));
        }
        void FromTheirs(int first, int count)
        {
            for (int i = first; i < first + count; i++) output.Add((theirLines[i], theirEnds[i]));
        }

        for (int n = 0; n < blocks.Count;)
        {
            // The blocks of both sides that overlap or touch are one place.
            int low = blocks[n].Block.OldStart, high = low + blocks[n].Block.OldCount;
            int mineDelta = 0, theirDelta = 0;
            bool byMine = false, byTheirs = false;
            for (; n < blocks.Count && blocks[n].Block.OldStart <= high; n++)
            {
                var (b, isMine) = blocks[n];
                high = Math.Max(high, b.OldStart + b.OldCount);
                if (isMine) { mineDelta += b.NewCount - b.OldCount; byMine = true; }
                else { theirDelta += b.NewCount - b.OldCount; byTheirs = true; }
            }

            FromMine(done + mineShift, low - done);
            int mineStart = low + mineShift, mineCount = high - low + mineDelta;
            int theirStart = low + theirShift, theirCount = high - low + theirDelta;
            if (!byTheirs) FromMine(mineStart, mineCount);
            else if (!byMine) FromTheirs(theirStart, theirCount);
            else if (mineLines.AsSpan(mineStart, mineCount).SequenceEqual(theirLines.AsSpan(theirStart, theirCount)))
                FromMine(mineStart, mineCount);
            else
            {
                conflicts++;
                output.Add(("<<<<<<< " + mineLabel, newLine));
                FromMine(mineStart, mineCount);
                Terminate(output, newLine);
                output.Add(("=======", newLine));
                FromTheirs(theirStart, theirCount);
                Terminate(output, newLine);
                output.Add((">>>>>>> " + theirsLabel, high < LineDiff.SplitLines(baseText).Length ? newLine : ""));
            }
            mineShift += mineDelta;
            theirShift += theirDelta;
            done = high;
        }
        FromMine(done + mineShift, mineLines.Length - done - mineShift);

        // Every line but the last needs an ending (a side's last line may have none).
        for (int i = 0; i < output.Count - 1; i++)
            if (output[i].End.Length == 0) output[i] = (output[i].Text, newLine);
        string text = string.Concat(output.Select(l => l.Text + l.End));

        // Only the other side converted the line endings: that is a change too.
        var original = EolStats.Analyze(baseText);
        var changed = EolStats.Analyze(theirs);
        var kept = EolStats.Analyze(mine);
        var from = original.Dominant(EolKind.Lf);
        var to = changed.Dominant(from);
        if (to != from && !changed.IsMixed && !kept.IsMixed && kept.Dominant(from) == from) text = EolConverter.Convert(text, to);
        return new MergeResult(text, conflicts);
    }

    private static void Terminate(List<(string Text, string End)> lines, string newLine)
    {
        // The empty line after a final line break is not a line of its own before a marker.
        if (lines[^1] is { Text.Length: 0, End.Length: 0 }) lines.RemoveAt(lines.Count - 1);
        else if (lines[^1].End.Length == 0) lines[^1] = (lines[^1].Text, newLine);
    }

    /// <summary>The ending of each line, in the order of <see cref="LineDiff.SplitLines"/> (the last one: none).</summary>
    private static string[] Endings(string text)
    {
        var ends = new List<string>();
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n') { ends.Add("\r\n"); i++; }
            else if (text[i] is '\r' or '\n') ends.Add(text[i].ToString());
        }
        ends.Add("");
        return [.. ends];
    }
}
