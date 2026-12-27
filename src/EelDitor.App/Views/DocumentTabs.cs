using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using EelDitor.App.Documents;
using EelDitor.App.Services;

namespace EelDitor.App.Views;

/// <summary>
/// The open documents as tabs above the text (off by default, <see cref="AppSettings.ShowDocumentTabs"/>): the row of
/// Back and Forward, the newest last. The tabs cannot be moved. Only whole tabs that fit are shown: the last ones, or the ones
/// from the current document on when it is before them; the others are reached with Back and Forward.
/// A line under the row (in the window, behind the tabs) separates the tabs from the document; only the current tab reaches over it, one piece with the header below.
/// </summary>
public sealed class DocumentTabs : Panel
{
    private IReadOnlyList<EditorDocument> _documents = [];
    private int _current = -1, _first, _count;

    public event Action<EditorDocument>? Chosen;
    public event Action<EditorDocument>? CloseRequested;

    /// <summary>The context menu of a document's tab (the one of its row in the list of files).</summary>
    public Func<EditorDocument, ContextMenu>? MenuOf { get; set; }

    public DocumentTabs() => ClipToBounds = true;

    /// <summary>The documents whose tabs are on the screen (tests).</summary>
    internal IEnumerable<EditorDocument> Shown => _documents.Skip(_first).Take(_count);

    internal Control TabOf(EditorDocument doc) => Children[_documents.ToList().IndexOf(doc)];

    public void Show(IReadOnlyList<EditorDocument> documents, EditorDocument? current)
    {
        if (!_documents.SequenceEqual(documents))
        {
            // Most tabs stay (another document shown only moves one): each is made once.
            var tabs = _documents.Zip(Children).ToDictionary(x => x.First, x => x.Second);
            _documents = documents.ToList();
            Children.Clear();
            Children.AddRange(_documents.Select(d => tabs.GetValueOrDefault(d) ?? Tab(d)));
        }
        _current = _documents.ToList().FindIndex(d => ReferenceEquals(d, current));
        for (int i = 0; i < Children.Count; i++) Children[i].Classes.Set("current", i == _current);
        InvalidateMeasure();
        InvalidateArrange(); // the current tab is higher than the others
    }

    private Control Tab(EditorDocument doc)
    {
        var name = new TextBlock { MaxWidth = 200, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, [!TextBlock.TextProperty] = new Binding(nameof(EditorDocument.Title)) { Source = doc } };
        // Its place is kept when it is not shown, or the tabs would move under the pointer.
        var close = new Button { Content = "✕", Focusable = false, Classes = { "tabClose" } };
        ToolTip.SetTip(close, Loc.T("Button.Close"));
        close.Click += (_, e) => { e.Handled = true; CloseRequested?.Invoke(doc); };
        // At the top: the current tab is 1 px higher, and its text must not move.
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Children = { name, close } };
        var tab = new Border { Classes = { "docTab" }, Child = new Border { Classes = { "docTabLine" }, Child = row }, ContextMenu = MenuOf?.Invoke(doc) };
        tab[!ToolTip.TipProperty] = new Binding(nameof(EditorDocument.FilePath)) { Source = doc };
        tab.PointerPressed += (_, e) =>
        {
            var button = e.GetCurrentPoint(tab).Properties;
            if (button.IsLeftButtonPressed) Chosen?.Invoke(doc);
            else if (button.IsMiddleButtonPressed) CloseRequested?.Invoke(doc); // as in the list of files
            else return;
            e.Handled = true;
        };
        return tab;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var tab in Children) tab.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        double height = Children.Count == 0 ? 0 : Children.Max(c => c.DesiredSize.Height);
        return new Size(double.IsInfinity(availableSize.Width) ? Children.Sum(c => c.DesiredSize.Width) : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double Width(int i) => Children[i].DesiredSize.Width;
        int first = Children.Count;
        double used = 0;
        while (first > 0 && used + Width(first - 1) <= finalSize.Width) used += Width(--first);
        // The current document always has its tab, also in a window narrower than the tab.
        if (first == Children.Count && first > 0) first--;
        if (_current >= 0 && _current < first) first = _current;
        double x = 0;
        int count = 0;
        for (int i = 0; i < Children.Count; i++)
        {
            bool fits = i == first || (i > first && count == i - first && x + Width(i) <= finalSize.Width);
            double height = i == _current ? finalSize.Height : Math.Max(0, finalSize.Height - 1); // the others stand on the line
            Children[i].Arrange(new Rect(fits ? x : -10000, 0, Width(i), height));
            if (!fits) continue;
            x += Width(i);
            count++;
        }
        (_first, _count) = (first, count);
        return finalSize;
    }
}
