namespace EelDitor.App.Documents;

/// <summary>
/// The documents shown, each once, in the order of viewing (kept in the session): Back and Forward go along the row and
/// change nothing in it. Showing another document puts it at the end, with the one shown before right before it: Back
/// returns there, and no document drops out of the row until it is closed. The tabs have another order.
/// </summary>
public sealed class NavigationHistory
{
    private readonly List<EditorDocument> _items = [];
    private int _current = -1;

    /// <summary>The row, the newest document last.</summary>
    public IReadOnlyList<EditorDocument> Items => _items;

    public EditorDocument? BackTarget => _current > 0 ? _items[_current - 1] : null;
    public EditorDocument? ForwardTarget => _current >= 0 && _current < _items.Count - 1 ? _items[_current + 1] : null;

    /// <summary>Another document is shown instead of <paramref name="from"/> (not by Back or Forward).</summary>
    public void Visit(EditorDocument? from, EditorDocument to)
    {
        if (ReferenceEquals(from, to)) return;
        if (from is not null) MoveToEnd(from);
        MoveToEnd(to);
        _current = _items.Count - 1;
    }

    /// <summary>The document to show for Back; null when there is none.</summary>
    public EditorDocument? Back() => BackTarget is { } target && GoTo(target) ? target : null;

    public EditorDocument? Forward() => ForwardTarget is { } target && GoTo(target) ? target : null;

    /// <summary>As many steps of Back or Forward as it takes to come to a document; false when it is not in the row.</summary>
    public bool GoTo(EditorDocument doc)
    {
        int index = _items.IndexOf(doc);
        if (index < 0) return false;
        _current = index;
        return true;
    }

    /// <summary>The last session's documents, in their order, before the ones already in the row.</summary>
    public void InsertFirst(IEnumerable<EditorDocument> documents)
    {
        var older = documents.Where(d => !_items.Contains(d)).Distinct().ToList();
        _items.InsertRange(0, older);
        if (_current >= 0) _current += older.Count;
    }

    /// <summary>A closed document leaves the row.</summary>
    public void Remove(EditorDocument doc)
    {
        int index = _items.IndexOf(doc);
        if (index < 0) return;
        _items.RemoveAt(index);
        if (index < _current || _current == _items.Count) _current--;
    }

    private void MoveToEnd(EditorDocument doc)
    {
        _items.Remove(doc);
        _items.Add(doc);
    }
}
