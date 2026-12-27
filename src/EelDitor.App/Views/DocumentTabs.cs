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
/// The open documents as tabs above the text (off by default, <see cref="AppSettings.ShowDocumentTabs"/>), as in a browser:
/// each stays in its place until the user drags it to another. When they do not all fit, two arrows at the end of the row
/// and the mouse wheel scroll them, the tab after the last whole one is drawn cut off, and a document that comes to be shown
/// brings its whole tab into sight.
/// A line under the row (in the window, behind the tabs) separates the tabs from the document; only the current tab reaches over it, one piece with the header below.
/// </summary>
public sealed class DocumentTabs : Panel
{
    /// <summary>How far the pointer goes with the button pressed before the tab moves: a click with a shaking hand moves nothing.</summary>
    private const double DragStart = 8;

    private readonly List<EditorDocument> _documents = [];
    private readonly Dictionary<EditorDocument, Control> _tabs = [];
    private readonly RepeatButton _left, _right;
    private EditorDocument? _currentDocument;
    private int _first, _count;

    /// <summary>The current tab is kept in sight: until the user scrolls away from it.</summary>
    private bool _follow = true;

    private EditorDocument? _pressed;
    private double _pressedAt;
    private bool _dragging;

    public event Action<EditorDocument>? Chosen;
    public event Action<EditorDocument>? CloseRequested;

    /// <summary>The user has dragged a tab to another place (its index after the move).</summary>
    public event Action<EditorDocument, int>? Moved;

    /// <summary>The context menu of a document's tab (the one of its row in the list of files).</summary>
    public Func<EditorDocument, ContextMenu>? MenuOf { get; set; }

    public DocumentTabs()
    {
        ClipToBounds = true;
        Background = Brushes.Transparent; // the wheel works between and after the tabs too
        RepeatButton Arrow(string text, string tip, int step)
        {
            var button = new RepeatButton { Content = text, Focusable = false, Classes = { "tabScroll" } };
            ToolTip.SetTip(button, Loc.T(tip));
            button.Click += (_, _) => Scroll(step);
            Children.Add(button);
            return button;
        }
        _left = Arrow("‹", "Nav.TabsLeft", -1);
        _right = Arrow("›", "Nav.TabsRight", 1);
        PointerWheelChanged += (_, e) =>
        {
            double delta = e.Delta.Y != 0 ? e.Delta.Y : e.Delta.X;
            if (delta != 0) Scroll(delta > 0 ? -1 : 1);
            e.Handled = true;
        };
        PointerMoved += (_, e) => Drag(e.GetPosition(this).X);
        PointerReleased += (_, e) => { if (_pressed is not null) e.Pointer.Capture(null); };
        PointerCaptureLost += (_, _) => 
        {
            (_pressed, _dragging) = (null, false);
            InvalidateArrange(); // a cut tab pressed comes whole into sight now
        };
    }

    /// <summary>The documents whose whole tabs are on the screen (tests).</summary>
    internal IEnumerable<EditorDocument> Shown => _documents.Skip(_first).Take(_count);

    /// <summary>The document whose tab is cut off at the end of the row (tests).</summary>
    internal EditorDocument? Cut { get; private set; }

    internal Control TabOf(EditorDocument doc) => _tabs[doc];

    internal (Button Left, Button Right) Arrows => (_left, _right);

    public void Show(IReadOnlyList<EditorDocument> documents, EditorDocument? current)
    {
        if (!_documents.SequenceEqual(documents))
        {
            var firstShown = _first < _documents.Count ? _documents[_first] : null;
            _documents.Clear();
            _documents.AddRange(documents);
            foreach (var gone in _tabs.Keys.Except(documents).ToList())
            {
                Children.Remove(_tabs[gone]);
                _tabs.Remove(gone);
            }
            foreach (var added in documents.Where(d => !_tabs.ContainsKey(d)).ToList()) Children.Add(_tabs[added] = Tab(added));
            // A tab closed on the left does not shift the ones in sight. (While dragging, the tab that moves may be the first.)
            if (!_dragging && firstShown is not null && _documents.IndexOf(firstShown) is >= 0 and var index) _first = index;
        }
        if (!ReferenceEquals(_currentDocument, current)) _follow = true;
        _currentDocument = current;
        foreach (var (doc, tab) in _tabs) tab.Classes.Set("current", ReferenceEquals(doc, current));
        InvalidateMeasure();
        InvalidateArrange(); // the current tab is higher than the others
    }

    private void Scroll(int step)
    {
        _follow = false;
        _first = Math.Max(0, _first + step); // ArrangeOverride keeps it from going past the end
        InvalidateArrange();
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
            if (button.IsLeftButtonPressed)
            {
                // Before the document is shown, which can arrange the row at once (see ArrangeOverride).
                (_pressed, _pressedAt, _dragging) = (doc, e.GetPosition(this).X, false);
                _follow = true; // also the current one, scrolled to where it is cut
                Chosen?.Invoke(doc);
                // Captured by the row, which stays while the tabs change places.
                e.Pointer.Capture(this);
            }
            else if (button.IsMiddleButtonPressed) CloseRequested?.Invoke(doc); // as in the list of files
            else return;
            e.Handled = true;
        };
        return tab;
    }

    private double WidthOf(int index) => _tabs[_documents[index]].DesiredSize.Width;

    /// <summary>
    /// The tab pressed changes places with its neighbour once the pointer would be over it in the new place (or a narrow
    /// tab and a wide one would go on changing places under a pointer that stands still).
    /// </summary>
    private void Drag(double x)
    {
        if (_pressed is null || (!_dragging && Math.Abs(x - _pressedAt) < DragStart)) return;
        int index = _documents.IndexOf(_pressed);
        if (index < 0) return; // closed meanwhile
        _dragging = true;
        // Counted from the widths: the row is not arranged again between two quick moves.
        double left = 0;
        for (int i = _first; i < index; i++) left += WidthOf(i);
        double width = WidthOf(index);
        int target = index;
        for (double end = left + width; target + 1 < _documents.Count && x >= end + Math.Max(0, WidthOf(target + 1) - width);)
        {
            end += WidthOf(++target);
            if (target >= _first + _count) break; // one tab out of sight at a time
        }
        if (target == index)
            for (double start = left; target > 0 && (target <= _first ? x < 0 : x < start - Math.Max(0, WidthOf(target - 1) - width));)
            {
                bool outOfSight = target <= _first;
                start -= WidthOf(--target);
                if (outOfSight) break;
            }
        if (target == index) return;
        _follow = true;
        if (target < _first) _first = target; // the next move of the pointer counts from the row as it is now
        Moved?.Invoke(_pressed, target);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
        double height = _tabs.Count == 0 ? 0 : _tabs.Values.Max(c => c.DesiredSize.Height);
        return new Size(double.IsInfinity(availableSize.Width) ? _tabs.Values.Sum(c => c.DesiredSize.Width) : availableSize.Width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        int n = _documents.Count, current = _currentDocument is null ? -1 : _documents.IndexOf(_currentDocument);
        double arrows = _left.DesiredSize.Width + _right.DesiredSize.Width;
        bool all = Enumerable.Range(0, n).Sum(WidthOf) <= finalSize.Width;
        double width = all ? finalSize.Width : Math.Max(0, finalSize.Width - arrows);

        // The first tab in sight that still leaves no empty place after the last one.
        int last = n;
        for (double used = 0; last > 0 && used + WidthOf(last - 1) <= width;) used += WidthOf(--last);
        last = Math.Min(last, Math.Max(0, n - 1)); // at least one, also in a window narrower than the tab
        // Not under a pressed button: a cut tab would jump away from the pointer, and a small move would drag it further.
        if (_follow && current >= 0 && (_pressed is null || _dragging))
        {
            _first = Math.Min(_first, current);
            int from = current;
            for (double used = WidthOf(current); from > _first && used + WidthOf(from - 1) <= width;) used += WidthOf(--from);
            _first = Math.Max(_first, from);
        }
        _first = all ? 0 : Math.Clamp(_first, 0, last);

        double x = 0;
        _count = 0;
        Cut = null;
        for (int i = 0; i < n; i++)
        {
            // Up to the arrows: the last one is cut where there is no room for all of it, so that no empty place is left
            // there and it shows that there are more.
            bool shown = i >= _first && x < width, whole = x + WidthOf(i) <= width;
            double height = i == current ? finalSize.Height : Math.Max(0, finalSize.Height - 1); // the others stand on the line
            _tabs[_documents[i]].Arrange(new Rect(shown ? x : -10000, 0, WidthOf(i), height));
            _tabs[_documents[i]].Clip = shown && !whole ? new RectangleGeometry(new Rect(0, 0, width - x, height)) : null;
            if (!shown) continue;
            x += WidthOf(i);
            if (whole || i == _first) _count++;
            if (!whole) Cut = _documents[i];
        }
        _left.Arrange(new Rect(all ? -10000 : finalSize.Width - arrows, 0, _left.DesiredSize.Width, finalSize.Height));
        _right.Arrange(new Rect(all ? -10000 : finalSize.Width - _right.DesiredSize.Width, 0, _right.DesiredSize.Width, finalSize.Height));
        _left.IsEnabled = _first > 0;
        _right.IsEnabled = _first + _count < n;
        return finalSize;
    }
}
