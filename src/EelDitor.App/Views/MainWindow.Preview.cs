using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Html;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

/// <summary>The HTML / Markdown preview on the right of the text.</summary>
public partial class MainWindow
{
    /// <summary>Longer documents are not previewed (building controls for them would block typing).</summary>
    internal const int PreviewMaxLength = 3_000_000;
    private const double PreviewPaneMinimum = 200;
    private const double PreviewSplitterWidth = 4;
    private double _windowMinimumWithoutPreview;

    private HtmlPreview? _preview;
    private TextEditor? _previewEditor;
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
        _windowMinimumWithoutPreview = MinWidth;
        MainGrid.ColumnDefinitions[0].PropertyChanged += (_, e) =>
        {
            if (PreviewVisible && e.Property == ColumnDefinition.WidthProperty) UpdatePreviewMinimum();
        };
        _preview = new HtmlPreview { IsVisible = false };
        _preview.LinkActivated += url => _ = OpenLinkAsync(url, _previewDirectory);
        _preview.SourceLineRequested += line =>
        {
            if (_previewEditor is { } editor) editor.SetVerticalOffset(EditorOffsetOfSourceLine(line));
        };
        _preview.PointerWheelChanged += (_, e) =>
        {
            if (e.Handled || e.Delta.Y == 0 || _previewEditor is not { } editor) return;
            var view = editor.TextArea.TextView;
            editor.SetVerticalOffset(view.VerticalOffset - e.Delta.Y * view.DefaultLineHeight * 3);
            e.Handled = true;
        };
        _preview.CloseRequested += () => SetPreviewVisible(false);
        PreviewHost.Child = _preview;
        _previewWait = new DispatcherTimer(DispatcherPriority.Background);
        _previewWait.Tick += (_, _) => { _previewWait.Stop(); PostPreview(); };
        Editor.TextChanged += OnPreviewTextChanged;
        Editor.DocumentChanged += (_, _) => SchedulePreview();
        FollowPreviewEditor();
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

    internal bool PreviewVisible => EditorArea.ColumnDefinitions[2].Width.Value > 0;

    /// <summary>The preview control (tests).</summary>
    internal HtmlPreview? Preview => _preview;

    private void TogglePreview() => SetPreviewVisible(!PreviewVisible);

    private void OnPreviewTextChanged(object? sender, EventArgs e) => SchedulePreview(tryLocalEdit: true);

    private void FollowPreviewEditor()
    {
        var editor = _diffView?.VisibleEditor ?? Editor;
        if (ReferenceEquals(_previewEditor, editor)) return;
        if (_previewEditor is not null) _previewEditor.TextArea.TextView.ScrollOffsetChanged -= PreviewEditorScrolled;
        _previewEditor = editor;
        editor.TextArea.TextView.ScrollOffsetChanged += PreviewEditorScrolled;
        Dispatcher.UIThread.Post(SyncPreviewFromEditor, DispatcherPriority.Background);
    }

    private int VisiblePreviewSourceLine()
    {
        var tv = _previewEditor!.TextArea.TextView;
        if (tv.Document is null) return 1;
        var line = tv.GetDocumentLineByVisualTop(tv.VerticalOffset + 0.01);
        if (line is null) return 1;
        if (_diffView is { WordMode: true } diff) return diff.NewLineOfWordsOffset(line.Offset) + 1;
        // A blank Markdown separator has no HTML of its own. Start at the next block rather than
        // putting the entire preceding paragraph above the first visible text in the editor.
        if (_diffView is null && _markdown is { } markdown && ReferenceEquals(markdown.Document, tv.Document)
            && string.IsNullOrWhiteSpace(markdown.Document.GetText(line))
            && markdown.Model.GetLine(line.LineNumber - 1).Kind != MdLineKind.Code)
        {
            for (var next = line.NextLine; next is not null; next = next.NextLine)
                if (!string.IsNullOrWhiteSpace(markdown.Document.GetText(next))) return next.LineNumber;
        }
        return line.LineNumber;
    }

    private double EditorOffsetOfSourceLine(double sourceLine)
    {
        var editor = _previewEditor!;
        var tv = editor.TextArea.TextView;
        if (_diffView is { WordMode: true } diff)
        {
            int offset = diff.WordsOffsetOfNewLine((int)sourceLine - 1);
            return tv.GetVisualTopByDocumentLine(editor.Document.GetLineByOffset(offset).LineNumber);
        }
        int line = Math.Clamp((int)sourceLine, 1, editor.Document.LineCount);
        double top = tv.GetVisualTopByDocumentLine(line);
        double bottom = line < editor.Document.LineCount ? tv.GetVisualTopByDocumentLine(line + 1) : tv.DocumentHeight;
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
        if (PreviewVisible && _previewHasContent && _previewEditor is not null)
            _preview?.FollowSourceLine(VisiblePreviewSourceLine());
    }

    private void SetPreviewVisible(bool visible)
    {
        var columns = EditorArea.ColumnDefinitions;
        if (visible)
        {
            if (_preview is not null) _preview.IsVisible = true;
            double editorAreaWidth = EditorArea.Bounds.Width > 0 ? EditorArea.Bounds.Width
                : Width - MainGrid.ColumnDefinitions[0].Width.Value - MainGrid.ColumnDefinitions[1].Width.Value;
            double available = Math.Max(2 * PreviewPaneMinimum, editorAreaWidth - PreviewSplitterWidth);
            double fraction = Math.Clamp(_settings.PreviewFraction
                ?? Math.Clamp(_settings.PreviewWidth, PreviewPaneMinimum, available - PreviewPaneMinimum) / available, 0.01, 0.99);
            columns[0].MinWidth = columns[2].MinWidth = PreviewPaneMinimum;
            columns[0].Width = new GridLength(1 - fraction, GridUnitType.Star);
            columns[1].Width = new GridLength(PreviewSplitterWidth);
            columns[2].Width = new GridLength(fraction, GridUnitType.Star);
            UpdatePreviewMinimum();
            PreviewSplitter.IsVisible = true;
            UpdatePreviewNow();
        }
        else
        {
            if (_preview is not null) _preview.IsVisible = false;
            _previewWork?.Cancel();
            _previewWait?.Stop();
            _previewNextAllowed = DateTime.MinValue;
            _previewHasContent = false;
            SavePreviewSplit();
            columns[0].MinWidth = columns[2].MinWidth = 0;
            columns[0].Width = new GridLength(1, GridUnitType.Star);
            columns[1].Width = new GridLength(0);
            columns[2].Width = new GridLength(0);
            PreviewSplitter.IsVisible = false;
            UpdatePreviewMinimum();
        }
        _settings.PreviewVisible = visible;
        RefreshCommandStates();
    }

    private void UpdatePreviewMinimum()
    {
        var columns = MainGrid.ColumnDefinitions;
        columns[2].MinWidth = PreviewVisible ? 2 * PreviewPaneMinimum + PreviewSplitterWidth : 0;
        MinWidth = Math.Max(_windowMinimumWithoutPreview, columns[0].Width.Value + columns[1].Width.Value + columns[2].MinWidth);
        if (PreviewVisible && WindowState == WindowState.Normal && Width < MinWidth) Width = MinWidth;
    }

    private void SavePreviewSplit()
    {
        var columns = EditorArea.ColumnDefinitions;
        if (PreviewVisible)
            _settings.PreviewFraction = columns[2].Width.Value / (columns[0].Width.Value + columns[2].Width.Value);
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
        if (!ReferenceEquals(_previewSource, _diffView?.RightEditor.Document ?? _active?.Document))
        {
            _previewWork?.Cancel();
            _previewWait?.Stop();
            _previewNextAllowed = DateTime.MinValue;
            _previewHasContent = false;
            _previewMarkdownSnapshot = null;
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
        IsHtml(doc) ? doc.Document.Text : doc.IsMarkdown ? MarkdownHtml.Body(doc.Document.Text) : null;

    internal void UpdatePreviewNow()
    {
        if (_preview is null || !PreviewVisible || WindowState == WindowState.Minimized) return;
        if (_previewWork is not null) { SchedulePreview(); return; }
        _ = RenderPreviewAsync(_preview);
    }

    private async Task RenderPreviewAsync(HtmlPreview preview)
    {
        _previewDirty = false;
        int version = ++_previewRenderVersion;
        var palette = Palette;
        var source = _diffView?.RightEditor.Document ?? _active?.Document;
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
            preview.ShowMessage(Loc.T(key), palette);
        }
        if (source is null) { Message("Preview.NoFile"); return; }
        if (source.TextLength > PreviewMaxLength) { Message("Preview.TooLarge"); return; }
        var doc = _diffView is null ? _active : _files.Documents.FirstOrDefault(d => ReferenceEquals(d.Document, source));
        bool rawHtml = doc is not null ? IsHtml(doc) : IsHtmlPath(_diffPath);
        bool markdown = doc?.IsMarkdown ?? EditorDocument.IsMarkdownPath(_diffPath);
        if (!rawHtml && !markdown) { Message("Preview.NotAvailable"); return; }
        string? directory = doc?.DirectoryPath ?? Path.GetDirectoryName(_diffPath);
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
            && ReferenceEquals(source, _diffView?.RightEditor.Document ?? _active?.Document);
        (HtmlElement Tree, int[]? LineStarts, IReadOnlyList<PreviewSection>? Sections) Parse()
        {
            var tree = HtmlParser.Parse(rawHtml ? snapshot : MarkdownHtml.Body(snapshot, trackSourceLines: true));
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
