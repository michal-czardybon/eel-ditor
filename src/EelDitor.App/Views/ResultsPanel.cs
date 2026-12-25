using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Search;

namespace EelDitor.App.Views;

/// <summary>A row in the results table: either a file header or a hit.</summary>
public sealed class ResultRow
{
    public string? FileHeader { get; init; }
    public int Count { get; set; }
    public SearchHit? Hit { get; init; }
}

public sealed class ResultSet
{
    public required string Title { get; init; }
    /// <summary>The hits of a file are added at once, as one change of the list (one by one, 200 000 took seconds).</summary>
    public AvaloniaList<ResultRow> Rows { get; } = [];
    public int HitCount { get; set; }

    /// <summary>The document the search was started in: the way back after going through the results.</summary>
    public EditorDocument? Origin { get; init; }

    /// <summary>The header row of each file, by its path or document: a search still running adds to its own set only.</summary>
    internal Dictionary<object, ResultRow> Headers { get; } = [];

    /// <summary>
    /// The documents' texts as they were searched, by version: a result is found again after edits by moving its place
    /// through the changes made since, when it is chosen. Nothing is done while typing (10 000 anchors would be).
    /// </summary>
    internal System.Runtime.CompilerServices.ConditionalWeakTable<AvaloniaEdit.Document.TextDocument, AvaloniaEdit.Document.ITextSourceVersion> Versions { get; } = [];

    /// <summary>What the search said when it ended (its time, files searched); null while it runs.</summary>
    public string? Summary { get; set; }

    public override string ToString() => Title;
}

/// <summary>
/// Results table shown at the bottom of the window for "Find all" and "Find in files".
/// A flat virtualized list (file header rows + hit rows) stays fast with tens of thousands of hits.
/// </summary>
public sealed class ResultsPanel : DockPanel
{
    private readonly ListBox _list = new();
    private readonly ComboBox _history = new() { MinWidth = 280, FontSize = 12 };
    private readonly TextBlock _summary = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0), FontSize = 12 };
    private readonly ObservableCollection<ResultSet> _sets = [];

    public ResultsPanel()
    {
        var close = new Button { Content = Glyph.Of("GlyphClose"), Padding = new Thickness(8, 0), Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Stretch };
        close.Click += (_, _) => CloseRequested?.Invoke();
        var clear = new Button { Content = Loc.T("Results.Clear"), Padding = new Thickness(8, 0), FontSize = 12, Background = Brushes.Transparent };
        ToolTip.SetTip(clear, Loc.T("Results.ClearTip"));
        clear.Click += (_, _) => Clear();
        _history.ItemsSource = _sets;
        _history.SelectionChanged += (_, _) =>
        {
            if (_history.SelectedItem is ResultSet s) { _list.ItemsSource = s.Rows; UpdateSummary(s); }
        };

        var header = new DockPanel { Height = 26 }.Res(BackgroundProperty, "ChromeBrush");
        DockPanel.SetDock(close, Dock.Right);
        header.Children.Add(close);
        DockPanel.SetDock(clear, Dock.Right);
        header.Children.Add(clear);
        header.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { new TextBlock { Text = Loc.T("Results.Title"), FontWeight = FontWeight.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) }, _history, _summary },
        });
        DockPanel.SetDock(header, Dock.Top);
        Children.Add(header);

        _list.Background = Brushes.Transparent;
        _list.Focusable = true; // only its rows were: a click beside them left the keyboard elsewhere
        // A container that the list takes back while it scrolls is given no row (null): Avalonia builds the template for it
        // too. That threw during layout (F4 through thousands of hits), and a frame left half done drew the window as garbage.
        _list.ItemTemplate = new FuncDataTemplate<ResultRow?>((row, _) => row is null ? new TextBlock() : BuildRow(row), supportsRecycling: false);
        _list.DoubleTapped += (_, _) => Navigate();
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Navigate(); e.Handled = true; } };
        Children.Add(_list);
        // A click on the header brings the keyboard here too (Escape, the zoom keys).
        header.PointerPressed += (_, _) => _list.Focus();
        _list.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!Shortcuts.HasCommand(e.KeyModifiers) || e.Delta.Y == 0) return;
            ZoomRequested?.Invoke(e.Delta.Y > 0 ? 1 : -1);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// <summary>The editor's font and size: one setting for the text and its search results.</summary>
    public void SetFont(FontFamily family, double size) => (_list.FontFamily, _list.FontSize) = (family, size);

    /// <summary>Ctrl+wheel over the results: a step larger or smaller, for the editor too.</summary>
    public event Action<int>? ZoomRequested;

    /// <summary>All searches were cleared while one was still running.</summary>
    public event Action? ClearedWhileSearching;

    /// <summary>
    /// Forgets the results of every search. It took away only the one shown and put the one before in its place, which
    /// looked like clearing piece by piece.
    /// </summary>
    internal void Clear()
    {
        bool running = _sets.Any(s => s.Summary is null);
        _sets.Clear();
        _history.SelectedIndex = -1;
        _list.ItemsSource = null;
        _summary.Text = "";
        if (running) ClearedWhileSearching?.Invoke();
    }

    public event Action<SearchHit>? HitActivated;
    public event Action? CloseRequested;

    public ResultSet? Current => _history.SelectedItem as ResultSet;

    internal string SummaryText => _summary.Text ?? "";

    /// <summary>A file with results was opened: its results follow the text from here.</summary>
    internal void NoteOpened(string path, AvaloniaEdit.Document.TextDocument document)
    {
        foreach (var set in _sets)
            if (set.Headers.Keys.Any(k => k is string p && EelDitor.Core.Files.FolderFiles.PathComparer.Equals(p, path)))
                set.Versions.AddOrUpdate(document, document.Version);
    }

    public ResultSet Begin(string title, EditorDocument? origin = null)
    {
        var set = new ResultSet { Title = title, Origin = origin };
        _sets.Add(set);
        while (_sets.Count > 15) _sets.RemoveAt(0);
        _history.SelectedItem = set;
        _list.ItemsSource = set.Rows;
        UpdateSummary(set);
        return set;
    }

    public void AddHits(ResultSet set, IReadOnlyList<SearchHit> hits)
    {
        foreach (var group in hits.GroupBy(h => h.FilePath ?? h.DocumentKey ?? ""))
        {
            object key = group.Key;
            if (!set.Headers.TryGetValue(key, out var header))
            {
                // Untitled documents by their names (they were all under one header, the name of the class).
                header = new ResultRow { FileHeader = key is EditorDocument d ? d.FileName : key.ToString(), Count = group.Count() };
                set.Headers[key] = header;
                set.Rows.Add(header);
                set.Rows.AddRange(group.Select(h => new ResultRow { Hit = h }).ToList());
                set.HitCount += header.Count;
                continue;
            }
            int insertAt = set.Rows.IndexOf(header) + 1 + header.Count;
            foreach (var h in group)
            {
                set.Rows.Insert(insertAt++, new ResultRow { Hit = h });
                header.Count++;
                set.HitCount++;
            }
            // Refresh header text with the new count.
            int hi = set.Rows.IndexOf(header);
            set.Rows[hi] = new ResultRow { FileHeader = header.FileHeader, Count = header.Count };
            set.Headers[key] = set.Rows[hi];
        }
        UpdateSummary(set);
    }

    public void Finish(ResultSet set, string summary)
    {
        set.Summary = summary;
        UpdateSummary(set);
    }

    /// <summary>The summary of the shown set (another search, ended or still running, does not touch it).</summary>
    private void UpdateSummary(ResultSet set)
    {
        if (!ReferenceEquals(Current, set)) return;
        _summary.Text = set.Summary ?? Loc.T("Results.Summary", set.HitCount, set.Headers.Count);
    }

    /// <summary>Moves the selection to the next/previous hit and activates it (F4 / Shift+F4).</summary>
    public void Step(int direction)
    {
        if (_list.ItemsSource is not IList<ResultRow> rows || rows.Count == 0) return;
        int i = _list.SelectedIndex;
        for (int n = 0; n < rows.Count; n++)
        {
            i = ((i + direction) % rows.Count + rows.Count) % rows.Count;
            if (rows[i].Hit is not null) break;
        }
        _list.SelectedIndex = i;
        _list.ScrollIntoView(i);
        Navigate();
    }

    private void Navigate()
    {
        if (_list.SelectedItem is ResultRow { Hit: { } hit }) HitActivated?.Invoke(hit);
    }

    private static Control BuildRow(ResultRow row)
    {
        if (row.FileHeader is not null)
        {
            return new TextBlock
            {
                Text = $"{row.FileHeader}  ({row.Count})",
                FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 2, 0, 0),
            }.Res(TextBlock.ForegroundProperty, "AccentTextBrush");
        }
        var hit = row.Hit!;
        var tb = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        tb.Inlines!.Add(new Run(hit.IsBytes ? $"{hit.Offset,12:X}h " : $"{hit.Line,7}:{hit.Column,-5} ").Res(TextElement.ForegroundProperty, "DimTextBrush"));
        string text = hit.LineText;
        int s = Math.Clamp(hit.LineMatchStart, 0, text.Length), l = Math.Clamp(hit.LineMatchLength, 0, text.Length - s);
        tb.Inlines.Add(new Run(text[..s].TrimStart()));
        tb.Inlines.Add(new Run(text.Substring(s, l)) { FontWeight = FontWeight.Bold }.Res(TextElement.ForegroundProperty, "AccentTextBrush"));
        tb.Inlines.Add(new Run(text[(s + l)..]));
        return tb;
    }
}
