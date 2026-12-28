using Avalonia.Threading;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Outline;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

/// <summary>The Contents tab of the side panel: the headings of the current Markdown document, the elements of an HTML or XML
/// one, or the types and functions of a source file.</summary>
public partial class MainWindow
{
    private OutlinePanel? _outline;

    /// <summary>The Contents tab's panel (tests).</summary>
    internal OutlinePanel? Outline => _outline;

    private bool OutlineShown => ReferenceEquals(SideTabs.SelectedItem, OutlineTab);

    private void SetupOutline()
    {
        _outline = new OutlinePanel();
        _outline.HeadingChosen += line =>
        {
            // As when a document is chosen in the list of files, a comparison closes: the text is under it.
            if (_diffView is not null) CloseDiff();
            GoToSourceLine(line);
        };
        OutlineHost.Child = _outline;
        Editor.TextArea.Caret.PositionChanged += (_, _) =>
        {
            if (OutlineShown) _outline.MarkCurrent(Editor.TextArea.Caret.Line - 1);
        };
    }

    /// <summary>Lists the headings again: another document, or its text settled. Nothing is done while the tab is not shown.</summary>
    private void UpdateOutline()
    {
        if (_outline is not { } outline || !OutlineShown) return;
        if (_active is not { IsLarge: false, IsHex: false } doc)
        {
            _outlineOf = null;
            outline.ShowMessage(Loc.T("Outline.NotAvailable"));
            return;
        }
        if (!doc.IsMarkdown)
        {
            if (OutlineReader(doc) is { } read) ReadOutlineAsync(outline, doc, read).Watch();
            else
            {
                _outlineOf = null;
                outline.ShowMessage(Loc.T("Outline.NotAvailable"));
            }
            return;
        }
        if (KnownOutline(doc, null) is { } known)
        {
            outline.Show(known, Editor.TextArea.Caret.Line - 1);
            _outlineOf = null;
            return;
        }
        var source = new DocumentLineSource(doc.Document);
        var model = _markdown is { IsCsv: false } view && ReferenceEquals(view.Document, doc.Document) ? view.Model : MarkdownDocument.Parse(source);
        var headings = HeadingAnchors.Headings(source, model);
        _outlines.AddOrUpdate(doc, new(doc.Document.Version, null, headings));
        outline.Show(headings, Editor.TextArea.Caret.Line - 1);
        _outlineOf = null;
    }

    private sealed record KnownContents(ITextSourceVersion Version, Func<string, List<OutlineItem>>? Read, IReadOnlyList<Heading> Entries);

    /// <summary>The contents of each open document as last read, so that a file that has not changed is not read again.</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<EditorDocument, KnownContents> _outlines = [];

    /// <param name="read">How the contents are read; null: as Markdown.</param>
    private IReadOnlyList<Heading>? KnownOutline(EditorDocument doc, Func<string, List<OutlineItem>>? read) =>
        _outlines.TryGetValue(doc, out var known) && known.Version == doc.Document.Version && known.Read == read ? known.Entries : null;

    /// <summary>How many times a text was read for its contents (tests).</summary>
    internal int OutlineReads { get; private set; }

    /// <summary>The text whose contents the tab shows or is reading, and how they are read (not of Markdown).</summary>
    private (EditorDocument Doc, ITextSourceVersion Version, Func<string, List<OutlineItem>> Read)? _outlineOf;

    /// <summary>Beside the window's thread: a big header or data file takes a while. The old entries stay meanwhile.</summary>
    private async Task ReadOutlineAsync(OutlinePanel outline, EditorDocument doc, Func<string, List<OutlineItem>> read)
    {
        var asked = (doc, doc.Document.Version, read);
        if (_outlineOf is { } known && ReferenceEquals(known.Doc, doc) && known.Version == asked.Version && known.Read == read)
        {
            outline.MarkCurrent(Editor.TextArea.Caret.Line - 1);
            return;
        }
        bool ofAnother = !outline.ShowsCode || !ReferenceEquals(_outlineOf?.Doc, doc);
        _outlineOf = asked;
        if (KnownOutline(doc, read) is { } unchanged)
        {
            outline.Show(unchanged, Editor.TextArea.Caret.Line - 1, code: true);
            return;
        }
        OutlineReads++;
        var text = doc.Document.CreateSnapshot();
        var reading = Task.Run(() => read(text.Text).ConvertAll(i => new Heading(i.Line, i.Level, i.Text)));
        // The entries of another file go when reading takes long; an empty list for a moment was only a blink.
        if (ofAnother && await Task.WhenAny(reading, Task.Delay(BusyAfter)) != reading && _outlineOf == asked) outline.ShowMessage("");
        var items = await reading;
        if (doc.Document.Version == asked.Version) _outlines.AddOrUpdate(doc, new(asked.Version, read, items));
        if (_outlineOf != asked || !ReferenceEquals(_active, doc)) return;
        outline.Show(items, Editor.TextArea.Caret.Line - 1, code: true);
    }

    /// <summary>What reads the contents of a document that is not Markdown, by "Display as" or the file's extension; null: nothing.</summary>
    private Func<string, List<OutlineItem>>? OutlineReader(EditorDocument doc)
    {
        if (IsHtml(doc)) return MarkupOutline.Html;
        string? language = doc.SyntaxOverride;
        if (language is null)
        {
            string extension = Path.GetExtension(doc.SyntaxPath)?.ToLowerInvariant() ?? "";
            if (extension.Length == 0) return null;
            Func<string, List<OutlineItem>>? known = extension switch
            {
                ".py" or ".pyw" or ".pyi" => PythonOutline.Of,
                ".js" or ".mjs" or ".cjs" or ".jsx" or ".ts" or ".mts" or ".cts" or ".tsx" => ScriptOutline.Of,
                ".cs" or ".csx" => CSharpJavaOutline.CSharp,
                ".java" => CSharpJavaOutline.Java,
                ".rs" => RustOutline.Of,
                ".sql" or ".pks" or ".pkb" or ".pls" => SqlOutline.Of,
                _ => null,
            };
            if (known is not null) return known;
            if (extension is ".h" or ".hh" or ".hpp" or ".hxx" or ".h++" or ".inl" or ".ipp" or ".tpp" or ".cppm" or ".ixx" or ".ino") return CppOutline.Of;
            if (extension is ".svg" or ".xaml" or ".axaml" or ".slnx" or ".resx" or ".config" or ".nuspec" or ".rss" or ".kml" or ".gpx") return MarkupOutline.Xml;
            language = _textMateRegistry.GetLanguageByExtension(extension)?.Id;
        }
        return language switch
        {
            "c" or "cpp" => CppOutline.Of,
            "xml" or "xsl" => MarkupOutline.Xml,
            "python" => PythonOutline.Of,
            "javascript" or "javascriptreact" or "typescript" or "typescriptreact" => ScriptOutline.Of,
            "csharp" => CSharpJavaOutline.CSharp,
            "java" => CSharpJavaOutline.Java,
            "rust" => RustOutline.Of,
            "sql" => SqlOutline.Of,
            _ => null,
        };
    }

    /// <summary>The caret at the start of a line (from 0), the line at the top of the view.</summary>
    private void GoToSourceLine(int line)
    {
        if (line >= Editor.Document.LineCount) return;
        var target = Editor.Document.GetLineByNumber(line + 1);
        Editor.TextArea.ClearSelection();
        Editor.CaretOffset = target.Offset;
        Editor.ScrollTo(target.LineNumber, 1);
        // After the scroll is laid out: the heights of wrapped lines above are measured then.
        Dispatcher.UIThread.Post(() =>
        {
            if (target.IsDeleted || Editor.Document.LineCount < target.LineNumber) return;
            Editor.SetVerticalOffset(Editor.TextArea.TextView.GetVisualTopByDocumentLine(target.LineNumber));
        }, DispatcherPriority.Background);
        Editor.TextArea.Focus();
    }
}
