using Avalonia.Threading;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

/// <summary>The Contents tab of the side panel: the headings of the current Markdown document.</summary>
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
        if (_active is not { IsMarkdown: true, IsLarge: false, IsHex: false } doc)
        {
            outline.ShowMessage(Loc.T("Outline.NotMarkdown"));
            return;
        }
        var source = new DocumentLineSource(doc.Document);
        var model = _markdown is { IsCsv: false } view && ReferenceEquals(view.Document, doc.Document) ? view.Model : MarkdownDocument.Parse(source);
        outline.Show(HeadingAnchors.Headings(source, model), Editor.TextArea.Caret.Line - 1);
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
