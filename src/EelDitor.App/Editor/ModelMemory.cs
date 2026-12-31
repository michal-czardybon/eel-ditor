using System.Runtime.CompilerServices;
using AvaloniaEdit.Document;
using EelDitor.Markdown;

namespace EelDitor.App.Editor;

/// <summary>What was read from a document for its view: shown again unchanged, it is not read again.</summary>
internal sealed record ReadModel(MarkdownDocument Model, CsvOptions? Csv, bool MultiLine, (int Line, int Fields)? TooWide)
{
    public static ReadModel Of(ILineSource source, CsvOptions? csv)
    {
        if (csv is null) return new(MarkdownDocument.Parse(source), null, false, null);
        var model = CsvDocument.Parse(source, csv.Delimiter, csv.Header, out bool multiLine, out var tooWide);
        return new(model, csv, multiLine, tooWide);
    }
}

/// <summary>
/// The models of the documents shown last. Going back to a file read all of it again before it was shown: 0.3 s for a table of
/// 40 000 rows, at each switch. Only a few are kept (a model takes several times as much memory as its text), and each goes
/// with its document. A file being opened puts its model here from beside the window's thread (<see cref="Prepare"/>).
/// </summary>
internal static class ModelMemory
{
    private const int MostKept = 4;

    private sealed record Entry(ITextSourceVersion? Version, ReadModel Read, int Widths);

    private static readonly ConditionalWeakTable<TextDocument, Entry> Kept = [];
    private static readonly List<WeakReference<TextDocument>> Order = [];

    /// <summary>The model of the document as it is now, read with these options; null: not known.</summary>
    public static ReadModel? Of(TextDocument document, CsvOptions? csv)
    {
        lock (Order)
            return Kept.TryGetValue(document, out var entry) && entry.Version is not null && ReferenceEquals(entry.Version, document.Version)
                && entry.Read.Csv == csv && (entry.Widths == SymbolWidths.Generation || entry.Widths == AnyFont) ? entry.Read : null;
    }

    /// <summary>In place of the font's number: the text has no character whose width is asked of the font.</summary>
    public const int AnyFont = -1;

    public static void Keep(TextDocument document, ReadModel read) => Keep(document, read, SymbolWidths.Generation);

    private static void Keep(TextDocument document, ReadModel read, int widths)
    {
        lock (Order)
        {
            Kept.AddOrUpdate(document, new(document.Version, read, widths));
            Order.RemoveAll(w => !w.TryGetTarget(out var d) || ReferenceEquals(d, document));
            Order.Add(new(document));
            if (Order.Count <= MostKept) return;
            if (Order[0].TryGetTarget(out var oldest)) Kept.Remove(oldest);
            Order.RemoveAt(0);
        }
    }

    /// <summary>
    /// Reads a document beside the window's thread, before it is given to it. <paramref name="grid"/>: a CSV file will be shown as a
    /// grid, whose columns are measured too.
    /// </summary>
    public static void Prepare(TextDocument document, CsvOptions? csv, bool grid, string text)
    {
        int widths = text.AsSpan().IndexOfAnyInRange('\u2000', '\uffff') < 0 ? AnyFont : SymbolWidths.Generation;
        if (widths != AnyFont) SymbolWidths.Learn(text);
        var source = new DocumentLineSource(document);
        var read = ReadModel.Of(source, csv);
        if (grid && csv is not null && read.Model.Tables is [var table]) TableTexts.Of(table, source, read.Model, widths);
        Keep(document, read, widths);
    }
}

/// <summary>
/// The text of the columns of the tables, by the table's content: a table that did not change keeps it while the text around
/// it is edited, its width changes or another file is shown for a while.
/// </summary>
internal static class TableTexts
{
    private sealed record Entry(TableWrap.ColumnText[] Texts, int Widths);

    private static readonly ConditionalWeakTable<object, Entry> Known = [];

    public static TableWrap.ColumnText[] Of(MarkdownTable table, ILineSource source, MarkdownDocument model, int? font = null)
    {
        int widths = font ?? SymbolWidths.Generation;
        if (Known.TryGetValue(table.Content, out var entry) && (entry.Widths == widths || entry.Widths == ModelMemory.AnyFont)) return entry.Texts;
        var texts = TableWrap.ColumnTexts(table, source, model.GetLine);
        Known.AddOrUpdate(table.Content, new(texts, widths));
        return texts;
    }
}
