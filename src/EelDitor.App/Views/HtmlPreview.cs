using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using EelDitor.App.Editor;
using EelDitor.Core.Html;

namespace EelDitor.App.Views;

/// <summary>
/// A read-only preview of HTML drawn by Eel-ditor itself (no browser engine): <see cref="HtmlParser"/> builds the tree
/// and this control turns it into Avalonia text blocks, lists, tables, code blocks and local images. Scripts, styles
/// and remote content are never run or fetched; CSS is ignored except <c>text-align</c>.
/// </summary>
public sealed partial class HtmlPreview : Border
{
    private readonly PreviewViewport _viewport;
    private readonly StackPanel _content;
    private Dictionary<string, Control> _anchors = new(StringComparer.Ordinal);
    private IReadOnlyList<(int Line, Control Control)> _sourceBlocks = [];
    private IReadOnlyList<(int Line, TextBlock Text)> _sourceCode = [];
    private int _page, _requestedSourceLine = 1;

    internal event Action<int>? SourceLineRequested;

    /// <summary>A click on a link that is not an anchor in the page (the address as written).</summary>
    public event Action<string>? LinkActivated;

    /// <summary>The ✕ on the preview's bar was clicked.</summary>
    public event Action? CloseRequested;

    private readonly Button _close;

    public HtmlPreview()
    {
        _content = new StackPanel { Margin = new Thickness(20, 14, 20, 24) };
        _viewport = new PreviewViewport(OffsetForSourceLine, () => _extraOffset, UpdateOverflow) { Child = _content, ClipToBounds = true };
        _viewport.LayoutUpdated += (_, _) => QueueVisibleSections();
        // A bar with the preview's name and ✕ to close it, like the bar of the current file.
        _close = new Button { Content = Glyph.Of("GlyphClose"), Padding = new Thickness(10, 0), Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Stretch };
        ToolTip.SetTip(_close, Services.Loc.T("Preview.Close"));
        _close.Click += (_, _) => CloseRequested?.Invoke();
        var title = new TextBlock { Text = Services.Loc.T("Menu.View.Preview"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };
        title.Res(TextBlock.ForegroundProperty, "DimTextBrush");
        var bar = new DockPanel { Height = 26 };
        DockPanel.SetDock(_close, Dock.Right);
        bar.Children.Add(_close);
        bar.Children.Add(title);
        var barBorder = new Border { Child = bar, BorderThickness = new Thickness(0, 0, 0, 1) };
        barBorder.Res(Border.BackgroundProperty, "PanelBrush").Res(Border.BorderBrushProperty, "BorderSubtleBrush");
        var layout = new DockPanel();
        DockPanel.SetDock(barBorder, Dock.Top);
        layout.Children.Add(barBorder);
        layout.Children.Add(_viewport);
        Child = layout;
    }

    /// <summary>The ✕ that closes the preview (tests).</summary>
    internal Button CloseButton => _close;

    /// <summary>The controls of the rendered page (tests).</summary>
    internal StackPanel Content => _content;

    internal int RequestedSourceLine => _requestedSourceLine;
    internal double ViewportOffset => _viewport.Offset;

    /// <summary>
    /// How much of the page lies below the view when it shows the requested source position (pixels; at least 0).
    /// The source editor adds this much room below its last line, so that the end of the page can be reached.
    /// </summary>
    internal double Overflow { get; private set; }

    /// <summary><see cref="Overflow"/> changed (raised after the layout that changed it).</summary>
    internal event Action? OverflowChanged;

    private double _requestedFraction, _extraOffset;
    private int _sourceLineCount;

    /// <summary>
    /// Shows the page from the given source position: <paramref name="line"/> and how far into it
    /// (<paramref name="fraction"/>, 0–1), then <paramref name="extra"/> pixels further down (the source editor
    /// scrolled into the room below its last line). <paramref name="lineCount"/> is the source's number of lines.
    /// </summary>
    internal void FollowSourceLine(int line, double fraction = 0, double extra = 0, int lineCount = 0)
    {
        fraction = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0;
        extra = double.IsFinite(extra) ? Math.Max(0, extra) : 0;
        if (_requestedSourceLine == line && Math.Abs(_requestedFraction - fraction) < 1e-6
            && Math.Abs(_extraOffset - extra) < 0.01 && (lineCount <= 0 || lineCount == _sourceLineCount)) return;
        _requestedSourceLine = line;
        _requestedFraction = fraction;
        _extraOffset = extra;
        if (lineCount > 0) _sourceLineCount = lineCount;
        _viewport.InvalidateArrange();
        QueueVisibleSections();
    }

    private void UpdateOverflow(double baseOffset)
    {
        double overflow = _viewport.Child is { } child
            ? Math.Max(0, child.DesiredSize.Height - baseOffset - _viewport.Bounds.Height) : 0;
        if (Math.Abs(overflow - Overflow) < 0.5) return;
        Overflow = overflow;
        Dispatcher.UIThread.Post(() => OverflowChanged?.Invoke(), DispatcherPriority.Background);
    }

    /// <summary>Renders <paramref name="html"/>; the scroll position is kept, so a live preview does not jump.</summary>
    public void Show(string html, string? baseDirectory, EditorPalette palette, double fontSize, FontFamily monoFont,
        Func<HtmlElement, int?>? sourceLine = null)
    {
        ShowAsync(HtmlParser.Parse(html), baseDirectory, palette, fontSize, monoFont,
            sourceLine, null, default).GetAwaiter().GetResult();
    }

    internal async Task ShowAsync(HtmlElement doc, string? baseDirectory, EditorPalette palette, double fontSize,
        FontFamily monoFont, Func<HtmlElement, int?>? sourceLine, Func<bool>? isCurrent,
        CancellationToken cancellationToken)
    {
        var renderer = new HtmlRenderer(palette, fontSize, monoFont, baseDirectory, Math.Max(200, Bounds.Width - 60), OnLink)
            { SourceLine = sourceLine };
        var staging = new StackPanel();
        await renderer.RenderAsync(doc.Find("body") ?? doc, staging, isCurrent is not null, cancellationToken);
        if (isCurrent?.Invoke() == false) return;

        ResetSections();
        _page++;
        Background = palette.ReadOnlyBackground;
        var controls = staging.Children.ToArray();
        staging.Children.Clear();
        _content.Children.Clear();
        _content.Children.AddRange(controls);
        _anchors = renderer.Anchors;
        _sourceBlocks = renderer.SourceBlocks;
        _sourceCode = renderer.SourceCode;
        _viewport.InvalidateArrange();
    }

    /// <summary>A line of dim text instead of a page (no preview for this file).</summary>
    public void ShowMessage(string message, EditorPalette palette)
    {
        ResetSections();
        _page++;
        Background = palette.ReadOnlyBackground;
        _content.Children.Clear();
        _anchors.Clear();
        _sourceBlocks = [];
        _sourceCode = [];
        _viewport.InvalidateArrange();
        _content.Children.Add(new TextBlock { Text = message, Foreground = palette.Dim, TextWrapping = TextWrapping.Wrap, FontStyle = FontStyle.Italic });
    }

    /// <summary>
    /// The page's offset for the requested source position, without the extra offset below the source's end.
    /// A fenced code line has its own row. Otherwise the position lies between the start of the block it is in and
    /// the start of the next one (or the end of what is mounted), and the offset is taken in the same proportion:
    /// a block taller than the view (a diagram, a picture) moves along with its source lines instead of standing
    /// still at its top until the next block, which left its lower part out of reach.
    /// </summary>
    private double OffsetForSourceLine() => OffsetForSourceLine(_requestedSourceLine, _requestedFraction, _sourceLineCount);

    private double OffsetForSourceLine(int sourceLine, double fraction, int lineCount)
    {
        // Find a block in the mounted fragment, independently of the total document height.
        if (sourceLine < 1 || sourceLine == 1 && fraction <= 0) return 0;
        foreach (var (line, text) in _sourceCode)
        {
            int row = sourceLine - line;
            var rows = text.TextLayout.TextLines;
            if (row < 0 || row >= rows.Count
                || text.TranslatePoint(default, _content) is not { } position) continue;
            return Math.Max(0, position.Y + _content.Margin.Top + rows.Take(row).Sum(line => line.Height)
                + fraction * rows[row].Height);
        }
        int bestLine = 0;
        double bestOffset = 0;
        foreach (var (line, control) in _sourceBlocks)
        {
            if (line > sourceLine || line < bestLine
                || control.TranslatePoint(default, _content) is not { } position) continue;
            bestOffset = line == bestLine ? Math.Min(bestOffset, position.Y) : position.Y;
            bestLine = line;
        }
        if (bestLine == 0) return 0;
        int nextLine = int.MaxValue;
        double nextOffset = 0;
        foreach (var (line, control) in _sourceBlocks)
        {
            if (line <= bestLine || line > nextLine || control.TranslatePoint(default, _content) is not { } position) continue;
            nextOffset = line == nextLine ? Math.Min(nextOffset, position.Y) : position.Y;
            nextLine = line;
        }
        if (nextLine == int.MaxValue)
        {
            nextLine = LineAfterMountedContent(sourceLine, lineCount);
            nextOffset = _content.Bounds.Height;
        }
        double wanted = sourceLine + fraction;
        if (nextLine > bestLine && nextOffset > bestOffset && wanted > bestLine)
            bestOffset += (nextOffset - bestOffset) * Math.Min(1, (wanted - bestLine) / (nextLine - bestLine));
        return Math.Max(0, bestOffset + _content.Margin.Top);
    }

    /// <summary>The first source line after what the page has mounted: the next section's, or the line after the source.</summary>
    private int LineAfterMountedContent(int sourceLine, int lineCount)
    {
        if (_mounted.Count > 0 && _sections.IndexOf(_mounted[^1]) is int last and >= 0 && last + 1 < _sections.Count)
            return _sections[last + 1].Section.FirstLine;
        return Math.Max(lineCount, sourceLine) + 1;
    }

    /// <summary>
    /// <see cref="Overflow"/> as it would be with the page shown from the given source position (the editor's end),
    /// whatever it shows now; null when that part of the page is not mounted (a long page in sections, far from it).
    /// </summary>
    internal double? OverflowAt(int line, double fraction, int lineCount)
    {
        if (_sections.Count > 0
            && (_mounted.Count == 0 || _mounted[^1] != _sections[^1] || _mounted[0].Section.FirstLine > line))
            return null;
        return Math.Max(0, _content.DesiredSize.Height - OffsetForSourceLine(line, Math.Clamp(fraction, 0, 1), lineCount)
            - _viewport.Bounds.Height);
    }

    private sealed class PreviewViewport(Func<double> offset, Func<double> extra, Action<double> arranged) : Decorator
    {
        private readonly TranslateTransform _translation = new();
        public double Offset => -_translation.Y;

        protected override Size MeasureOverride(Size available)
        {
            if (Child is not { } child) return default;
            child.Measure(new Size(available.Width, double.PositiveInfinity));
            return new Size(child.DesiredSize.Width, Math.Min(available.Height, child.DesiredSize.Height));
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            if (Child is not { } child) return finalSize;
            child.RenderTransformOrigin = RelativePoint.TopLeft;
            child.RenderTransform = _translation;
            child.Arrange(new Rect(0, 0, finalSize.Width, child.DesiredSize.Height));
            double start = offset();
            _translation.Y = -(start + extra());
            arranged(start);
            return finalSize;
        }
    }

    private void OnLink(string url)
    {
        if (url.StartsWith('#'))
        {
            string id = Uri.UnescapeDataString(url[1..]);
            var line = SourceLineOfSectionAnchor(id);
            if (line is null && _anchors.TryGetValue(id, out var target))
                line = _sourceBlocks.FirstOrDefault(block => block.Control == target).Line;
            if (line is > 0) SourceLineRequested?.Invoke(line.Value);
            return;
        }
        LinkActivated?.Invoke(url);
    }
}

/// <summary>Turns a parsed HTML tree into controls. One instance per rendering.</summary>
internal sealed class HtmlRenderer
{
    internal readonly EditorPalette Palette;
    internal readonly double FontSize;
    internal readonly FontFamily MonoFont;
    internal readonly string? BaseDirectory;
    internal readonly double MaxImageWidth;
    internal readonly Action<string> OpenLink;

    public HtmlRenderer(EditorPalette palette, double fontSize, FontFamily mono, string? baseDirectory, double maxImageWidth, Action<string> openLink)
    {
        Palette = palette;
        FontSize = fontSize;
        MonoFont = mono;
        BaseDirectory = baseDirectory;
        MaxImageWidth = maxImageWidth;
        OpenLink = openLink;
    }


    /// <summary>Elements whose id/name can be the target of "#…" links, and the control drawn for them.</summary>
    public Dictionary<string, Control> Anchors { get; } = new(StringComparer.Ordinal);
    public Func<HtmlElement, int?>? SourceLine { get; init; }
    public int FixedTableColumns { get; init; }
    public List<(int Line, Control Control)> SourceBlocks { get; } = [];
    public List<(int Line, TextBlock Text)> SourceCode { get; } = [];

    private void RecordSource(HtmlElement element, Control control)
    {
        if (SourceLine?.Invoke(element) is int line) SourceBlocks.Add((line, control));
    }

    private static readonly HashSet<string> Skipped = new(StringComparer.Ordinal)
        { "head", "script", "style", "title", "template", "meta", "link", "base", "colgroup", "col", "param", "source", "track", "datalist" };

    private static readonly HashSet<string> Blocks = new(StringComparer.Ordinal)
    {
        "address", "article", "aside", "blockquote", "body", "center", "details", "dialog", "dd", "div", "dl", "dt", "fieldset",
        "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6", "header", "hgroup", "hr", "html", "li",
        "main", "menu", "nav", "noscript", "ol", "p", "pre", "section", "summary", "table", "ul", "legend", "caption",
        "tbody", "thead", "tfoot", "tr", "td", "th", "textarea", "iframe", "video", "audio", "canvas", "svg", "object", "#document",
    };

    private static readonly double[] HeadingScale = [2.0, 1.5, 1.25, 1.1, 1.0, 0.9];

    /// <summary>Inline formatting in effect.</summary>
    private readonly record struct Style(
        bool Bold = false, bool Italic = false, bool Underline = false, bool Strike = false, bool Mono = false,
        bool Mark = false, int Script = 0, double Scale = 1, string? Link = null, bool Dim = false);

    // Not new Style(): the parameterless struct constructor zeroes Scale.
    private Stopwatch? _slice;
    private CancellationToken _cancellationToken;

    public ValueTask RenderAsync(HtmlElement root, Panel target, bool incremental, CancellationToken cancellationToken)
    {
        _slice = incremental ? Stopwatch.StartNew() : null;
        _cancellationToken = cancellationToken;
        return RenderBlocks(root, target, new Style(Scale: 1), 0, ParagraphMargin);
    }

    private async ValueTask YieldIfNeeded()
    {
        if (_slice is null || _slice.ElapsedMilliseconds < 8) return;
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        _cancellationToken.ThrowIfCancellationRequested();
        _slice.Restart();
    }

    private Thickness ParagraphMargin => new(0, 0, 0, FontSize * 0.7);

    private Thickness TightMargin => new(0, 0, 0, 2);

    // ------------------------------------------------------------------ blocks

    /// <summary>The children of a block element: runs of inline content become paragraphs, block children are drawn in order.</summary>
    private async ValueTask RenderBlocks(HtmlElement element, Panel target, Style style, int depth, Thickness paragraphMargin, TextAlignment align = TextAlignment.Left)
    {
        Paragraph? paragraph = null;
        Paragraph Current()
        {
            if (paragraph is null)
            {
                paragraph = new Paragraph(this, align) { Margin = paragraphMargin };
            }
            return paragraph;
        }
        void Flush()
        {
            paragraph?.AddTo(target);
            paragraph = null;
        }

        async ValueTask Inline(HtmlElement e, Style s)
        {
            await YieldIfNeeded();
            if (Skipped.Contains(e.Name)) return;
            if (Blocks.Contains(e.Name)) { Flush(); await RenderBlock(e, target, s, depth); return; }
            var p = Current();
            p.Anchor(e, Anchors);
            switch (e.Name)
            {
                case "br": p.AddBreak(s); return;
                case "wbr": return;
                case "img":
                    // A picture that cannot be shown is its description, text of the paragraph: a control for each made
                    // a line of 20 000 missing pictures take a quarter of a minute to lay out.
                    if (await Image(e) is { } image) p.AddControl(image);
                    else p.AddText(ImageDescription(e), s with { Italic = true, Dim = true });
                    return;
                case "input": p.AddText(InputText(e), s); return;
                case "select": p.AddText("[" + (e.Elements.FirstOrDefault(o => o.Name == "option")?.InnerText.Trim() ?? "") + " ▾]", s); return;
                case "button": p.AddText("[", s); break;
                case "q": p.AddText("„", s); break;
            }
            var inner = InlineStyle(e, s);
            foreach (var child in e.Children)
            {
                if (child is HtmlText t) Current().AddText(t.Text, inner);
                else if (child is HtmlElement ce) await Inline(ce, inner);
            }
            if (e.Name == "q") Current().AddText("”", s);
            if (e.Name == "button") Current().AddText("]", s);
        }

        foreach (var child in element.Children)
        {
            if (child is HtmlText t)
            {
                if (paragraph is null && string.IsNullOrWhiteSpace(t.Text)) continue;
                Current().AddText(t.Text, style);
            }
            else if (child is HtmlElement e) await Inline(e, style);
        }
        Flush();
    }

    private async ValueTask RenderBlock(HtmlElement e, Panel target, Style s, int depth)
    {
        Control? drawn = null;
        int before = target.Children.Count;
        var align = Alignment(e);
        switch (e.Name)
        {
            case "p":
                // What a diagram could not draw is said under it, dimmed.
                await RenderBlocks(e, target, e.Attr("class") == "diagram-problem" ? s with { Dim = true, Italic = true } : s, depth, ParagraphMargin, align);
                break;
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
            {
                int level = e.Name[1] - '1';
                var hs = s with { Bold = true, Scale = s.Scale * HeadingScale[level] };
                var panel = new StackPanel { Margin = new Thickness(0, level <= 1 ? FontSize * 0.8 : FontSize * 0.5, 0, FontSize * 0.4) };
                await RenderBlocks(e, panel, hs, depth, new Thickness(0), align);
                if (level <= 1) panel.Children.Add(new Border { Height = 1, Background = Palette.Dim, Opacity = 0.4, Margin = new Thickness(0, 4, 0, 0) });
                target.Children.Add(drawn = panel);
                break;
            }
            case "ul" or "ol" or "menu":
                target.Children.Add(drawn = await List(e, s, depth));
                break;
            case "li":
                target.Children.Add(drawn = await ListRows([e], ordered: false, start: 1, s, depth));
                break;
            case "dl":
                await RenderBlocks(e, target, s, depth, TightMargin);
                break;
            case "dt":
                await RenderBlocks(e, target, s with { Bold = true }, depth, TightMargin, align);
                break;
            case "dd":
            {
                var panel = new StackPanel { Margin = new Thickness(FontSize * 2, 0, 0, FontSize * 0.4) };
                await RenderBlocks(e, panel, s, depth, TightMargin, align);
                target.Children.Add(drawn = panel);
                break;
            }
            case "blockquote":
            {
                var inner = new StackPanel();
                await RenderBlocks(e, inner, s with { Dim = true }, depth, ParagraphMargin, align);
                target.Children.Add(drawn = new Border
                {
                    BorderBrush = Palette.Dim, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 2, 0, 2),
                    Margin = new Thickness(0, 0, 0, FontSize * 0.7), Child = inner,
                });
                break;
            }
            case "pre" or "textarea" or "xmp":
                target.Children.Add(drawn = CodeBlock(e));
                break;
            case "hr":
                target.Children.Add(drawn = new Border { Height = 1, Background = Palette.Dim, Opacity = 0.6, Margin = new Thickness(0, FontSize * 0.6) });
                break;
            case "table":
                target.Children.Add(drawn = await Table(e, s, depth));
                break;
            case "tr" or "td" or "th" or "tbody" or "thead" or "tfoot" or "caption":
                await RenderBlocks(e, target, s, depth, TightMargin, align); // table parts outside a table
                break;
            case "summary" or "legend":
                await RenderBlocks(e, target, s with { Bold = true }, depth, TightMargin, align);
                break;
            case "svg" when DiagramView.IsDiagram(e):
                // A diagram of a ```mermaid block, written by the editor itself.
                target.Children.Add(drawn = new DiagramView(e, Palette) { HorizontalAlignment = HorizontalAlignment.Left, Margin = TightMargin });
                break;
            case "iframe" or "video" or "audio" or "canvas" or "svg" or "object":
            {
                string what = e.Attr("title") ?? e.Attr("src") ?? e.Attr("data") ?? "";
                target.Children.Add(drawn = new TextBlock
                {
                    Text = $"[{e.Name}{(what.Length > 0 ? ": " + what : "")}]", Foreground = Palette.Dim, FontStyle = FontStyle.Italic,
                    FontSize = FontSize, Margin = TightMargin, TextWrapping = TextWrapping.Wrap,
                });
                break;
            }
            default: // div, section, article, body, …
                await RenderBlocks(e, target, s, depth, e.Name is "figcaption" ? TightMargin : ParagraphMargin, align);
                break;
        }
        drawn ??= target.Children.Count > before ? target.Children[before] : null;
        if (drawn is not null)
        {
            RecordSource(e, drawn);
            foreach (var key in new[] { e.Attr("id"), e.Attr("name") })
                if (!string.IsNullOrEmpty(key)) Anchors.TryAdd(key, drawn);
        }
    }

    private static TextAlignment Alignment(HtmlElement e)
    {
        string? a = e.Attr("align");
        if (a is null && e.Attr("style") is { } css && css.IndexOf("text-align", StringComparison.OrdinalIgnoreCase) is int k and >= 0)
            a = css[(k + 10)..].TrimStart(' ', ':').Split(';')[0].Trim();
        if (e.Name == "center") a = "center";
        return a?.ToLowerInvariant() switch { "center" => TextAlignment.Center, "right" => TextAlignment.Right, "justify" => TextAlignment.Justify, _ => TextAlignment.Left };
    }

    private async ValueTask<Control> List(HtmlElement list, Style s, int depth)
    {
        bool ordered = list.Name == "ol";
        int start = int.TryParse(list.Attr("start"), out int st) ? st : 1;
        var items = list.Elements.Where(c => !Skipped.Contains(c.Name)).ToList();
        return await ListRows(items, ordered, start, s, depth, continued: list.Attr(PreviewSection.ContinuedList) is not null);
    }

    private async ValueTask<Grid> ListRows(IReadOnlyList<HtmlElement> items, bool ordered, int start, Style s, int depth, bool continued = false)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(FontSize * 0.4, 0, 0, depth == 0 && !continued ? FontSize * 0.7 : 0) };
        int n = start;
        string bullet = (depth % 3) switch { 0 => "•", 1 => "◦", _ => "▪" };
        foreach (var item in items)
        {
            await YieldIfNeeded();
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            int row = grid.RowDefinitions.Count - 1;
            var content = new StackPanel();
            if (item.Name == "li")
            {
                string marker = ordered ? n++ + "." : bullet;
                var markerBlock = new TextBlock
                {
                    Text = marker, FontSize = FontSize, Foreground = Palette.Dim, Margin = new Thickness(0, 0, 8, 0),
                    MinWidth = ordered ? FontSize * 1.6 : FontSize * 0.9, TextAlignment = ordered ? TextAlignment.Right : TextAlignment.Left,
                };
                bool task = item.Attr("class")?.Contains("task", StringComparison.Ordinal) == true
                    || item.Elements.FirstOrDefault() is { Name: "input" } box && box.Attr("type")?.Equals("checkbox", StringComparison.OrdinalIgnoreCase) == true;
                if (!task) grid.Children.Add(markerBlock);
                Grid.SetRow(markerBlock, row);
                await RenderBlocks(item, content, s, depth + 1, TightMargin, Alignment(item));
                foreach (var key in new[] { item.Attr("id"), item.Attr("name") })
                    if (!string.IsNullOrEmpty(key)) Anchors.TryAdd(key, content);
            }
            else await RenderBlock(item, content, s, depth + 1);
            Grid.SetRow(content, row);
            Grid.SetColumn(content, 1);
            grid.Children.Add(content);
            RecordSource(item, content);
        }
        return grid;
    }

    private async ValueTask<Control> Table(HtmlElement table, Style s, int depth)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 0, 0, FontSize * 0.7) };
        if (table.Elements.FirstOrDefault(e => e.Name == "caption") is { } caption)
            await RenderBlocks(caption, panel, s with { Bold = true }, depth, TightMargin);

        var rows = new List<HtmlElement>();
        void Collect(HtmlElement e)
        {
            foreach (var c in e.Elements)
                if (c.Name == "tr") rows.Add(c);
                else if (c.Name is "thead" or "tbody" or "tfoot") Collect(c);
        }
        Collect(table);

        var grid = new Grid();
        var taken = new HashSet<(int, int)>();
        int columns = 0, totalRows = rows.Count, hiddenColumns = 0;
        for (int r = 0; r < rows.Count; r++)
        {
            await YieldIfNeeded();
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            int col = 0;
            bool firstCell = true;
            foreach (var cell in rows[r].Elements.Where(c => c.Name is "td" or "th"))
            {
                await YieldIfNeeded();
                while (taken.Contains((r, col))) col++;
                if (col >= MaxTableColumns)
                {
                    hiddenColumns = Math.Max(hiddenColumns, rows[r].Elements.Count(c => c.Name is "td" or "th") - MaxTableColumns);
                    break;
                }
                int colSpan = Math.Clamp(int.TryParse(cell.Attr("colspan"), out int cs) ? cs : 1, 1, 100);
                int rowSpan = Math.Clamp(int.TryParse(cell.Attr("rowspan"), out int rs) ? rs : 1, 1, 1000);
                totalRows = Math.Max(totalRows, r + rowSpan);
                for (int dr = 1; dr < rowSpan; dr++)
                    for (int dc = 0; dc < colSpan; dc++) taken.Add((r + dr, col + dc));
                bool header = cell.Name == "th" || cell.Parent?.Parent?.Name == "thead";
                var content = new StackPanel { MaxWidth = 480 };
                await RenderBlocks(cell, content, header ? s with { Bold = true } : s, depth + 1, TightMargin, Alignment(cell));
                var border = new Border
                {
                    BorderBrush = Palette.Dim, BorderThickness = new Thickness(0, 0, 1, 1), Padding = new Thickness(8, 4),
                    Background = header ? Palette.CodeBackground : null, Child = content,
                };
                Grid.SetRow(border, r);
                Grid.SetColumn(border, col);
                Grid.SetRowSpan(border, rowSpan);
                Grid.SetColumnSpan(border, colSpan);
                grid.Children.Add(border);
                if (firstCell) RecordSource(rows[r], border);
                firstCell = false;
                col += colSpan;
                columns = Math.Max(columns, col);
            }
        }
        double fixedWidth = Math.Clamp(FontSize * 38 / Math.Max(1, FixedTableColumns), 105, 290);
        for (int c = 0; c < columns; c++)
            grid.ColumnDefinitions.Add(new ColumnDefinition(FixedTableColumns > 0 ? new GridLength(fixedWidth) : GridLength.Auto));
        while (grid.RowDefinitions.Count < totalRows) grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        panel.Children.Add(new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            Content = new Border { BorderBrush = Palette.Dim, BorderThickness = new Thickness(1, 1, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, Child = grid },
        });
        if (hiddenColumns > 0)
            panel.Children.Add(new TextBlock
            {
                Text = Services.Loc.T("Preview.ColumnsCut", hiddenColumns.ToString("N0")), Foreground = Palette.Dim,
                FontStyle = FontStyle.Italic, FontSize = FontSize * 0.9, Margin = new Thickness(0, 2, 0, 0),
            });
        return panel;
    }

    private Control CodeBlock(HtmlElement element)
    {
        string text = element.InnerText.Replace("\r\n", "\n");
        bool markdown = element.Attr("data-source-line") is not null && element.Name == "pre";
        if (!markdown && text.StartsWith('\n')) text = text[1..];
        // Markdown emits one terminator per source line, including blank lines inside a fence.
        if (markdown && text.EndsWith('\n')) text = text[..^1];
        else if (!markdown) text = text.TrimEnd('\r', '\n');
        text = CutLongLines(text);
        var block = new SelectableTextBlock { Text = text, FontFamily = MonoFont, FontSize = FontSize,
            Foreground = Palette.Foreground, TextWrapping = TextWrapping.NoWrap };
        if (markdown && SourceLine?.Invoke(element) is int source) SourceCode.Add((source + 1, block));
        return new Border
        {
            Background = Palette.CodeBackground, CornerRadius = new CornerRadius(3), Padding = new Thickness(10, 8),
            Margin = new Thickness(0, 0, 0, FontSize * 0.7),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = block,
            },
        };
    }

    /// <summary>Lines of code longer than <see cref="LongLines.ShownLength"/>: their beginning and the mark, as in the editor.</summary>
    private static string CutLongLines(string text)
    {
        if (text.Length <= LongLines.ShownLength) return text;
        var lines = text.Split('\n');
        if (lines.All(l => l.Length <= LongLines.ShownLength)) return text;
        for (int i = 0; i < lines.Length; i++)
            if (lines[i].Length > LongLines.ShownLength)
                lines[i] = lines[i][..LongLines.ShownLength] + " " + Services.Loc.T("Editor.LineCut", (lines[i].Length - LongLines.ShownLength).ToString("N0"));
        return string.Join('\n', lines);
    }

    /// <summary>
    /// The columns of a table that are drawn; a note under it counts the rest. A table of 3 000 columns (66 000 cells)
    /// took the preview half a minute.
    /// </summary>
    internal const int MaxTableColumns = 200;

    // ------------------------------------------------------------------ inline

    private static Style InlineStyle(HtmlElement e, Style s) => e.Name switch
    {
        "b" or "strong" => s with { Bold = true },
        "i" or "em" or "cite" or "var" or "dfn" or "address" => s with { Italic = true },
        "u" or "ins" => s with { Underline = true },
        "s" or "strike" or "del" => s with { Strike = true },
        "code" or "kbd" or "samp" or "tt" => s with { Mono = true },
        "mark" => s with { Mark = true },
        "sub" => s with { Script = -1 },
        "sup" => s with { Script = 1 },
        "small" => s with { Scale = s.Scale * 0.85 },
        "big" => s with { Scale = s.Scale * 1.2 },
        "a" when e.Attr("href") is { Length: > 0 } href && !href.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) => s with { Link = href.Trim() },
        _ => s,
    };

    private static string InputText(HtmlElement e)
    {
        string type = e.Attr("type")?.ToLowerInvariant() ?? "text";
        bool on = e.Attributes.ContainsKey("checked");
        return type switch
        {
            "checkbox" => on ? "☑ " : "☐ ",
            "radio" => on ? "◉ " : "○ ",
            "hidden" => "",
            "submit" or "button" or "reset" => "[" + (e.Attr("value") ?? type) + "]",
            _ => "[" + (e.Attr("value") ?? e.Attr("placeholder") ?? "") + "____]",
        };
    }

    private static string ImageDescription(HtmlElement e) =>
        "[" + (e.Attr("alt") is { Length: > 0 } alt ? alt : Path.GetFileName(e.Attr("src") ?? "")) + "]";

    /// <summary>The picture, or null when it cannot be shown.</summary>
    private async ValueTask<Control?> Image(HtmlElement e)
    {
        string src = e.Attr("src") ?? "";
        string alt = e.Attr("alt") ?? "";
        Bitmap? Load() => DataImage(src) ?? (src.Length > 0 ? ImageCache.Load(BaseDirectory, src) : null);
        Bitmap? bitmap = _slice is null ? Load() : await Task.Run(Load, _cancellationToken);
        _cancellationToken.ThrowIfCancellationRequested();
        if (bitmap is null) return null;
        var image = new Image { Source = bitmap, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, MaxWidth = MaxImageWidth };
        if (double.TryParse(e.Attr("width")?.Replace("px", ""), out double w) && w > 0) image.Width = Math.Min(w, MaxImageWidth);
        if (double.TryParse(e.Attr("height")?.Replace("px", ""), out double h) && h > 0) image.Height = h;
        if (alt.Length > 0) ToolTip.SetTip(image, alt);
        return image;
    }

    /// <summary>A <c>data:image/…;base64,</c> source (decoded locally, nothing is fetched).</summary>
    private static Bitmap? DataImage(string src)
    {
        if (!src.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase)) return null;
        int comma = src.IndexOf(',');
        if (comma < 0 || !src.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
        try { return ImageCache.Decode(Convert.FromBase64String(src[(comma + 1)..])); }
        catch (FormatException) { return null; }
    }

    /// <summary>One paragraph: text runs with their styles, line breaks and inline images; links are clickable.</summary>
    private sealed class Paragraph
    {
        private readonly HtmlRenderer _r;
        private readonly SelectableTextBlock _block;
        private readonly List<(int Start, int End, string Url)> _links = [];
        private int _length;
        private bool _lastSpace = true;

        /// <summary>
        /// Characters past <see cref="LongLines.ShownLength"/>: not drawn, only counted for the mark at the end, as in the
        /// editor. A paragraph of one link of 200 000 characters kept the preview busy for minutes.
        /// </summary>
        private int _hidden;
        private bool _hasContent;
        private readonly List<string> _anchors = [];

        public Thickness Margin { get => _block.Margin; init => _block.Margin = value; }

        /// <summary>Text positions a line break and an embedded control take in the layout (measured once).</summary>
        private const int BreakLength = 1; // a "\n" in a run (see Append)

        public Paragraph(HtmlRenderer r, TextAlignment align)
        {
            _r = r;
            _block = new SelectableTextBlock
            {
                TextWrapping = TextWrapping.Wrap, FontSize = r.FontSize, Foreground = r.Palette.Foreground, TextAlignment = align,
                Background = Brushes.Transparent, // without a background the block is not hit by clicks on links
                Inlines = [],
            };
            _block.AddHandler(InputElement.PointerReleasedEvent, OnReleased, RoutingStrategies.Bubble, handledEventsToo: true);
            _block.PointerMoved += OnMoved;
        }

        public void Anchor(HtmlElement e, Dictionary<string, Control> anchors)
        {
            foreach (var key in new[] { e.Attr("id"), e.Attr("name") })
                if (!string.IsNullOrEmpty(key) && !anchors.ContainsKey(key)) { anchors[key] = _block; _anchors.Add(key); }
        }

        public void AddText(string text, Style s)
        {
            if (text.Length == 0) return;
            var sb = new System.Text.StringBuilder(text.Length);
            foreach (char c in text)
            {
                if (c is ' ' or '\t' or '\n' or '\r' or '\f')
                {
                    if (!_lastSpace) { sb.Append(' '); _lastSpace = true; }
                }
                else { sb.Append(c); _lastSpace = false; }
            }
            if (sb.Length == 0) return;
            string all = sb.ToString();
            if (_length + all.Length > LongLines.ShownLength)
            {
                int room = Math.Max(0, LongLines.ShownLength - _length);
                _hidden += all.Length - room;
                if (room == 0) return;
                all = all[..room];
            }
            // Symbols and emoji in bold text stay at normal weight (see SymbolText: bold made them white, for good).
            var pieces = s.Bold && Editor.SymbolText.HasSymbol(all) ? Editor.SymbolText.Runs(all).ToList() : [(0, all.Length, false)];
            foreach (var (start, length, symbols) in pieces)
                Append(all.Substring(start, length), symbols ? s with { Bold = false } : s);
            if (s.Link is not null) _links.Add((_length, _length + all.Length, s.Link));
            _length += all.Length;
            if (all.Trim().Length > 0) _hasContent = true;
        }

        public void AddBreak(Style s)
        {
            if (_hidden > 0) { _hidden += BreakLength; return; }
            Append("\n", s);
            _length += BreakLength;
            _lastSpace = true;
            _hasContent = true;
        }

        private Run? _lastRun;
        private Style _lastStyle;
        private readonly System.Text.StringBuilder _lastText = new();

        /// <summary>
        /// Text goes on in the last run when its style is the same, a line break is a "\n" in it: Avalonia finds the
        /// run at a position by walking the inlines from the first, and a paragraph of thousands of them (a table cell
        /// of 20 000 "&lt;br&gt;") took a quarter of a minute to lay out. The run gets its text when it is done.
        /// </summary>
        private void Append(string text, Style s)
        {
            if (_lastRun is not null && _lastStyle == s) { _lastText.Append(text); return; }
            EndRun();
            var run = new Run();
            Apply(run, s);
            _block.Inlines!.Add(run);
            _lastRun = run;
            _lastStyle = s;
            _lastText.Append(text);
        }

        private void EndRun()
        {
            if (_lastRun is null) return;
            _lastRun.Text = _lastText.ToString();
            _lastText.Clear();
            _lastRun = null;
        }

        public void AddControl(Control control)
        {
            if (_hidden > 0) { _hidden++; return; }
            EndRun();
            var container = new InlineUIContainer(control);
            _block.Inlines!.Add(container);
            _length += new InlineCollection { new InlineUIContainer(new Border()) }.Text?.Length ?? 1;
            _lastSpace = false;
            _hasContent = true;
        }

        public void AddTo(Panel target)
        {
            if (_hidden > 0) Append(" " + Services.Loc.T("Editor.LineCut", _hidden.ToString("N0")), _lastStyle with { Dim = true, Italic = true, Link = null });
            EndRun();
            if (!_hasContent)
            {
                foreach (var key in _anchors) _r.Anchors.Remove(key);
                return;
            }
            target.Children.Add(_block);
        }

        private void Apply(Run run, Style s)
        {
            double size = _r.FontSize * s.Scale * (s.Script != 0 ? 0.75 : 1);
            run.FontSize = size;
            if (s.Bold) run.FontWeight = FontWeight.Bold;
            if (s.Italic) run.FontStyle = FontStyle.Italic;
            if (s.Mono)
            {
                run.FontFamily = _r.MonoFont;
                run.Background = _r.Palette.CodeBackground;
            }
            if (s.Mark) run.Background = _r.Palette.Highlight;
            if (s.Script != 0) run.BaselineAlignment = s.Script > 0 ? BaselineAlignment.Superscript : BaselineAlignment.Subscript;
            if (s.Dim) run.Foreground = _r.Palette.Dim;
            var decorations = new TextDecorationCollection();
            if (s.Underline || s.Link is not null) decorations.AddRange(TextDecorations.Underline);
            if (s.Strike) decorations.AddRange(TextDecorations.Strikethrough);
            if (decorations.Count > 0) run.TextDecorations = decorations;
            if (s.Link is not null) run.Foreground = _r.Palette.Accent;
        }

        /// <summary>The link at a point of the block, or null.</summary>
        internal string? LinkAt(Point point)
        {
            // The rectangles of each link's text, not HitTestPoint: after a line break it reports clicks on the text as
            // outside, and its nearest position would also catch clicks past the end of a line.
            if (_links.Count == 0) return null;
            var layout = _block.TextLayout;
            foreach (var (start, end, url) in _links)
                foreach (var rect in layout.HitTestTextRange(start, end - start))
                    if (rect.Inflate(1).Contains(point)) return url;
            return null;
        }

        private void OnReleased(object? sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left || _block.SelectionStart != _block.SelectionEnd) return;
            if (LinkAt(e.GetPosition(_block)) is { } url) _r.OpenLink(url);
        }

        private void OnMoved(object? sender, PointerEventArgs e)
        {
            string? url = LinkAt(e.GetPosition(_block));
            _block.Cursor = url is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(_block, url);
        }
    }
}
