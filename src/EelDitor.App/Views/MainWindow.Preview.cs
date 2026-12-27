using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Html;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

/// <summary>The HTML / Markdown preview alongside the main editor.</summary>
public partial class MainWindow
{
    /// <summary>Longer documents are not previewed (building controls for them would block typing).</summary>
    internal const int PreviewMaxLength = 3_000_000;

    private HtmlPreview? _preview;
    private string? _previewDirectory;
    private bool _previewHasContent;
    private bool _previewFollowPosted;
    private int _previewRenderVersion;

    // Live updates (see SchedulePreview): a flag rather than a queue, since only the newest text matters.
    private bool _previewDirty, _previewPosted;
    private CancellationTokenSource? _previewWork;
    private TextDocument? _previewSource;
    private string? _previewMarkdownSnapshot;
    private DateTime _previewNextAllowed = DateTime.MinValue;
    private DispatcherTimer? _previewWait;

    /// <summary>Shortest pause between two renderings (about a frame).</summary>
    private static readonly TimeSpan PreviewMinInterval = TimeSpan.FromMilliseconds(16);

    private void SetupPreview()
    {
        _windowMinimumWithoutSplit = new Size(MinWidth, MinHeight);
        MainGrid.ColumnDefinitions[0].PropertyChanged += (_, e) =>
        {
            if (SplitVisible && e.Property == ColumnDefinition.WidthProperty) UpdateSplitMinimum();
        };
        _preview = new HtmlPreview { IsVisible = false };
        _preview.LinkActivated += url => OpenLinkAsync(url, _previewDirectory).Watch();
        _preview.SourceLineRequested += line => Editor.SetVerticalOffset(EditorOffsetOfSourceLine(line));
        _preview.PointerWheelChanged += (_, e) =>
        {
            if (e.Handled || e.Delta.Y == 0) return;
            var view = Editor.TextArea.TextView;
            Editor.SetVerticalOffset(view.VerticalOffset - e.Delta.Y * view.DefaultLineHeight * 3);
            e.Handled = true;
        };
        _preview.CloseRequested += () => SetPreviewVisible(false);
        _preview.OverflowChanged += UpdateEditorTail;
        PreviewHost.Child = _preview;
        _previewWait = new DispatcherTimer(DispatcherPriority.Background);
        _previewWait.Tick += (_, _) => { _previewWait.Stop(); PostPreview(); };
        Editor.TextChanged += OnPreviewTextChanged;
        Editor.DocumentChanged += (_, _) => SchedulePreview();
        Editor.TextArea.TextView.ScrollOffsetChanged += PreviewEditorScrolled;
        // A resized editor has another end (and the same offset, so no scroll event): the preview's start and the
        // room below the text are taken again.
        Editor.TextArea.TextView.PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty) PreviewEditorScrolled(null, EventArgs.Empty);
        };
        // A minimized window draws nothing: the preview catches up when the window is shown again.
        PropertyChanged += (_, e) =>
        {
            if (e.Property != WindowStateProperty) return;
            if (WindowState == WindowState.Minimized) _previewWork?.Cancel();
            else SchedulePreview();
        };
        Closed += (_, _) =>
        {
            _previewDirty = false;
            _previewWait.Stop();
            _previewWork?.Cancel();
        };
        if (_settings.PreviewVisible) SetPreviewVisible(true);
    }

    internal bool PreviewVisible => _preview?.IsVisible == true;

    /// <summary>The preview control (tests).</summary>
    internal HtmlPreview? Preview => _preview;

    private void TogglePreview() => SetPreviewVisible(!PreviewVisible);

    private void OnPreviewTextChanged(object? sender, EventArgs e) => SchedulePreview(tryLocalEdit: true);

    private int VisiblePreviewSourceLine() => PreviewSourcePosition().Line;

    /// <summary>
    /// Where the preview starts: the first line in the editor's view and how far into it the view starts (0–1), and,
    /// when the editor is scrolled into the room below its last line (<see cref="TailTextEditor.Tail"/>), how far
    /// into that room: the preview then stays at the place of the text's end and moves on by as many pixels.
    /// </summary>
    private (int Line, double Fraction, double Extra) PreviewSourcePosition()
    {
        var tv = Editor.TextArea.TextView;
        if (tv.Document is null) return (1, 0, 0);
        double offset = tv.VerticalOffset, extra = 0, end = Editor.TextEnd;
        if (Editor.Tail > 0 && offset > end)
        {
            extra = offset - end;
            offset = end;
        }
        var (line, fraction) = SourcePositionAt(offset);
        return (line, fraction, extra);
    }

    /// <summary>The source position of the editor's view when scrolled to <paramref name="offset"/> (see above).</summary>
    private (int Line, double Fraction) SourcePositionAt(double offset)
    {
        var tv = Editor.TextArea.TextView;
        if (tv.Document is null) return (1, 0);
        var line = tv.GetDocumentLineByVisualTop(offset + 0.01);
        if (line is null) return (1, 0);
        // A blank Markdown separator has no HTML of its own. Start at the next block rather than
        // putting the entire preceding paragraph above the first visible text in the editor.
        if (_markdown is { } markdown && ReferenceEquals(markdown.Document, tv.Document)
            && string.IsNullOrWhiteSpace(markdown.Document.GetText(line))
            && markdown.Model.GetLine(line.LineNumber - 1).Kind != MdLineKind.Code)
        {
            for (var next = line.NextLine; next is not null; next = next.NextLine)
                if (!string.IsNullOrWhiteSpace(markdown.Document.GetText(next))) return (next.LineNumber, 0);
        }
        double top = tv.GetVisualTopByDocumentLine(line.LineNumber);
        double bottom = line.LineNumber < tv.Document.LineCount ? tv.GetVisualTopByDocumentLine(line.LineNumber + 1) : tv.DocumentHeight;
        double fraction = bottom > top ? Math.Clamp((offset - top) / (bottom - top), 0, 1) : 0;
        return (line.LineNumber, fraction);
    }

    /// <summary>
    /// Gives the editor room below its last line for the part of the page the preview cannot show otherwise:
    /// the page's overflow with the preview at the place of the text's end (<see cref="HtmlPreview.OverflowAt"/>),
    /// wherever the editor is, so the scrollbar is right as soon as the window or the page changes, not only after
    /// the next scroll. When that part of a long page is not mounted, the room is measured only at the end (or in
    /// it) and kept elsewhere.
    /// </summary>
    private void UpdateEditorTail()
    {
        if (_preview is null || !PreviewVisible || !_previewHasContent || _active is null)
        {
            Editor.Tail = 0;
            return;
        }
        var (line, fraction) = SourcePositionAt(Editor.TextEnd);
        if (_preview.OverflowAt(line, fraction, Editor.Document?.LineCount ?? 0) is { } overflow)
            Editor.Tail = overflow;
        else if (Editor.TextArea.TextView.VerticalOffset >= Editor.TextEnd - 0.5)
            Editor.Tail = _preview.Overflow;
    }

    private double EditorOffsetOfSourceLine(double sourceLine)
    {
        var tv = Editor.TextArea.TextView;
        int line = Math.Clamp((int)sourceLine, 1, Editor.Document.LineCount);
        double top = tv.GetVisualTopByDocumentLine(line);
        double bottom = line < Editor.Document.LineCount ? tv.GetVisualTopByDocumentLine(line + 1) : tv.DocumentHeight;
        return top + (sourceLine - (int)sourceLine) * (bottom - top);
    }

    private void PreviewEditorScrolled(object? sender, EventArgs e)
    {
        if (_previewFollowPosted || !PreviewVisible) return;
        _previewFollowPosted = true;
        // A document switch can raise this event while the text view is replacing its height tree.
        Dispatcher.UIThread.Post(() =>
        {
            _previewFollowPosted = false;
            SyncPreviewFromEditor();
        }, DispatcherPriority.Background);
    }

    private void SyncPreviewFromEditor()
    {
        if (!PreviewVisible || !_previewHasContent || _preview is null) return;
        var (line, fraction, extra) = PreviewSourcePosition();
        _preview.FollowSourceLine(line, fraction, extra, Editor.Document?.LineCount ?? 0);
        UpdateEditorTail();
    }

    private void SetPreviewVisible(bool visible)
    {
        if (_preview is null || visible == PreviewVisible) return;
        SavePreviewSplit();
        if (visible)
        {
            CloseDiff();
            CloseSecondaryPane();
            _preview.IsVisible = true;
            PreviewHost.Child = _preview;
            ApplySplitLayout();
            UpdatePreviewNow();
        }
        else
        {
            _preview.IsVisible = false;
            _previewWork?.Cancel();
            _previewWait?.Stop();
            _previewNextAllowed = DateTime.MinValue;
            _previewHasContent = false;
            Editor.Tail = 0;
            ApplySplitLayout();
        }
        _settings.PreviewVisible = visible;
        RefreshCommandStates();
    }

    /// <summary>
    /// Live preview after every change, without blocking typing or burning a core:
    /// - a change only marks the preview dirty; at most one rendering is pending, and it takes the newest text;
    /// - larger snapshots are parsed on a worker, with control construction yielding to input between batches;
    /// - the pause before the next rendering is twice the time the last one took (at least a frame), so a small file
    ///   follows every keystroke and a large one slows down by itself, never taking more than about a third of a core;
    /// - nothing is rendered while the preview is hidden or the window minimized.
    /// </summary>
    private void SchedulePreview(bool tryLocalEdit = false)
    {
        if (_preview is null || !PreviewVisible) return;
        _previewDirty = true;
        if (!ReferenceEquals(_previewSource, _active?.Document))
        {
            _previewWork?.Cancel();
            _previewWait?.Stop();
            _previewNextAllowed = DateTime.MinValue;
            _previewHasContent = false;
            _previewMarkdownSnapshot = null;
            Editor.Tail = 0; // the room was for the previous document's page
            _preview.ShowMessage(Loc.T("Preview.Loading"), Palette);
        }
        if (_previewWork is not null) return;
        if (tryLocalEdit && _previewSource is { TextLength: <= PreviewMaxLength } source && TryUpdatePreviewLine(_preview, source, source.Text,
                _previewDirectory, Palette, Editor.FontSize, new FontFamily(_settings.FontFamily)))
        {
            _previewDirty = false;
            _previewWait?.Stop();
            return;
        }
        if (_previewPosted || _previewWait?.IsEnabled == true) return;
        var wait = _previewNextAllowed - DateTime.UtcNow;
        if (wait > TimeSpan.Zero)
        {
            _previewWait!.Interval = wait;
            _previewWait.Start();
        }
        else PostPreview();
    }

    private void PostPreview()
    {
        if (_previewPosted) return;
        _previewPosted = true;
        Dispatcher.UIThread.Post(RenderPreviewIfDirty, DispatcherPriority.Background);
    }

    private void RenderPreviewIfDirty()
    {
        _previewPosted = false;
        if (!_previewDirty || !PreviewVisible || WindowState == WindowState.Minimized) return;
        UpdatePreviewNow();
    }

    /// <summary>Whether a document is HTML (by extension or "Display as").</summary>
    internal static bool IsHtml(EditorDocument doc) => doc.SyntaxOverride is { } o
        ? o is "html" or "text.html.basic"
        : IsHtmlPath(doc.SyntaxPath);

    private static bool IsHtmlPath(string? path) =>
        Path.GetExtension(path)?.ToLowerInvariant() is ".html" or ".htm" or ".xhtml";

    /// <summary>The HTML to preview for a document, or null when it is neither HTML nor Markdown.</summary>
    internal static string? PreviewHtml(EditorDocument doc) =>
        IsHtml(doc) ? doc.Document.Text : doc.IsMarkdown ? MarkdownHtml.Body(doc.Document.Text, describeProblem: DescribeDiagramProblem) : null;

    internal void UpdatePreviewNow()
    {
        if (_preview is null || !PreviewVisible || WindowState == WindowState.Minimized) return;
        if (_previewWork is not null) { SchedulePreview(); return; }
        RenderPreviewAsync(_preview).Watch();
    }

    private async Task RenderPreviewAsync(HtmlPreview preview)
    {
        _previewDirty = false;
        int version = ++_previewRenderVersion;
        var palette = Palette;
        var doc = _active;
        var source = doc?.Document;
        if (!ReferenceEquals(source, _previewSource))
        {
            _previewMarkdownSnapshot = null;
            preview.ShowMessage(Loc.T("Preview.Loading"), palette);
        }
        _previewSource = source;
        void Message(string key)
        {
            _previewHasContent = false;
            _previewMarkdownSnapshot = null;
            Editor.Tail = 0;
            preview.ShowMessage(Loc.T(key), palette);
        }
        if (doc is null || source is null) { Message("Preview.NoFile"); return; }
        if (source.TextLength > PreviewMaxLength) { Message("Preview.TooLarge"); return; }
        bool rawHtml = IsHtml(doc);
        bool markdown = doc.IsMarkdown;
        if (!rawHtml && !markdown) { Message("Preview.NotAvailable"); return; }
        string directory = doc.DirectoryPath;
        string snapshot = source.Text;
        bool incremental = snapshot.Length > 4096 || snapshot.Contains("![", StringComparison.Ordinal)
            || snapshot.Contains("<img", StringComparison.OrdinalIgnoreCase);
        double fontSize = Editor.FontSize;
        var monoFont = new FontFamily(_settings.FontFamily);
        if (!rawHtml && TryUpdatePreviewLine(preview, source, snapshot, directory, palette, fontSize, monoFont))
        {
            _previewNextAllowed = DateTime.UtcNow + PreviewMinInterval;
            return;
        }
        var started = DateTime.UtcNow;
        using var work = new CancellationTokenSource();
        _previewWork = work;
        bool IsCurrent() => !work.IsCancellationRequested && PreviewVisible && WindowState != WindowState.Minimized
            && ReferenceEquals(source, _active?.Document);
        (HtmlElement Tree, int[]? LineStarts, IReadOnlyList<PreviewSection>? Sections) Parse()
        {
            var tree = HtmlParser.Parse(rawHtml ? snapshot : MarkdownHtml.Body(snapshot, trackSourceLines: true, describeProblem: DescribeDiagramProblem));
            if (!rawHtml) return (tree, null, PreviewSection.SplitMarkdown(tree));
            var starts = new List<int> { 0 };
            for (int i = 0; i < snapshot.Length; i++)
            {
                if (snapshot[i] == '\r' && i + 1 < snapshot.Length && snapshot[i + 1] == '\n') i++;
                if (snapshot[i] is '\r' or '\n') starts.Add(i + 1);
            }
            return (tree, starts.ToArray(), null);
        }
        try
        {
            var parse = incremental ? Task.Run(Parse, work.Token) : null;
            if (!rawHtml && !_previewHasContent && source.LineCount > 20_000
                && _markdown is { } view && ReferenceEquals(source, view.Document))
            {
                int line = VisiblePreviewSourceLine();
                if (CreateInitialCodePreview(source, view, line) is { } first)
                {
                    await preview.ShowSectionsAsync(first, directory, palette, fontSize, monoFont, line);
                    if (IsCurrent()) _previewHasContent = true;
                }
            }
            var (tree, starts, sections) = parse is null ? Parse() : await parse;
            if (!IsCurrent()) return;
            if (sections is not null)
            {
                await preview.ShowSectionsAsync(sections, directory, palette, fontSize, monoFont, VisiblePreviewSourceLine());
                _previewMarkdownSnapshot = snapshot;
            }
            else await preview.ShowAsync(tree, directory, palette, fontSize, monoFont, element =>
            {
                if (starts is null) return int.TryParse(element.Attr("data-source-line"), out int line) ? line : null;
                int index = Array.BinarySearch(starts, element.SourceOffset);
                return index >= 0 ? index + 1 : ~index;
            }, incremental ? IsCurrent : null, work.Token);
            if (!IsCurrent()) return;
            if (sections is null) _previewMarkdownSnapshot = null;
            _previewDirectory = directory;
            Dispatcher.UIThread.Post(() =>
            {
                if (version != _previewRenderVersion || !IsCurrent()) return;
                _previewHasContent = true;
                SyncPreviewFromEditor();
            }, DispatcherPriority.Background);
        }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ErrorLog.Write(ex);
            if (IsCurrent()) Message("Preview.NotAvailable");
        }
        finally
        {
            _previewWork = null;
            var took = DateTime.UtcNow - started;
            _previewNextAllowed = work.IsCancellationRequested ? DateTime.MinValue
                : DateTime.UtcNow + TimeSpan.FromMilliseconds(Math.Clamp(took.TotalMilliseconds * 2, PreviewMinInterval.TotalMilliseconds, 150));
            if (_previewDirty) SchedulePreview();
        }
    }

    private bool TryUpdatePreviewLine(HtmlPreview preview, TextDocument source, string snapshot, string? directory,
        EditorPalette palette, double fontSize, FontFamily font)
    {
        if (_previewMarkdownSnapshot is not { } previous || !TrySingleLineChange(previous, snapshot, out var change)
            || !preview.TryUpdatePlainMarkdownLine(source.GetLineByOffset(change.Offset).LineNumber,
                change.Before, change.After, directory, palette, fontSize, font)) return false;
        _previewMarkdownSnapshot = snapshot;
        return true;
    }

    private static IReadOnlyList<PreviewSection>? CreateInitialCodePreview(TextDocument source, MarkdownView view, int line)
    {
        var model = view.Model;
        if (model.GetLine(line - 1).Kind != MdLineKind.Code) return null;
        var text = new System.Text.StringBuilder();
        for (int n = line; n <= Math.Min(source.LineCount, line + 95) && model.GetLine(n - 1).Kind == MdLineKind.Code; n++)
            text.Append(source.GetText(source.GetLineByNumber(n))).Append('\n');
        var root = new HtmlElement("#document");
        var pre = new HtmlElement("pre");
        pre.Attributes["data-source-line"] = (line - 1).ToString();
        var code = new HtmlElement("code");
        code.Children.Add(new HtmlText(text.ToString()));
        pre.Children.Add(code);
        root.Children.Add(pre);
        return PreviewSection.SplitMarkdown(root);
    }

    private static bool TrySingleLineChange(string before, string after,
        out (int Offset, string Before, string After) change)
    {
        change = default;
        int start = 0, oldEnd = before.Length, newEnd = after.Length;
        while (start < oldEnd && start < newEnd && before[start] == after[start]) start++;
        if (start == oldEnd && start == newEnd) return false;
        while (oldEnd > start && newEnd > start && before[oldEnd - 1] == after[newEnd - 1])
        { oldEnd--; newEnd--; }
        if (before.AsSpan(start, oldEnd - start).IndexOfAny('\r', '\n') >= 0
            || after.AsSpan(start, newEnd - start).IndexOfAny('\r', '\n') >= 0) return false;
        int lineStart = start;
        while (lineStart > 0 && before[lineStart - 1] is not ('\r' or '\n')) lineStart--;
        int oldBreak = before.AsSpan(oldEnd).IndexOfAny('\r', '\n');
        int newBreak = after.AsSpan(newEnd).IndexOfAny('\r', '\n');
        change = (start, before[lineStart..(oldBreak < 0 ? before.Length : oldEnd + oldBreak)],
            after[lineStart..(newBreak < 0 ? after.Length : newEnd + newBreak)]);
        return true;
    }
}
