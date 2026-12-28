using System.Runtime.CompilerServices;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using EelDitor.Core.Text;

namespace EelDitor.App.Editor;

/// <summary>
/// The line end to insert into a document: as at its neighbours, and where there is none yet the one chosen for the document
/// (AvaloniaEdit takes the system's, so a new document set to Unix line endings got Windows ones).
/// </summary>
internal static class NewLines
{
    private static readonly ConditionalWeakTable<TextDocument, string> Chosen = [];

    public static void Choose(TextDocument document, EolKind eol) => Chosen.AddOrUpdate(document, eol.ToNewLine());

    public static string At(IDocument document, int lineNumber) =>
        document.LineCount == 1 && document is TextDocument text && Chosen.TryGetValue(text, out var chosen) ? chosen : TextUtilities.GetNewLineFromDocument(document, lineNumber);

    /// <summary>
    /// The first Enter in a document: AvaloniaEdit always inserts the system's line end there. It is replaced afterwards, in the same
    /// undo step, so that everything else Enter does (Markdown styles closed at the break, indentation) stays as it is.
    /// </summary>
    public static void HandleEnter(TextEditor editor) => editor.TextArea.TextEntered += (_, e) =>
    {
        if (e.Text is not ("\n" or "\r" or "\r\n") || editor.TextArea.Document is not { LineCount: 2 } document || !Chosen.TryGetValue(document, out var chosen)) return;
        var line = document.GetLineByNumber(1);
        if (document.GetText(line.EndOffset, line.DelimiterLength) == chosen) return;
        document.UndoStack.StartContinuedUndoGroup();
        try { document.Replace(line.EndOffset, line.DelimiterLength, chosen); }
        finally { document.UndoStack.EndUndoGroup(); }
    };
}
