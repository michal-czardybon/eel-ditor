namespace EelDitor.App.Documents;

/// <summary>
/// The documents visited, as a browser keeps pages: Back returns to the document shown before, Forward goes again
/// where Back came from (like undo and redo). Visiting another document clears Forward. Closed documents drop out;
/// the same document never follows itself.
/// </summary>
public sealed class NavigationHistory
{
    private readonly List<EditorDocument> _back = [];
    private readonly List<EditorDocument> _forward = [];

    /// <summary>The longest history kept (the oldest entries go first).</summary>
    public const int Limit = 100;

    public EditorDocument? BackTarget => _back.Count > 0 ? _back[^1] : null;
    public EditorDocument? ForwardTarget => _forward.Count > 0 ? _forward[^1] : null;

    /// <summary>Another document is shown instead of <paramref name="from"/> (not by Back or Forward).</summary>
    public void Visit(EditorDocument from, EditorDocument to)
    {
        if (ReferenceEquals(from, to)) return;
        Push(_back, from, to);
        _forward.Clear();
    }

    /// <summary>The document to show for Back, recording <paramref name="current"/> for Forward; null when there is none.</summary>
    public EditorDocument? Back(EditorDocument? current) => Move(_back, _forward, current);

    public EditorDocument? Forward(EditorDocument? current) => Move(_forward, _back, current);

    /// <summary>A closed document leaves the history.</summary>
    public void Remove(EditorDocument doc)
    {
        _back.RemoveAll(d => ReferenceEquals(d, doc));
        _forward.RemoveAll(d => ReferenceEquals(d, doc));
        Collapse(_back);
        Collapse(_forward);
    }

    private static EditorDocument? Move(List<EditorDocument> from, List<EditorDocument> to, EditorDocument? current)
    {
        while (from.Count > 0 && ReferenceEquals(from[^1], current)) from.RemoveAt(from.Count - 1);
        if (from.Count == 0) return null;
        var target = from[^1];
        from.RemoveAt(from.Count - 1);
        if (current is not null) Push(to, current, target);
        return target;
    }

    private static void Push(List<EditorDocument> list, EditorDocument doc, EditorDocument next)
    {
        if (list.Count > 0 && ReferenceEquals(list[^1], doc)) return;
        list.Add(doc);
        if (list.Count > Limit) list.RemoveAt(0);
        // Going back would show the same document as now: not a step.
        if (ReferenceEquals(doc, next)) list.RemoveAt(list.Count - 1);
    }

    /// <summary>Removing a document can leave the same one twice in a row: once is enough.</summary>
    private static void Collapse(List<EditorDocument> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
            if (ReferenceEquals(list[i], list[i - 1])) list.RemoveAt(i);
    }
}
