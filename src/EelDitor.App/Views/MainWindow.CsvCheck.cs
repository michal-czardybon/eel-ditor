using EelDitor.App.Editor;
using EelDitor.Markdown;
using EelDitor.App.Services;

namespace EelDitor.App.Views;

/// <summary>
/// The irregular rows of a CSV file (too few or too many fields, empty lines) and a quoted field that does not end:
/// told in the info bar, marked in the grid, visited one by one and repaired only when the user asks (one Ctrl+Z).
/// </summary>
public partial class MainWindow
{
    /// <summary>What the info bar says about the CSV file in view, or null when nothing is wrong with it.</summary>
    private (string Text, int? OpenQuoteLine, bool Repairable)? CsvNotice(MarkdownView view)
    {
        var model = view.Model; // parsed now, so CsvMultiLine is known
        if (view.CsvMultiLine)
        {
            int? line = CsvDocument.FirstOpenQuote(view.Source, view.Csv!.Delimiter);
            return (Loc.T("Csv.MultiLine", (line ?? 0) + 1), line, false);
        }
        if (view.CsvTooWide is var (wideLine, fields))
            return (Loc.T("Csv.TooWide", wideLine + 1, fields.ToString("N0"), CsvDocument.MaxColumns.ToString("N0")), wideLine, false);
        if (view.CsvIssues is not { Count: > 0 } issues || model.Tables is not [var table]) return null;
        var parts = new List<string>();
        if (issues.TooFew.Count > 0) parts.Add(Loc.T("Csv.TooFew", issues.TooFew.Count));
        if (issues.TooMany.Count > 0) parts.Add(Loc.T("Csv.TooMany", issues.TooMany.Count));
        if (issues.Blank.Count > 0) parts.Add(Loc.T("Csv.Blank", issues.Blank.Count));
        return (Loc.T("Csv.Irregular", issues.Usual, string.Join(", ", parts)), null,
            CsvEdit.Repair(table, view.Source, issues).Count > 0);
    }

    /// <summary>
    /// The status bar of a CSV file: how it is shown, and as a table its columns (the usual number of fields) and rows of data.
    /// A file that cannot be a table (see <see cref="CsvNotice"/>) is said to be text, as it is shown.
    /// </summary>
    private void UpdateCsvStatus()
    {
        var view = _active is { IsCsv: true } && _markdown is { Csv: not null } shown ? shown : null;
        var table = view?.Model.Tables is [var only] ? only : null;
        StatusCsvSize.IsVisible = StatusCsvSizeSep.IsVisible = table is not null;
        if (_active is not { IsCsv: true }) return;
        StatusMdView.Content = Loc.T(view is null || view.CsvMultiLine || view.CsvTooWide is not null ? "Status.CsvPlain" : "Status.CsvTable");
        if (table is null || view!.CsvIssues is not { } issues) return;
        int rows = table.Rows.Count - (table.HasHeader ? 1 : 0) - issues.Blank.Count;
        StatusCsvSize.Text = Loc.T("Status.CsvSize", issues.Usual.ToString("N0"), rows.ToString("N0"));
    }

    /// <summary>After an edit of the CSV file in view: the bar follows what is left to fix (and goes when nothing is).</summary>
    private void OnCsvModelChanged(MarkdownView view)
    {
        if (!ReferenceEquals(view, _markdown)) return;
        UpdateCsvStatus();
        if (_active is not { CsvNoticeDismissed: false }) return;
        string? text = CsvNotice(view)?.Text;
        if (InfoBar.IsVisible ? InfoBarText.Text != text : text is not null) UpdateInfoBar();
    }

    private bool HasCsvIssues => _markdown is { Csv: not null, CsvIssues.Count: > 0 } && _active is not null;

    /// <summary>The caret to the next irregular row after it (from the top after the last), on its first marked cell.</summary>
    private void NextIrregularCsvRow()
    {
        if (_markdown is not { Csv: not null } view || view.CsvIssues is not { Count: > 0 } issues || view.Model.Tables is not [var table]) return;
        int current = Editor.TextArea.Caret.Line - 1;
        var lines = issues.Lines.ToList();
        int next = lines.FirstOrDefault(l => l > current, lines[0]);
        int? column = null;
        if (table.RowAtLine(next) is { } row && issues.Flagged(row) is var (from, _))
            column = from < row.Cells.Count ? row.Cells[from].Start : int.MaxValue;
        GoToCsvLine(next, column);
    }

    private void GoToCsvLine(int lineIndex, int? column)
    {
        var doc = Editor.Document;
        var line = doc.GetLineByNumber(Math.Clamp(lineIndex + 1, 1, doc.LineCount));
        Editor.TextArea.ClearSelection();
        Editor.CaretOffset = line.Offset + Math.Min(column ?? 0, line.Length);
        Editor.ScrollTo(line.LineNumber, 1);
        Editor.Focus();
    }

    /// <summary>Pads short rows, removes empty extra fields and empty lines (<see cref="CsvEdit.Repair"/>), as one undo step.</summary>
    private void RepairCsv()
    {
        if (Editor.IsReadOnly || _markdown is not { Csv: not null } view || view.CsvIssues is not { Count: > 0 } issues
            || view.Model.Tables is not [var table]) return;
        var edits = CsvEdit.Repair(table, view.Source, issues);
        if (edits.Count == 0) return;
        int rows = edits.Select(e => e.Line).Distinct().Count();
        MarkdownCommands.Apply(Editor.Document, edits);
        SetStatusMessage(Loc.T("Csv.Repaired", rows));
        Editor.Focus();
    }
}
