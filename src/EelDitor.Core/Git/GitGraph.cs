namespace EelDitor.Core.Git;

/// <summary>
/// One row of the branch graph: the commit's dot in lane <see cref="Node"/>, the lines in the upper half of the row
/// (from a lane at its top to a lane at its middle) and in the lower half (from the middle to the bottom). A lane
/// that only passes by is a line from (i, i) in both halves.
/// </summary>
public sealed record GitGraphRow(int Node, int Lanes, bool Merge,
    IReadOnlyList<(int From, int To)> Top, IReadOnlyList<(int From, int To)> Bottom);

/// <summary>
/// Lays out the lanes of the branch graph for commits listed newest first (each listed after all of its children,
/// as <c>--topo-order</c> lists them). Each lane waits for a commit: a commit takes the lane that waits for it (the
/// leftmost when several do: the others join it), its first parent continues in that lane and each further parent
/// gets a lane of its own, the first free one. The state carries over to the next page of the log.
/// </summary>
public sealed class GitGraph
{
    private readonly List<string?> _lanes = [];

    public GitGraphRow Next(string hash, IReadOnlyList<string> parents)
    {
        var before = _lanes.ToList();
        int node = _lanes.IndexOf(hash);
        if (node < 0) node = FreeLane();   // a commit no listed commit is a child of (a branch tip)

        var top = new List<(int, int)>();
        for (int i = 0; i < before.Count; i++)
            if (before[i] is { } waiting) top.Add((i, waiting == hash ? node : i));

        for (int i = 0; i < _lanes.Count; i++) if (_lanes[i] == hash) _lanes[i] = null;
        var bottom = new List<(int, int)>();
        for (int i = 0; i < _lanes.Count; i++) if (_lanes[i] is not null) bottom.Add((i, i));

        for (int p = 0; p < parents.Count; p++)
        {
            int lane = _lanes.IndexOf(parents[p]);
            if (lane < 0)
            {
                lane = p == 0 ? node : FreeLane();   // the commit's own lane is free: it no longer waits for it
                _lanes[lane] = parents[p];
            }
            bottom.Add((node, lane));
        }
        while (_lanes.Count > 0 && _lanes[^1] is null) _lanes.RemoveAt(_lanes.Count - 1);
        int lanes = Math.Max(Math.Max(before.Count, _lanes.Count), node + 1);
        return new GitGraphRow(node, lanes, parents.Count > 1, top, bottom);
    }

    private int FreeLane()
    {
        int free = _lanes.IndexOf(null);
        if (free >= 0) return free;
        _lanes.Add(null);
        return _lanes.Count - 1;
    }
}
