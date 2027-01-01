using EelDitor.Core.Git;
using EelDitor.Core.Svn;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Text;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

public partial class MainWindow
{
    private readonly List<(MenuItem Item, AppCommand Command)> _checkableItems = [];
    private readonly List<(MenuItem Item, AppCommand Command)> _enablableItems = [];
    private MenuItem? _conflictsMenu;
    private Button? _splitButton;
    private List<Control> _diffTools = [], _diffRevertTools = [], _diffCopyTools = [], _tableTools = [];
    private bool _tableToolsShown = true;

    /// <summary>Table buttons on the toolbar only while the caret is in a Markdown table.</summary>
    private void UpdateTableTools()
    {
        bool show = _diffView is null && InTable;
        if (show != _tableToolsShown)
        {
            _tableToolsShown = show;
            foreach (var c in _tableTools) c.IsVisible = show;
        }
        RefreshToolbarStates();
    }

    /// <summary>Shows the comparison buttons on the toolbar only while a comparison is open.</summary>
    private void UpdateDiffTools()
    {
        bool open = _diffView is not null;
        foreach (var c in _diffTools) c.IsVisible = open;
        UpdateTableTools();
        if (!open) return;
        foreach (var c in _diffRevertTools) c.IsVisible = _diffView!.LeftIsBase;
        foreach (var c in _diffCopyTools) c.IsVisible = !_diffView!.LeftIsBase;
    }
    private readonly Dictionary<string, string?> _repoRootCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The active file belongs to a git repository (cached per folder).</summary>
    private bool InGitRepo
    {
        get
        {
            if (_active?.GitRoot is not null) return true;
            if (_active?.DirectoryPath is not { Length: > 0 } dir) return false;
            if (!_repoRootCache.TryGetValue(dir, out var root)) _repoRootCache[dir] = root = Repositories.FindRoot(dir);
            return root is not null && Repositories.KnownAvailable(root);
        }
    }
    private readonly List<(Button Button, AppCommand Command)> _toolButtons = [];
    private readonly List<(ToggleButton Button, AppCommand Command)> _toggleButtons = [];
    private MenuItem? _recentMenu;

    /// <summary>Markdown formatting applies (a CSV file shown as a table has a view too, but no Markdown).</summary>
    private bool InMarkdown => _markdown is { IsCsv: false };

    /// <summary>Commands that write Markdown marks into the text can run (not in a read-only view: Cyrillic, an old version).</summary>
    private bool CanStyle => InMarkdown && !Editor.IsReadOnly;

    private bool InTable => _markdown is not null && MarkdownCommands.TableAtCaret(Editor, _markdown) is not null;
    private bool CanEditMain => _active is not null && _diffView is null && !Editor.IsReadOnly;
    private bool CanToggleMarkdownRaw => _diffView is null
        && (_active is { IsMarkdown: true } or { IsCsv: true } || _secondaryEditor is not null && _secondaryDocument is { IsMarkdown: true } or { IsCsv: true });
    private bool CanToggleWrap => _diffView is null && (_active is { IsLarge: false } || _secondaryEditor is { } && _secondaryDocument is { IsLarge: false });
    private bool CanEditTable => CanEditMain && InTable;
    private bool CanCut => _diffView is { } diff ? !diff.ActiveEditor.IsReadOnly && diff.ActiveEditor.SelectionLength > 0
        : CellEditor is { } cellEditor ? cellEditor.SelectionLength > 0
        : CanEditMain && (Editor.SelectionLength > 0 || SelectedCellBlock() is not null
            || _markdown is { TablesAsGrid: true, GridSelection.HasSelection: false, CurrentCell: not null });
    private bool CanCopy => ActiveHex is { Buffer: { } bytes } ? bytes.Length > 0
        : _diffView is { } diff ? diff.ActiveEditor.Document.TextLength > 0
        : _active is not null && (CellEditor is { } cell ? cell.SelectionLength > 0 : Editor.Document.TextLength > 0);

    private bool CanDeleteTableRow()
    {
        if (!CanEditMain || _markdown is not { } markdown || MarkdownCommands.TableAtCaret(Editor, markdown) is not { } caret)
            return false;
        // CSV has no separator row, and its first row may be data as any other: all but the last one left can be deleted.
        if (caret.Table.Syntax == TableSyntax.Csv)
            return (SelectedCellBlock()?.Lines.Count ?? 1) < caret.Table.Rows.Count;
        return SelectedCellBlock() is { } block
            ? block.Lines.Any(line => line > caret.Table.FirstLine + 2)
            : caret.Row >= 2;
    }

    private bool CanUndoOrRedo(bool redo)
    {
        if (ActiveHex is { Buffer: { } bytes }) return redo ? bytes.CanRedo : bytes.CanUndo;
        if (_diffView is { } diff) return redo ? diff.CanRedo : diff.CanUndo;
        // While a cell is edited, Undo and Redo are the cell editor's (the row changes when the edit ends).
        if (CellEditor is { } cell) return redo ? cell.CanRedo : cell.CanUndo;
        return CanEditMain && (redo ? Editor.CanRedo : Editor.CanUndo);
    }

    /// <summary>
    /// The main editor cannot be acted on from where the user is: a comparison covers it, or the keyboard is in the
    /// read-only secondary pane. The commands that edit or move in its text then cannot run (<c>AllowedWhileComparing</c>
    /// lists those that can: they act on the comparison, or refuse in the pane and say why).
    /// </summary>
    private bool MainEditorOutOfReach => _diffView is not null || KeyboardInSecondaryPane;

    private void UndoOrRedo(bool redo)
    {
        if (RefuseInSecondaryPane()) return;
        // In the cell being edited, which stays open (user's report: Undo closed it and undid the whole edit).
        if (CellEditor is { } cell)
        {
            if (redo) cell.Redo();
            else cell.Undo();
            return;
        }
        if (ActiveHex is { } hex)
        {
            if (redo) hex.Redo();
            else hex.Undo();
        }
        else if (_diffView is { } diff)
        {
            if (redo) diff.Redo();
            else diff.Undo();
        }
        else if (CanUndoOrRedo(redo))
        {
            if (redo) Editor.Redo();
            else Editor.Undo();
        }
    }

    /// <summary>The heading level of the caret's line (0: not a heading).</summary>
    private int HeadingLevelAtCaret =>
        _markdown?.RenderFor(Editor.Document.GetLineByOffset(Math.Min(Editor.CaretOffset, Editor.Document.TextLength))) is { Kind: MdLineKind.Heading } r ? r.HeadingLevel : 0;

    /// <summary>Commands that apply to the cell editor's text while a table cell is edited (from the menu or toolbar).</summary>
    private static readonly HashSet<string> CellEditorCommands =
        ["md.bold", "md.italic", "md.strike", "md.code", "md.highlight", "md.sub", "md.sup", "md.clearFormat",
            "edit.cut", "edit.copy", "edit.paste", "edit.selectAll", "edit.undo", "edit.redo", "edit.specialChar", "view.whitespace", "view.eol", "view.allChars",
            // Saving keeps the cell being edited open (its text is written into the row first).
            "file.save", "file.saveAll",
            // The command chosen in it decides.
            "help.palette"];

    private void Add(string id, string labelKey, Action execute, string[]? gestures = null, Func<bool>? canExecute = null, Func<bool>? isChecked = null, string? tooltipKey = null, bool isChoice = false)
    {
        if (!AllowedInHex(id))
        {
            var inner = canExecute;
            canExecute = () => _active is not { IsHex: true } && (inner?.Invoke() ?? true);
        }
        if (!AllowedWhileComparing(id))
        {
            var inner = canExecute;
            canExecute = () => !MainEditorOutOfReach && (inner?.Invoke() ?? true);
        }
        var run = execute;
        execute = () => { ErrorReport.LastCommand = id; run(); };
        var cmd = new AppCommand
        {
            Id = id,
            LabelKey = labelKey,
            // Commands handled by the cell editor keep it open.
            Execute = CellEditorCommands.Contains(id) ? execute : () => { CloseCellEditor(); execute(); },
            Gestures = gestures ?? [],
            CanExecute = canExecute,
            IsChecked = isChecked,
            IsChoice = isChoice,
            TooltipKey = tooltipKey,
        };
        _commands[id] = cmd;
        _keyMap.Register(cmd);
    }

    private void ToggleWordDiff()
    {
        if (_diffView is not null) { _diffView.WordMode = !_diffView.WordMode; return; }
        if (_active is not { FilePath: not null } d) return;
        _settings.DiffWordMode = true;
        (InGitRepo ? CompareWithHeadAsync(d) : CompareWithDiskAsync(d)).Watch();
    }

    /// <summary>Copies the selection; in Markdown with its styles closed (no lone markers in the clipboard).</summary>
    private async Task CopyAsync()
    {
        if (ActiveHex is { } hex)
        {
            if (hex.CopyText() is { } copied && Clipboard is { } hexClipboard) await hexClipboard.SetTextAsync(copied);
            return;
        }
        if (_diffView is { } diff)
        {
            diff.ActiveEditor.Copy();
            return;
        }
        // The keyboard in the secondary pane: its selection (in Markdown with its styles closed).
        if (KeyboardInSecondaryPane && _secondaryEditor is { } pane)
        {
            if (_secondaryMarkdown is { } paneView && MarkdownCommands.BalancedSelectionText(pane, paneView) is { } paneText && Clipboard is { } paneClipboard)
                await paneClipboard.SetTextAsync(paneText);
            else pane.Copy();
            return;
        }
        if (CellEditor is { } cell)
        {
            if (cell.SelectionLength > 0 && _cellView is { } view && Clipboard is { } cellClipboard)
                await cellClipboard.SetTextAsync(MarkdownCommands.BalancedSelectionText(cell, view)
                    ?? cell.Document.GetText(cell.SelectionStart, cell.SelectionLength));
            return;
        }
        // Selected table cells (rows, a column, a block): Markdown rows and an HTML table (Word keeps it a table).
        if (Editor.SelectionLength == 0 && SelectedCellBlock() is { } block)
        {
            await CopyCellsAsync(block);
            return;
        }
        // Text selected in a table drawn as a grid: the shown text.
        if (_markdown?.GridSelection.Text is { } shown && Clipboard is { } board)
        {
            await board.SetTextAsync(shown);
            return;
        }
        if (Editor.SelectionLength == 0 && _markdown is { } markdown
            && MarkdownCommands.TableAtCaret(Editor, markdown) is { } location
            && location.Table.Rows[location.Row].Kind != MdLineKind.TableSeparator)
        {
            await CopyCellsAsync(([location.Table.Rows[location.Row].LineIndex + 1], location.Column, location.Column));
            return;
        }
        if (_markdown is { IsCsv: false } && MarkdownCommands.BalancedSelectionText(Editor, _markdown) is { } text && Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
        else Editor.Copy();
    }

    private async Task CutAsync()
    {
        if (RefuseInSecondaryPane()) return;
        if (ActiveHex is { SelectionLength: > 0 } hex)
        {
            await CopyAsync();
            hex.Cut();
            return;
        }
        if (_diffView is { } diff)
        {
            if (CanCut) diff.ActiveEditor.Cut();
            return;
        }
        // The selection in the cell being edited (Cut was off while a cell was edited: user's report).
        if (CellEditor is { } cellEditor)
        {
            if (cellEditor.SelectionLength == 0) return;
            await CopyAsync();
            if (_cellView is not { } cellView || !MarkdownCommands.DeleteSelectionKeepingMarkers(cellEditor, cellView))
                cellEditor.Document.Remove(cellEditor.SelectionStart, cellEditor.SelectionLength);
            return;
        }
        if (Editor.SelectionLength == 0 && !Editor.IsReadOnly && SelectedCellBlock() is { } block)
        {
            await CutCellsAsync(block);
            return;
        }
        if (Editor.SelectionLength == 0 && !Editor.IsReadOnly
            && _markdown is { TablesAsGrid: true, GridSelection.HasSelection: false, CurrentCell: { } cell })
        {
            await CutCellsAsync(([cell.Line], cell.Cell, cell.Cell));
            return;
        }
        if (Editor.SelectionLength == 0 || Editor.IsReadOnly) return;
        if (_markdown is null) { Editor.Cut(); return; }
        await CopyAsync();
        if (!MarkdownCommands.DeleteSelectionKeepingMarkers(Editor, _markdown))
            Editor.Document.Remove(Editor.SelectionStart, Editor.SelectionLength);
    }

    /// <summary>The shortcuts of every command (tests).</summary>
    internal Dictionary<string, string[]> CommandGestures() => _commands.ToDictionary(c => c.Key, c => c.Value.Gestures);

    /// <summary>Runs a command by id (tests).</summary>
    internal void RunCommand(string id) => _commands[id].Execute();
    internal bool IsCommandChecked(string id) => _commands[id].IsChecked?.Invoke() == true;

    /// <summary>Whether a command is enabled now (tests).</summary>
    internal bool CommandCanExecute(string id) => _commands[id].CanExecute?.Invoke() ?? true;

    private void Table(TableCommand c)
    {
        if (_markdown is not { } view) return;
        if (c is TableCommand.DeleteRow or TableCommand.DeleteColumn or TableCommand.DeleteTable)
            ApplyWithCellSelectionUndo(() =>
            {
                if (!DeleteSelectedTableParts(c)) MarkdownCommands.RunTableCommand(Editor, view, c);
            });
        else
            MarkdownCommands.RunTableCommand(Editor, view, c);
    }

    /// <summary>
    /// Shortcuts follow Notepad++ and Visual Studio. Where they disagree, the VS binding is primary and
    /// the Notepad++ one is kept as an alias when it does not collide.
    /// Context-specific bindings (Markdown, tables) are registered first and fall through when not applicable.
    /// </summary>
    private void BuildCommands()
    {
        // Markdown first: they win when applicable.
        Add("md.bold", "Menu.Md.Bold", () => MdStyleToggle("**", MdStyle.Bold), ["Ctrl+B"], () => CanStyle);
        Add("md.italic", "Menu.Md.Italic", () => MdStyleToggle("*", MdStyle.Italic), ["Ctrl+I"], () => CanStyle);
        Add("md.strike", "Menu.Md.Strike", () => MdStyleToggle("~~", MdStyle.Strike), ["Ctrl+Shift+X"], () => CanStyle);
        Add("md.code", "Menu.Md.Code", () => MdStyleToggle("`", MdStyle.Code), ["Ctrl+OemTilde"], () => CanStyle);
        Add("md.highlight", "Menu.Md.Highlight", () => MdStyleToggle("==", MdStyle.Highlight), ["Ctrl+Shift+A"], () => CanStyle, tooltipKey: "Menu.Md.HighlightTip");
        Add("md.sub", "Menu.Md.Subscript", () => MdStyleToggle("~", MdStyle.Subscript), null, () => CanStyle, tooltipKey: "Menu.Md.SubscriptTip");
        Add("md.sup", "Menu.Md.Superscript", () => MdStyleToggle("^", MdStyle.Superscript), null, () => CanStyle, tooltipKey: "Menu.Md.SuperscriptTip");
        Add("md.task", "Menu.Md.Task", () => { if (_markdown is not null) MarkdownCommands.ToggleTask(Editor, _markdown); }, null, () => CanStyle, tooltipKey: "Menu.Md.TaskTip");
        for (int level = 1; level <= 6; level++)
        {
            int l = level;
            Add($"md.h{l}", $"Menu.Md.H{l}", () => MarkdownCommands.SetHeading(Editor, l), [$"Alt+D{l}", $"Ctrl+D{l}"], () => CanStyle, () => HeadingLevelAtCaret == l);
        }
        Add("md.h0", "Menu.Md.H0", () => MarkdownCommands.SetHeading(Editor, 0), null, () => CanStyle, () => InMarkdown && HeadingLevelAtCaret == 0);
        Add("md.raw", "Menu.Md.Raw", ToggleMarkdownRaw, ["Ctrl+Shift+M"],
            () => CanToggleMarkdownRaw, () => CanToggleMarkdownRaw && _settings.MarkdownRaw, tooltipKey: "Menu.Md.RawTip");
        Add("md.image", "Menu.Md.Image", () => InsertImageAsync().Watch(), ["Ctrl+Shift+I"], () => _active?.IsMarkdown == true && !Editor.IsReadOnly, tooltipKey: "Menu.Md.ImageTip");
        Add("md.table.editCell", "Menu.Md.Table.EditCell", EditCellAtCaret, ["F2"], () => InTable && !Editor.IsReadOnly, tooltipKey: "Table.CellEditTip");
        Add("md.table.insert", "Menu.Md.Table.Insert", () => InsertTableAsync().Watch(), ["Ctrl+Shift+T"], () => _active?.IsMarkdown == true && !Editor.IsReadOnly);
        Add("md.table.rowAbove", "Menu.Md.Table.RowAbove", () => Table(TableCommand.InsertRowAbove), ["Ctrl+Shift+Enter"], () => CanEditTable);
        Add("md.table.rowBelow", "Menu.Md.Table.RowBelow", () => Table(TableCommand.InsertRowBelow), ["Ctrl+Enter"], () => CanEditTable);
        Add("md.table.colLeft", "Menu.Md.Table.ColLeft", () => Table(TableCommand.InsertColumnLeft), ["Ctrl+Alt+Left"], () => CanEditTable);
        Add("md.table.colRight", "Menu.Md.Table.ColRight", () => Table(TableCommand.InsertColumnRight), ["Ctrl+Alt+Right"], () => CanEditTable);
        Add("md.table.delRow", "Menu.Md.Table.DeleteRow", () => Table(TableCommand.DeleteRow), ["Ctrl+Alt+Back"],
            CanDeleteTableRow);
        Add("md.table.delCol", "Menu.Md.Table.DeleteColumn", () => Table(TableCommand.DeleteColumn), ["Ctrl+Alt+Delete"], () => CanEditTable);
        Add("md.table.delTable", "Menu.Md.Table.DeleteTable", () => Table(TableCommand.DeleteTable), null, () => InTable && !Editor.IsReadOnly);
        Add("md.table.rowUp", "Menu.Md.Table.RowUp", () => Table(TableCommand.MoveRowUp), ["Alt+Up"], () => CanEditTable);
        Add("md.table.rowDown", "Menu.Md.Table.RowDown", () => Table(TableCommand.MoveRowDown), ["Alt+Down"], () => CanEditTable);
        Add("md.table.colMoveLeft", "Menu.Md.Table.ColMoveLeft", () => Table(TableCommand.MoveColumnLeft), ["Alt+Left"], () => CanEditTable);
        Add("md.table.colMoveRight", "Menu.Md.Table.ColMoveRight", () => Table(TableCommand.MoveColumnRight), ["Alt+Right"], () => CanEditTable);
        Add("md.table.selCol", "Menu.Md.Table.SelectColumn", () => SelectTablePart(column: true), ["Ctrl+Alt+Up"], () => InTable);
        Add("md.table.selRow", "Menu.Md.Table.SelectRow", () => SelectTablePart(column: false), ["Ctrl+Alt+Down"], () => InTable);
        Add("md.table.copyCol", "Menu.Md.Table.CopyColumn", () => CopyTableColumnAsync().Watch(), null, () => InTable);
        Add("md.table.split", "Menu.Md.Table.Split", () => Table(TableCommand.Split), null,
            () => CanEditTable && InMarkdown && MarkdownCommands.TableAtCaret(Editor, _markdown!) is var (_, r, _) && r >= 2, tooltipKey: "Menu.Md.Table.SplitTip");
        Add("csv.header", "Csv.Header", ToggleCsvHeader, null, () => _markdown is { Csv: not null } && _active is not null,
            () => _markdown?.Model.Tables is [{ Syntax: TableSyntax.Csv, HasHeader: true }]);
        Add("csv.nextRow", "Csv.NextRowMenu", NextIrregularCsvRow, null, () => HasCsvIssues);
        Add("csv.repair", "Csv.RepairMenu", RepairCsv, null, () => HasCsvIssues && !Editor.IsReadOnly, tooltipKey: "Csv.RepairTip");
        Add("md.table.format", "Menu.Md.Table.Format", () => Table(TableCommand.FormatInSource), null, () => CanEditTable && InMarkdown);
        // Lists (after the table commands: Ctrl+Enter in a table inserts a row).
        Add("md.list.itemAbove", "Menu.Md.List.ItemAbove", () => { if (_markdown is not null) MarkdownCommands.InsertListItem(Editor, _markdown, after: false); }, ["Ctrl+Shift+Enter"],
            () => InMarkdown && !Editor.IsReadOnly && !InTable && _markdown is { } md && MarkdownCommands.InList(Editor, md));
        Add("md.list.itemBelow", "Menu.Md.List.ItemBelow", () => { if (_markdown is not null) MarkdownCommands.InsertListItem(Editor, _markdown, after: true); }, ["Ctrl+Enter"],
            () => InMarkdown && !Editor.IsReadOnly && !InTable && _markdown is { } md && MarkdownCommands.InList(Editor, md), tooltipKey: "Menu.Md.List.Tip");
        Add("md.list.renumber", "Menu.Md.List.Renumber", () => { if (_markdown is not null) MarkdownCommands.RenumberList(Editor, _markdown); }, null,
            () => InMarkdown && !Editor.IsReadOnly && !InTable && _markdown is { } md && MarkdownCommands.InOrderedList(Editor, md), tooltipKey: "Menu.Md.List.RenumberTip");
        Add("md.clearFormat", "Menu.Md.ClearFormat", ClearFormatting, ["Ctrl+Shift+Space"], () => InMarkdown && !Editor.IsReadOnly, tooltipKey: "Menu.Md.ClearFormatTip");

        // File
        Add("file.new", "Menu.File.New", NewDocument, ["Ctrl+N"]);
        Add("file.open", "Menu.File.Open", () => OpenFilesDialogAsync().Watch(), ["Ctrl+O"]);
        Add("file.openFolder", "Menu.File.OpenFolder", () => OpenFolderDialogAsync().Watch(), null, tooltipKey: "Menu.File.OpenFolderTip");
        Add("file.clone", "Menu.File.Clone", () => CloneAsync().Watch(), null, tooltipKey: "Menu.File.CloneTip");
        Add("file.checkout", "Menu.File.Checkout", () => SvnCheckoutAsync().Watch(), null, tooltipKey: "Menu.File.CheckoutTip");
        Add("file.init", "Menu.File.Init", () => InitRepositoryAsync().Watch(), null, tooltipKey: "Menu.File.InitTip");
        Add("file.openSolution", "Menu.File.OpenSolution", () => OpenSolutionDialogAsync().Watch(), null, tooltipKey: "Menu.File.OpenSolutionTip");
        Add("diff.files", "Menu.Compare.Files", () => CompareFilesDialogAsync().Watch(), null, tooltipKey: "Menu.Compare.FilesTip");
        Add("diff.folders", "Menu.Compare.Folders", () => CompareFoldersDialogAsync().Watch(), null, tooltipKey: "Menu.Compare.FoldersTip");
        // Before "file.reload": the first command that can run takes F5, and while comparing it is this one.
        Add("diff.refresh", "Menu.Compare.Refresh", () => { RefreshDiffAsync().Watch(); CompareFoldersAgain(); }, ["F5"], () => _diffView is not null || _comparePanel is not null, tooltipKey: "Menu.Compare.RefreshTip");
        Add("file.reload", "Menu.File.Reload", () => { if (_active is not null) ReloadAsync(_active, null).Watch(); }, ["F5"],
            () => _active is { FilePath: not null, DiskState: not DiskState.Deleted });
        Add("file.save", "Menu.File.Save", () => { _cellEditCheckpoint?.Invoke(); if (DocumentToSave is { } doc) SaveAsync(doc).Watch(); }, ["Ctrl+S"], () => DocumentToSave is not null);
        Add("file.saveAs", "Menu.File.SaveAs", () => { if (DocumentToSave is { } doc) SaveAsync(doc, saveAs: true).Watch(); }, ["F12", "Ctrl+Alt+S"]);
        Add("file.saveAll", "Menu.File.SaveAll", () => { _cellEditCheckpoint?.Invoke(); SaveAllAsync().Watch(); }, ["Ctrl+Shift+S"], () => _files.Documents.Any(doc => doc.IsDirty));
        Add("file.close", "Menu.File.Close", () => { if (_active is not null) CloseByUser(_active); else CloseDiff(); }, ["Ctrl+W", "Ctrl+F4"],
            () => _active is not null || _diffView is not null);
        Add("file.closeAll", "Menu.File.CloseAll", () => CloseManyAsync(_files.Documents).Watch(), ["Ctrl+Shift+W"]);
        Add("file.closeOthers", "Menu.File.CloseOthers", () => CloseManyAsync(_files.Documents.Where(d => !ReferenceEquals(d, _active))).Watch());
        Add("file.exportPdf", "Export.Pdf", () => ExportAsync(pdf: true).Watch(), ["Ctrl+E"], () => _active is not null);
        Add("file.exportHtml", "Export.Html", () => ExportAsync(pdf: false).Watch(), null, () => _active is not null);
        Add("file.print", "Menu.File.Print", PrintInBrowser, ["Ctrl+P"], () => _active is not null, tooltipKey: "Menu.File.PrintTip");
        Add("file.copyPath", "Menu.File.CopyPath", () => CopyToClipboardAsync(_active?.FilePath).Watch(), null, () => _active?.FilePath is not null);
        Add("file.reveal", "Menu.File.Reveal", () => RevealInFileManager(_active?.FilePath), null, () => _active?.FilePath is not null);
        Add("file.exit", "Menu.File.Exit", Close, ["Alt+F4"]);

        // Edit
        Add("edit.undo", "Menu.Edit.Undo", () => UndoOrRedo(false), ["Ctrl+Z"], () => CanUndoOrRedo(false));
        Add("edit.redo", "Menu.Edit.Redo", () => UndoOrRedo(true), ["Ctrl+Y", "Ctrl+Shift+Z"], () => CanUndoOrRedo(true));
        // Windows also uses Ctrl+Insert, Shift+Delete and Shift+Insert for copy, cut and paste.
        Add("edit.cut", "Menu.Edit.Cut", () => CutAsync().Watch(), ["Ctrl+X", "Shift+Delete"], () => ActiveHex is { } hex ? hex.SelectionLength > 0 : _diffView is not null ? CanCut : CanEditMain && (CellEditor is null || CanCut));
        Add("edit.copy", "Menu.Edit.Copy", () => CopyAsync().Watch(), ["Ctrl+C", "Ctrl+Insert"], () => CanCopy);
        Add("edit.paste", "Menu.Edit.Paste", () => PasteAsync().Watch(), ["Ctrl+V", "Shift+Insert"],
            () => ActiveHex is not null || (_diffView is { } diff ? !diff.ActiveEditor.IsReadOnly : CanEditMain));
        Add("edit.pastePlain", "Menu.Edit.PastePlain", () => PasteTextAsync().Watch(), null,
            () => _diffView is { } diff ? !diff.ActiveEditor.IsReadOnly : CanEditMain, tooltipKey: "Menu.Edit.PastePlainTip");
        Add("edit.selectAll", "Menu.Edit.SelectAll", () =>
        {
            if (ActiveHex is { } hex) hex.SelectAll();
            else (_diffView?.ActiveEditor ?? CellEditor ?? (KeyboardInSecondaryPane ? _secondaryEditor : null) ?? Editor).SelectAll();
        }, ["Ctrl+A"]);
        Add("edit.specialChar", "Menu.Edit.SpecialChar", ShowSpecialCharacters, null, () => !Editor.IsReadOnly && _diffView is null, tooltipKey: "Menu.Edit.SpecialCharTip");
        Add("edit.duplicate", "Menu.Edit.Duplicate", DuplicateLines, ["Ctrl+D"], () => CanEditMain);
        Add("edit.deleteLine", "Menu.Edit.DeleteLine", DeleteLines, ["Ctrl+Shift+L", "Ctrl+L"], () => CanEditMain);
        Add("edit.moveUp", "Menu.Edit.MoveLineUp", () => MoveLines(-1), ["Alt+Up", "Ctrl+Shift+Up"], () => CanEditMain);
        Add("edit.moveDown", "Menu.Edit.MoveLineDown", () => MoveLines(1), ["Alt+Down", "Ctrl+Shift+Down"], () => CanEditMain);
        Add("edit.comment", "Menu.Edit.ToggleComment", () => ToggleComment(null), ["Ctrl+Q", "Ctrl+OemQuestion"], () => CanEditMain);
        Add("edit.commentAdd", "Menu.Edit.Comment", () => ToggleComment(true), ["Ctrl+K, Ctrl+C"], () => CanEditMain);
        Add("edit.commentRemove", "Menu.Edit.Uncomment", () => ToggleComment(false), ["Ctrl+K, Ctrl+U"], () => CanEditMain);
        // Highlight ↔ bold ↔ italic: only the markers of each span change.
        foreach (var from in StyleConversion.Convertible)
            foreach (var to in StyleConversion.Convertible)
            {
                if (from == to) continue;
                var (f, t) = (from, to);
                Add($"edit.convert.{f}{t}", $"Convert.{f}To{t}", () => ConvertStyle(f, t), null, () => InMarkdown && !Editor.IsReadOnly, tooltipKey: "Convert.Tip");
            }
        Add("edit.upper", "Menu.Edit.Upper", () => ChangeCase(upper: true), ["Ctrl+Shift+U"], () => CanEditMain);
        Add("edit.lower", "Menu.Edit.Lower", () => ChangeCase(upper: false), ["Ctrl+U"], () => CanEditMain);
        Add("edit.trimTrailing", "Menu.Edit.TrimTrailing", TrimTrailingWhitespace, null, () => CanEditMain);
        Add("edit.indentToSpaces", "Indent.ConvertToSpaces", () => ConvertIndentationAsync(true).Watch(), null, () => CanEditMain);
        Add("edit.indentToTabs", "Indent.ConvertToTabs", () => ConvertIndentationAsync(false).Watch(), null, () => CanEditMain);
        Add("edit.toCyrillicA", "Cyrillic.ToA", () => ConvertAlphabet(t => Core.Text.PolishCyrillic.ToCyrillic(t, Core.Text.CyrillicVariant.A)), null, () => _active is not null && !Editor.IsReadOnly, tooltipKey: "Cyrillic.Tip");
        Add("edit.toCyrillicB", "Cyrillic.ToB", () => ConvertAlphabet(t => Core.Text.PolishCyrillic.ToCyrillic(t, Core.Text.CyrillicVariant.B)), null, () => _active is not null && !Editor.IsReadOnly, tooltipKey: "Cyrillic.Tip");
        Add("edit.toLatin", "Cyrillic.Polish", () => ConvertAlphabet(Core.Text.PolishCyrillic.ToLatin), null, () => _active is not null && !Editor.IsReadOnly, tooltipKey: "Cyrillic.Tip");
        foreach (var t in Core.Text.Transliteration.All)
        {
            var tr = t;
            Add($"edit.toCyr.{tr.Id}", $"Cyrillic.Lang.{tr.Id}", () => ConvertAlphabet(tr.ToCyrillic), null, () => _active is not null && !Editor.IsReadOnly, tooltipKey: $"Cyrillic.Tip.{tr.Id}");
            Add($"edit.toLat.{tr.Id}", $"Cyrillic.Lang.{tr.Id}", () => ConvertAlphabet(tr.ToLatin), null, () => _active is not null && !Editor.IsReadOnly, tooltipKey: $"Cyrillic.Tip.{tr.Id}");
        }
        Add("view.cyrNone", "Cyrillic.ViewNone", () => SetCyrillicView(null), null, () => _active is not null, isChecked: () => _active?.CyrillicView is null);
        foreach (var cyr in CyrillicViews.Ids)
        {
            string id = cyr;
            Add($"view.cyr.{id}", CyrillicViews.LabelKey(id), () => SetCyrillicView(id), null, () => _active is not null, isChecked: () => _active?.CyrillicView == id);
        }

        // Search
        Add("search.find", "Menu.Search.Find", () => { if (ActiveHex is not null) HexFindAsync().Watch(); else ShowFindBar(replace: false); }, ["Ctrl+F"], () => _active is not null || _diffView is not null);
        Add("search.replace", "Menu.Search.Replace", () => ShowFindBar(replace: true), ["Ctrl+H"], () => CanReplaceInSearchEditor);
        Add("search.findInFiles", "Menu.Search.FindInFiles", () => ShowFilesDialog(), ["Ctrl+Shift+F"]);
        Add("search.replaceInFiles", "Menu.Search.ReplaceInFiles", () => ShowFilesDialog(replace: true), ["Ctrl+Shift+H"]);
        Add("edit.columnHelp", "Menu.Edit.ColumnSelection", () => Dialogs.Info(this, Loc.T("Menu.Edit.ColumnSelection").TrimEnd('…'), Loc.T("Help.ColumnSelection")).Watch());
        Add("edit.eolCrLf", "Menu.Edit.EolCrLf", () => ConvertEol(EolKind.CrLf), null, () => _active is { Version: null }, isChecked: () => _active is { EolMixed: false, Eol: EolKind.CrLf }, tooltipKey: "Menu.Edit.EolTip", isChoice: true);
        Add("edit.eolLf", "Menu.Edit.EolLf", () => ConvertEol(EolKind.Lf), null, () => _active is { Version: null }, isChecked: () => _active is { EolMixed: false, Eol: EolKind.Lf }, tooltipKey: "Menu.Edit.EolTip", isChoice: true);
        Add("edit.eolCr", "Menu.Edit.EolCr", () => ConvertEol(EolKind.Cr), null, () => _active is { Version: null }, isChecked: () => _active is { EolMixed: false, Eol: EolKind.Cr }, tooltipKey: "Menu.Edit.EolTip", isChoice: true);
        Add("search.next", "Menu.Search.FindNext", () => FindNext(forward: true), ["F3"]);
        Add("search.prev", "Menu.Search.FindPrevious", () => FindNext(forward: false), ["Shift+F3"]);
        Add("search.nextSelected", "Menu.Search.FindNextSelected", () => FindSelected(forward: true), ["Ctrl+F3"]);
        Add("search.prevSelected", "Menu.Search.FindPrevSelected", () => FindSelected(forward: false), ["Ctrl+Shift+F3"]);
        Add("search.nextResult", "Menu.Search.NextResult", () => GoToResult(1), ["F4"]);
        Add("search.prevResult", "Menu.Search.PrevResult", () => GoToResult(-1), ["Shift+F4"]);
        Add("search.gotoLine", "Menu.Search.GotoLine", () => GoToLineAsync().Watch(), ["Ctrl+G"]);
        Add("search.brace", "Menu.Search.MatchingBrace", GoToMatchingBrace, ["Ctrl+OemCloseBrackets", "Ctrl+B"]);
        Add("search.bookmark", "Menu.Search.ToggleBookmark", ToggleBookmark, ["Ctrl+F2"]);
        Add("search.nextBookmark", "Menu.Search.NextBookmark", () => GoToBookmark(1), ["F2"]);
        Add("search.prevBookmark", "Menu.Search.PrevBookmark", () => GoToBookmark(-1), ["Shift+F2"]);
        Add("search.clearBookmarks", "Menu.Search.ClearBookmarks", ClearBookmarks);

        // View
        Add("view.hex", "Menu.View.Hex", () =>
        {
            if (_active is { } doc)
                SwitchViewAsync(doc, !doc.IsHex ? EditorDocument.HexSyntax : doc.LooksBinary ? EditorDocument.PlainTextSyntax : null).Watch();
        }, ["Ctrl+Shift+E"], () => _active is { FilePath: not null, DiskState: not DiskState.Deleted }, () => _active?.IsHex == true,
            tooltipKey: "Menu.View.HexTip");
        Add("view.wrap", "Menu.View.WordWrap", ToggleWordWrap, ["Alt+Z"], () => CanToggleWrap,
            isChecked: () => CanToggleWrap && (_active is { IsLarge: false } && _markdown is not { Csv: not null } ? Editor.WordWrap : _settings.WordWrap), tooltipKey: "Menu.View.WordWrapTip");
        Add("view.whitespace", "Menu.View.ShowWhitespace", () => SetWhitespace(!ShowsSpaces, ShowsEndOfLine), null, () => true, () => ShowsSpaces);
        Add("view.eol", "Menu.View.ShowEol", () => SetWhitespace(ShowsSpaces, !ShowsEndOfLine), null, () => true, () => ShowsEndOfLine);
        // The first one is shown in the menu and the tooltip. A Mac's Caps Lock is no key to press with others.
        Add("view.allChars", "Menu.View.ShowAll", ToggleAllCharacters, Shortcuts.IsMac ? ["Ctrl+Shift+D8"] : ["Ctrl+Shift+CapsLock", "Ctrl+Shift+D8"], () => _active is not null || _diffView is not null,
            isChecked: () => ShowsSpaces && ShowsEndOfLine);
        Add("view.lineNumbers", "Menu.View.LineNumbers", ToggleLineNumbers, null, isChecked: () => Editor.ShowLineNumbers);
        Add("view.currentLine", "Menu.View.CurrentLine", ToggleCurrentLine, null, isChecked: () => _settings.HighlightCurrentLine);
        Add("view.sidebar", "Menu.View.Sidebar", ToggleSidebar, ["Ctrl+Shift+B", "Ctrl+Alt+L"], isChecked: () => MainGrid.ColumnDefinitions[0].Width.Value > 0);
        Add("view.results", "Menu.View.Results", ToggleResults, ["Ctrl+Shift+R", "Ctrl+Alt+R"], isChecked: () => ResultsHost.IsVisible);
        Add("view.zoomIn", "Menu.View.ZoomIn", () => ZoomHere(1), ["Ctrl+OemPlus", "Ctrl+Add"]);
        Add("view.zoomOut", "Menu.View.ZoomOut", () => ZoomHere(-1), ["Ctrl+OemMinus", "Ctrl+Subtract"]);
        Add("view.zoomReset", "Menu.View.ZoomReset", () => ZoomHere(0), ["Ctrl+D0", "Ctrl+NumPad0"]);
        Add("view.filter", "Menu.View.FilterFiles", () => { if (SidebarCollapsed) ToggleSidebar(); FilterBox.Focus(); FilterBox.SelectAll(); }, FilterGestures);
        Add("view.goToFile", "Menu.View.GoToFile", () => ShowQuickOpen(), ["Ctrl+Shift+O"]);
        Add("view.nextDoc", "Menu.View.NextDocument", () => CycleVisual(1), ["Ctrl+PageDown"]);
        // Registered after the table commands: in a table Alt+Left/Right move columns, elsewhere they go back/forward.
        Add("nav.back", "Nav.Back", () => NavigateDocuments(back: true), ["Alt+Left"], () => CanNavigate(back: true));
        Add("nav.forward", "Nav.Forward", () => NavigateDocuments(back: false), ["Alt+Right"], () => CanNavigate(back: false));
        Add("view.prevDoc", "Menu.View.PrevDocument", () => CycleVisual(-1), ["Ctrl+PageUp"]);
        Add("view.themeDark", "Menu.View.ThemeDark", () => SetTheme(AppTheme.Dark), null, () => true, () => _settings.Theme == AppTheme.Dark);
        Add("view.themeSystem", "Menu.View.ThemeSystem", () => SetTheme(AppTheme.System), null, () => true, () => _settings.Theme == AppTheme.System);
        Add("view.themeLight", "Menu.View.ThemeLight", () => SetTheme(AppTheme.Light), null, () => true, () => _settings.Theme == AppTheme.Light);

        // Compare / git
        Add("diff.head", "Menu.Compare.WithHead", () =>
        {
            if (_headComparison is not null) CloseDiff();
            else if (_active is { } doc) CompareWithHeadAsync(doc).Watch();
        }, ["Ctrl+Shift+D", "Ctrl+Alt+D"], () => _headComparison is not null || InGitRepo, () => _headComparison is not null);
        Add("diff.disk", "Menu.Compare.WithDisk", () =>
        {
            if (_diskComparison) CloseDiff();
            else if (_active is { } doc) CompareWithDiskAsync(doc).Watch();
        }, null, () => _diskComparison || _active is { FilePath: not null, DiskState: not DiskState.Deleted },
            () => _diskComparison);
        Add("diff.file", "Menu.Compare.WithFile", () => CompareWithFileAsync().Watch(), null, () => _active is not null);
        Add("diff.close", "Menu.Compare.Close", CloseDiff, ["Shift+Escape"], () => _diffView is not null);
        Add("diff.sync", "Diff.SyncScroll", () => { if (_diffView is not null) _diffView.SyncScroll = !_diffView.SyncScroll; }, null,
            () => _diffView is { WordMode: false }, isChecked: () => _diffView is { WordMode: false, SyncScroll: true }, tooltipKey: "Diff.SyncScrollTip");
        // Word diff: switches an open comparison, or opens one (with HEAD in a repository, else with the file on disk).
        Add("diff.words", "Diff.WordMode", ToggleWordDiff, ["Ctrl+F7", "Ctrl+Alt+W"],
            () => _diffView is not null || _active?.FilePath is not null, isChecked: () => _diffView?.WordMode == true, tooltipKey: "Diff.WordModeTip");
        Add("wrap.oneLine", "Wrap.OptionOneLine", () => SetParagraphWrap(Core.Text.WrapMode.OneLine), null, null, () => _settings.ParagraphWrap == Core.Text.WrapMode.OneLine);
        Add("wrap.80", "Wrap.Short80", () => SetParagraphWrap(Core.Text.WrapMode.Width80), null, null, () => _settings.ParagraphWrap == Core.Text.WrapMode.Width80);
        Add("wrap.100", "Wrap.Short100", () => SetParagraphWrap(Core.Text.WrapMode.Width100), null, null, () => _settings.ParagraphWrap == Core.Text.WrapMode.Width100);
        Add("wrap.120", "Wrap.Short120", () => SetParagraphWrap(Core.Text.WrapMode.Width120), null, null, () => _settings.ParagraphWrap == Core.Text.WrapMode.Width120);
        Add("wrap.sentences", "Wrap.OptionSentences", () => SetParagraphWrap(Core.Text.WrapMode.Sentences), null, null, () => _settings.ParagraphWrap == Core.Text.WrapMode.Sentences, tooltipKey: "Wrap.SentencesTip");
        // Splitting the long lines of the whole file (from the status bar's "In the file: …").
        Add("wrap.joinLines", "Wrap.Join", () => { if (_active is not null) WrapLongLines(_active, Core.Text.WrapMode.OneLine); }, null, () => CanEditMain);
        Add("wrap.split80", "Wrap.Split80", () => { if (_active is not null) WrapLongLines(_active, Core.Text.WrapMode.Width80); }, null, () => CanEditMain);
        Add("wrap.split100", "Wrap.Split100", () => { if (_active is not null) WrapLongLines(_active, Core.Text.WrapMode.Width100); }, null, () => CanEditMain);
        Add("wrap.split120", "Wrap.Split120", () => { if (_active is not null) WrapLongLines(_active, Core.Text.WrapMode.Width120); }, null, () => CanEditMain);
        Add("wrap.splitSentences", "Wrap.SplitSentences", () => { if (_active is not null) WrapLongLines(_active, Core.Text.WrapMode.Sentences); }, null, () => CanEditMain);
        Add("wrap.reflow", "Wrap.Reflow", ReflowParagraphs, ["Alt+Q"], () => _active is not null && !Editor.IsReadOnly, tooltipKey: "Wrap.ReflowTip");
        // In the word view too: there the change at the caret goes back (only it, not its whole line).
        Add("diff.whitespace", "Diff.IgnoreWhitespace", ToggleIgnoreWhitespace, null,
            () => _diffView is { Staging: DiffStaging.None }, isChecked: () => _diffView?.IgnoreWhitespace == true, tooltipKey: "Diff.IgnoreWhitespaceTip");
        Add("diff.revert", "Diff.RevertChange", () => _diffView?.RevertCurrentChange(), null,
            () => _diffView is { RightEditable: true, HasCurrentChange: true }, tooltipKey: "Diff.RevertChangeTip");
        // Whole-file operations work in the word view too; single blocks only in the side-by-side one.
        Add("diff.revertAll", "Diff.RevertAll", () => _diffView?.CopyAll(toRight: true), null,
            () => _diffView is { RightEditable: true, HasChanges: true }, tooltipKey: "Diff.RevertAllTip");
        // One key for both: a comparison of the Git tab has one of them. Not Alt+Left, which is Back elsewhere.
        Add("git.stagePart", "Menu.Compare.StagePart", () => _diffView?.RequestPart(), ["Ctrl+Shift+Enter"],
            () => _diffView is { Staging: DiffStaging.Stage, CanTakePart: true }, tooltipKey: "Diff.StageTip");
        Add("git.unstagePart", "Menu.Compare.UnstagePart", () => _diffView?.RequestPart(), ["Ctrl+Shift+Enter"],
            () => _diffView is { Staging: DiffStaging.Unstage, CanTakePart: true }, tooltipKey: "Diff.UnstageTip");
        Add("diff.next", "Menu.Compare.NextChange", () => GoToDiffChange(1), ["F7", "Alt+Down"], () => _diffView?.HasChanges == true || _comparePanel is not null);
        Add("diff.prev", "Menu.Compare.PrevChange", () => GoToDiffChange(-1), ["Shift+F7", "Alt+Up"], () => _diffView?.HasChanges == true || _comparePanel is not null);
        Add("diff.copyRight", "Menu.Compare.CopyRight", () => { if (_diffView is { WordMode: true } words) words.RevertCurrentChange(); else _diffView?.CopyBlock(toRight: true); },
            ["Alt+Right"], () => _diffView is { RightEditable: true, HasCurrentChange: true });
        Add("diff.copyLeft", "Menu.Compare.CopyLeft", () => _diffView?.CopyBlock(toRight: false), ["Alt+Left"],
            () => _diffView is { LeftEditable: true, WordMode: false, HasCurrentChange: true });
        Add("diff.copyAllRight", "Menu.Compare.CopyAllRight", () => _diffView?.CopyAll(toRight: true), null, () => _diffView is { RightEditable: true, HasChanges: true });
        Add("diff.copyAllLeft", "Menu.Compare.CopyAllLeft", () => _diffView?.CopyAll(toRight: false), null, () => _diffView is { LeftEditable: true, HasChanges: true });
        Add("conflict.next", "Conflict.Next", () => GoToConflict(1), ["F8"], () => _conflicts.Count > 0);
        Add("conflict.prev", "Conflict.Prev", () => GoToConflict(-1), ["Shift+F8"], () => _conflicts.Count > 0);
        Add("conflict.current", "Conflict.AcceptCurrent", () => ResolveConflict(ConflictChoice.Current), null, () => _conflicts.Count > 0, tooltipKey: "Conflict.AcceptCurrentTip");
        Add("conflict.incoming", "Conflict.AcceptIncoming", () => ResolveConflict(ConflictChoice.Incoming), null, () => _conflicts.Count > 0, tooltipKey: "Conflict.AcceptIncomingTip");
        Add("conflict.both", "Conflict.AcceptBoth", () => ResolveConflict(ConflictChoice.Both), null, () => _conflicts.Count > 0);
        Add("git.log", "Menu.Compare.History", ToggleHistory, ["Ctrl+Shift+Y", "Ctrl+Alt+H"],
            () => InGitRepo || HistoryShown, isChecked: () => HistoryShown);
        Add("git.repoLog", "Git.RepoLog", () => { if (_active?.FilePath is { } p && Repositories.FindRoot(p) is { } root) ShowLog(root); }, null, () => InGitRepo);
        Add("git.fileRepoLog", "Git.FileRepoLog", () =>
        {
            if (_active?.FilePath is { } p && Repositories.FindRoot(p) is { } root)
                ShowLog(root, GitService.RelativePath(root, p));
        }, null, () => InGitRepo);
        Add("git.blame", "Git.Blame", ToggleBlame, null, () => BlameOn || InGitRepo, () => BlameOn);

        // Settings / help
        Add("settings.open", "Menu.Settings.Open", () => ShowSettingsAsync().Watch());
        Add("settings.indent", "Menu.Settings.Indent", () => ShowIndentationSettingsAsync().Watch());
        Add("settings.autoReload", "Menu.Settings.AutoReload", () => _settings.AutoReloadUnmodified = !_settings.AutoReloadUnmodified, null, () => true, () => _settings.AutoReloadUnmodified);
        Add("help.intro", "Menu.Help.Intro", ShowQuickStart);
        Add("help.palette", "Menu.Help.Palette", ShowCommandPalette, [QuickStartWindow.CommandPaletteGesture], tooltipKey: "Menu.Help.PaletteTip");
        Add("help.shortcuts", "Menu.Help.Shortcuts", ShowShortcuts, ["F1"]);
        Add("file.console", "Menu.File.Console", () => OpenConsole(_active?.DirectoryPath), null, () => _active?.FilePath is not null);
        Add("view.filesPanel", "Menu.View.FilesPanel", () => ShowSideTab(FilesListTab), ["Ctrl+Alt+E"]); // Ctrl+Shift+E is the hex view
        Add("view.gitPanel", "Menu.View.GitPanel", () => ShowSideTab(GitTab), ["Ctrl+Shift+G", "Ctrl+Alt+G"]);
        Add("view.map", "Menu.View.DocumentMap", () => ShowSideTab(MapTab), ["Ctrl+Shift+J", "Ctrl+Alt+M"]);
        Add("view.outline", "Menu.View.Outline", () => ShowSideTab(OutlineTab), tooltipKey: "Side.OutlineTip");
        Add("view.preview", "Menu.View.Preview", TogglePreview, ["Ctrl+Shift+V"], () => PreviewVisible || _active is not null,
            isChecked: () => PreviewVisible, tooltipKey: "Menu.View.PreviewTip");
        Add("view.secondary", "Menu.View.Secondary", ToggleSecondaryPane, null, () => _active is not null,
            isChecked: () => _secondaryEditor is not null);
        Add("view.swapPanes", "Menu.View.SwapPanes", SwapSplitEditors, null, () => _secondaryEditor is not null && _active is not null);
        Add("view.fileSizes", "Menu.View.FileSizes", ToggleFileSizes, isChecked: () => _settings.ShowFileSizes);
        Add("view.changedLines", "Menu.View.ChangedLines", ToggleChangedLines, isChecked: () => _settings.ShowChangedLines);
        Add("view.tabs", "Menu.View.Tabs", ToggleDocumentTabs, isChecked: () => _settings.ShowDocumentTabs);
        Add("view.splitDirection", "Menu.View.SplitDirection", () => SetSplitStacked(!_settings.SplitStacked), null, () => SplitVisible,
            tooltipKey: "Menu.View.SplitDirectionTip");
        Add("view.splitAcross", "Menu.View.SplitAcross", () => SetSplitStacked(false), null, isChecked: () => !_settings.SplitStacked);
        Add("view.splitStacked", "Menu.View.SplitStacked", () => SetSplitStacked(true), null, isChecked: () => _settings.SplitStacked);
        foreach (var (scale, name) in new[] { (ImageScale.Large, "Large"), (ImageScale.Medium, "Medium"), (ImageScale.Small, "Small"), (ImageScale.Thumbnail, "Thumbnail") })
            Add("view.images" + name, "Menu.View.Images" + name, () => SetImageScale(scale), null, isChecked: () => _settings.ImageScale == scale);
        Add("help.about", "Menu.Help.About", () => Dialogs.Info(this, AppInfo.Name,
            Loc.T("About.Text", typeof(App).Assembly.GetName().Version?.ToString(3) ?? "")
            + "\n\n© Michał Czardybon\nGNU General Public License v3.0").Watch());

        _keyMap.ChordStateChanged += chord => StatusMessage.Text = chord is null ? "" : Loc.T("Status.Chord", chord);
    }

    /// <summary>A menu item for a command. Tracked items follow the command's enabled/checked state.</summary>
    private MenuItem Item(string id, bool track = true)
    {
        var cmd = _commands[id];
        var item = new MenuItem { Header = cmd.Label };
        _menuCommands.Add(item, cmd);
        if (cmd.TooltipKey is { } tip) ToolTip.SetTip(item, Loc.T(tip));
        if (cmd.CanExecute is not null)
        {
            item.IsEnabled = cmd.CanExecute();
            if (track) _enablableItems.Add((item, cmd));
        }
        if (cmd.GestureText is { } g)
        {
            try { item.InputGesture = Shortcuts.ForSystem(KeyGesture.Parse(g.Split(',')[0].Trim())); }
            catch (ArgumentException) { }
            if (g.Contains(',')) item.InputGesture = null;
            if (g.Contains(',')) item.Header = $"{cmd.Label}\t{ShortcutsPopup.Pretty(g)}";
        }
        item.Click += (_, _) =>
        {
            if (cmd.CanExecute?.Invoke() ?? true) cmd.Execute();
            RefreshCommandStates();
        };
        if (cmd.IsChecked is not null)
        {
            item.ToggleType = cmd.IsChoice ? MenuItemToggleType.Radio : MenuItemToggleType.CheckBox;
            item.IsChecked = cmd.IsChecked();
            if (track) _checkableItems.Add((item, cmd));
        }
        return item;
    }

    /// <summary>
    /// The menus with their commands, for the list of shortcuts. <b>Why from the menus:</b> the list guessed the menu from
    /// the command's id and showed Back, Forward and the conflict keys under Help.
    /// </summary>
    internal List<MenuCommand> CommandsByMenu()
    {
        var result = new List<MenuCommand>();
        foreach (var top in MainMenu.Items.OfType<MenuItem>()) Collect(top, (string)top.Header!, (string)top.Header!);
        return result;

        void Collect(MenuItem menu, string name, string path)
        {
            foreach (var item in menu.Items.OfType<MenuItem>())
            {
                if (_menuCommands.TryGetValue(item, out var command)) result.Add(new MenuCommand(name, path, command));
                else Collect(item, name, path + " › " + item.Header);
            }
        }
    }

    /// <summary>The files list's filter; on macOS Cmd+Shift+P finds a command (<see cref="QuickStartWindow.CommandPaletteGesture"/>).</summary>
    private static string[] FilterGestures => Shortcuts.IsMac ? ["Ctrl+Alt+F"] : ["Ctrl+Shift+P", "Ctrl+Alt+F"];

    /// <summary>"Filter (Ctrl+Shift+P)": what the empty filter box says.</summary>
    internal static string FilterHint => Loc.T("Panel.Filter", ShortcutsPopup.Pretty(FilterGestures[0]));

    private CommandPalette? _palette;

    /// <summary>The list of commands (tests).</summary>
    internal CommandPalette? CommandList => _palette;

    private void ShowCommandPalette()
    {
        var before = FocusManager?.GetFocusedElement();
        if (_palette is null)
        {
            _palette = new CommandPalette(MainGrid, command =>
            {
                // The keyboard goes back first: commands act where it is (the editor, a cell, the secondary pane).
                if (_paletteFrom is { } from) from.Focus();
                else FocusEditor();
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (command.CanExecute?.Invoke() ?? true) command.Execute();
                    RefreshCommandStates();
                });
            });
            EditorHost.Children.Add(_palette.Popup);
        }
        _paletteFrom = before is Visual v && ReferenceEquals(TopLevel.GetTopLevel(v), this) && before is not MenuItem ? before : null;
        _palette.Show(CommandsByMenu());
    }

    private IInputElement? _paletteFrom;

    private static MenuItem Sub(string labelKey, params object[] items)
    {
        var m = new MenuItem { Header = Loc.T(labelKey) };
        foreach (var i in items) m.Items.Add(i);
        return m;
    }

    private static Separator Sep() => new();

    /// <summary>
    /// macOS: the menu in the bar at the top of the screen, a mirror of the window's menu, which is hidden (the
    /// program's own menu: <see cref="MacMenu.ProgramMenu"/>).
    /// </summary>
    private void UseMacMenu()
    {
        NativeMenu.SetMenu(this, MacMenu.Mirror(MainMenu, item => _menuCommands.TryGetValue(item, out var cmd) && DoneInTextBox(cmd.Id)));
        MainMenu.IsVisible = false;
    }

    /// <summary>The commands of the menu items (<see cref="Item"/>).</summary>
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<MenuItem, AppCommand> _menuCommands = [];

    /// <summary>
    /// macOS runs a shortcut from its menu, before the window's keys: in a text box (the find bar, the filter) Cmd+X
    /// would cut from the document behind it and Cmd+D duplicate its line. As with the keys elsewhere
    /// (<see cref="ActsOnTheEditorsText"/>), the clipboard and undo act in the box, the editor's other commands not at all.
    /// </summary>
    private bool DoneInTextBox(string id)
    {
        if (FocusManager?.GetFocusedElement() is not TextBox box) return false;
        switch (id)
        {
            case "edit.cut": box.Cut(); return true;
            case "edit.copy": box.Copy(); return true;
            case "edit.paste" or "edit.pastePlain": box.Paste(); return true;
            case "edit.selectAll": box.SelectAll(); return true;
            case "edit.undo": box.Undo(); return true;
            case "edit.redo": box.Redo(); return true;
            default: return ActsOnTheEditorsText(id);
        }
    }

    private void BuildMenu()
    {
        _recentMenu = new MenuItem { Header = Loc.T("Menu.File.Recent"), Tag = MacMenu.SubmenuTag };
        _recentMenu.SetValue(AccessKeys.NoneProperty, true);
        RebuildRecentMenu();

        var encodingMenu = new MenuItem { Header = Loc.T("Menu.Encoding") };
        // SubmenuOpened bubbles up from nested submenus; rebuilding then would close the submenu being opened.
        encodingMenu.SubmenuOpened += (_, e) => { if (ReferenceEquals(e.Source, encodingMenu)) FillEncodingMenu(encodingMenu); };
        encodingMenu.Items.Add(new MenuItem { Header = "…" });

        MainMenu.Items.Add(Sub("Menu.File",
            Item("file.new"), Item("file.open"), Item("file.openFolder"), Item("file.openSolution"), _recentMenu, Item("file.reload"), Sep(),
            Item("file.clone"), Item("file.checkout"), Item("file.init"), Sep(),
            Item("file.save"), Item("file.saveAs"), Item("file.saveAll"), Sep(),
            Item("file.exportPdf"), Item("file.exportHtml"), Item("file.print"), Sep(),
            Item("file.close"), Item("file.closeOthers"), Item("file.closeAll"), Sep(),
            Item("file.copyPath"), Item("file.reveal"), Item("file.console"), Sep(),
            Item("file.exit")));

        MainMenu.Items.Add(Sub("Menu.Edit",
            Item("edit.undo"), Item("edit.redo"), Sep(),
            Item("edit.cut"), Item("edit.copy"), Item("edit.paste"), Item("edit.pastePlain"), Item("edit.selectAll"), Sep(),
            Item("edit.specialChar"), Sep(),
            Sub("Menu.Edit.Lines", Item("edit.duplicate"), Item("edit.deleteLine"), Item("edit.moveUp"), Item("edit.moveDown"), Item("edit.trimTrailing")),
            Sub("Menu.Edit.Comments", Item("edit.comment"), Item("edit.commentAdd"), Item("edit.commentRemove")),
            Sub("Menu.Edit.Case", Item("edit.upper"), Item("edit.lower")),
            Sub("Convert.Menu", [.. StyleConversion.Convertible.SelectMany(f => StyleConversion.Convertible.Where(t => t != f).Select(t => (object)Item($"edit.convert.{f}{t}")))]),
            Sub("Menu.Edit.Indentation", Item("edit.indentToSpaces"), Item("edit.indentToTabs")),
            Sub("Menu.Edit.Eol", [.. EolItems(track: true)]),
            Sub("Wrap.Menu", Item("wrap.oneLine"), Item("wrap.80"), Item("wrap.100"), Item("wrap.120"), Item("wrap.sentences"), Sep(), Item("wrap.reflow"), Sep(),
                Item("wrap.joinLines"), Item("wrap.split80"), Item("wrap.split100"), Item("wrap.split120"), Item("wrap.splitSentences")),
            Sub("Cyrillic.Menu",
                Sub("Cyrillic.ToCyrillicMenu", Item("edit.toCyr.ru"), Item("edit.toCyr.uk"), Item("edit.toCyr.sr"), Item("edit.toCyr.isv"),
                    Item("edit.toCyrillicA"), Item("edit.toCyrillicB")),
                Sub("Cyrillic.ToLatinMenu", Item("edit.toLat.ru"), Item("edit.toLat.uk"), Item("edit.toLat.sr"), Item("edit.toLat.isv"),
                    Item("edit.toLatin"))),
            Sep(),
            Item("edit.columnHelp")));

        MainMenu.Items.Add(Sub("Menu.Search",
            Item("search.find"), Item("search.replace"), Sep(),
            Item("search.findInFiles"), Item("search.replaceInFiles"), Sep(),
            Item("search.next"), Item("search.prev"), Item("search.nextSelected"), Item("search.prevSelected"), Sep(),
            Item("search.nextResult"), Item("search.prevResult"), Sep(),
            Item("search.brace")));

        MainMenu.Items.Add(Sub("Menu.View",
            Item("view.wrap"), Item("md.raw"), Item("view.hex"), Sep(),
            Item("view.whitespace"), Item("view.eol"), Item("view.allChars"), Sep(),
            Item("view.lineNumbers"), Item("view.currentLine"), Sep(),
            Item("view.sidebar"), Item("view.filesPanel"), Item("view.gitPanel"), Item("view.map"), Item("view.outline"), Item("view.tabs"), Item("view.fileSizes"), Item("view.changedLines"), Item("view.preview"),
            Item("view.secondary"), Item("view.swapPanes"),
            Sub("Menu.View.SplitDirection", Item("view.splitAcross"), Item("view.splitStacked")),
            Sub("Menu.View.Images", Item("view.imagesLarge"), Item("view.imagesMedium"), Item("view.imagesSmall"), Item("view.imagesThumbnail")),
            Item("view.results"), Sep(),
            Item("view.zoomIn"), Item("view.zoomOut"), Item("view.zoomReset"), Sep(),
            Sub("Menu.View.Theme", Item("view.themeDark"), Item("view.themeSystem"), Item("view.themeLight"))));

        // Going to another document or place: they made View a list of thirty items.
        MainMenu.Items.Add(Sub("Menu.Navigate",
            Item("nav.back"), Item("nav.forward"), Sep(),
            Item("view.goToFile"), Item("view.filter"), Item("view.nextDoc"), Item("view.prevDoc"), Sep(),
            Item("search.gotoLine"),
            Sub("Menu.Search.Bookmarks", Item("search.bookmark"), Item("search.nextBookmark"), Item("search.prevBookmark"), Item("search.clearBookmarks"))));

        MainMenu.Items.Add(encodingMenu);

        // Markdown: styles, the heading levels in place (no submenu), lists and images. Tables have a menu of their
        // own (one click less to reach them); the plain-text view of Markdown is in View.
        MainMenu.Items.Add(Sub("Menu.Markdown",
            Item("md.bold"), Item("md.italic"), Item("md.strike"), Item("md.code"), Item("md.highlight"), Item("md.sub"), Item("md.sup"), Item("md.clearFormat"), Sep(),
            Item("md.h0"), Item("md.h1"), Item("md.h2"), Item("md.h3"), Item("md.h4"), Item("md.h5"), Item("md.h6"), Sep(),
            Item("md.task"), Item("md.list.itemAbove"), Item("md.list.itemBelow"), Item("md.list.renumber"), Item("md.image")));

        MainMenu.Items.Add(Sub("Menu.Md.Table",
            Item("md.table.insert"), Item("md.table.editCell"), Sep(),
            Item("md.table.rowAbove"), Item("md.table.rowBelow"), Item("md.table.colLeft"), Item("md.table.colRight"), Sep(),
            Item("md.table.delRow"), Item("md.table.delCol"), Item("md.table.delTable"), Sep(),
            Item("md.table.rowUp"), Item("md.table.rowDown"), Item("md.table.colMoveLeft"), Item("md.table.colMoveRight"), Sep(),
            Item("md.table.selCol"), Item("md.table.selRow"), Item("md.table.copyCol"), Sep(),
            Item("md.table.split"), Item("md.table.format"), Sep(), Item("csv.header"), Item("csv.nextRow"), Item("csv.repair")));

        MainMenu.Items.Add(Sub("Menu.Compare",
            Item("diff.files"), Item("diff.folders"), Sep(),
            Item("diff.head"), Item("diff.disk"), Item("diff.file"), Sep(),
            Item("diff.next"), Item("diff.prev"), Item("diff.words"), Item("diff.whitespace"), Item("diff.refresh"), Sep(),
            Item("diff.copyRight"), Item("diff.copyLeft"), Item("diff.copyAllRight"), Item("diff.copyAllLeft"), Sep(),
            Item("git.stagePart"), Item("git.unstagePart"), Sep(),
            Item("diff.close"), Sep(),
            _conflictsMenu = Sub("Menu.Compare.Conflicts", Item("conflict.next"), Item("conflict.prev"), Sep(),
                Item("conflict.current"), Item("conflict.incoming"), Item("conflict.both")), Sep(),
            Item("git.log"), Item("git.repoLog"), Item("git.fileRepoLog"), Item("git.blame")));

        MainMenu.Items.Add(Sub("Menu.Settings", Item("settings.open"), Item("settings.indent"), Item("settings.autoReload")));
        MainMenu.Items.Add(Sub("Menu.Help", Item("help.intro"), Item("help.palette"), Item("help.shortcuts"), Item("help.about")));
        AccessKeys.MarkItems(MainMenu, _keyMap.AltLetters);

        foreach (var top in MainMenu.Items.OfType<MenuItem>())
            top.SubmenuOpened += (_, e) => { if (ReferenceEquals(e.Source, top)) RefreshCommandStates(); };
    }

    // Formats shown directly in "Display as"; the rest are under "All formats".
    private static readonly string[] CommonSyntaxes =
        ["csharp", "cpp", "c", "java", "javascript", "typescript", "python", "go", "rust", "html", "xml", "css", "json", "yaml", "sql", "powershell", "shellscript", "bat", "ini", "avcode"];

    /// <summary>"Display as ›" submenu for a document: automatic, plain text, Markdown, common languages, all languages.</summary>
    private MenuItem BuildDisplayAsMenu(EditorDocument doc)
    {
        var menu = new MenuItem { Header = Loc.T("Panel.DisplayAs") };
        MenuItem Choice(string header, string? syntax)
        {
            bool current = doc.SyntaxOverride == syntax;
            var mi = new MenuItem { Header = header, Icon = current ? new TextBlock { Text = "✓" } : null };
            mi.Click += (_, _) => SetSyntax(doc, syntax);
            return mi;
        }
        menu.Items.Add(Choice(Loc.T("Menu.Language.Auto"), null));
        menu.Items.Add(new Separator());
        menu.Items.Add(Choice(Loc.T("Syntax.PlainText"), EditorDocument.PlainTextSyntax));
        menu.Items.Add(Choice("Markdown", EditorDocument.MarkdownSyntax));
        menu.Items.Add(Choice("CSV", EditorDocument.CsvSyntax));
        menu.Items.Add(Choice("Hex", EditorDocument.HexSyntax));
        menu.Items.Add(new Separator());
        var languages = _textMateRegistry.GetAvailableLanguages()
            .Where(l => l.Aliases is { Count: > 0 } && l.Id != "markdown")
            .OrderBy(l => l.Aliases![0], StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var id in CommonSyntaxes)
            if (languages.FirstOrDefault(l => l.Id == id) is { } l) menu.Items.Add(Choice(l.Aliases![0], l.Id));
        var all = new MenuItem { Header = Loc.T("Panel.AllFormats") };
        foreach (var group in languages.GroupBy(l => char.ToUpperInvariant(l.Aliases![0][0])))
        {
            var sub = new MenuItem { Header = group.Key.ToString() };
            foreach (var l in group) sub.Items.Add(Choice(l.Aliases![0], l.Id));
            all.Items.Add(sub);
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(all);
        return menu;
    }

    /// <summary>
    /// The line endings a document can have, the current ones marked: in the Edit and Encoding menus and the status bar's.
    /// Named as states, not "Convert to…": a command's name with a check mark was taken for a setting.
    /// </summary>
    private IEnumerable<MenuItem> EolItems(bool track) => new[] { "edit.eolCrLf", "edit.eolLf", "edit.eolCr" }.Select(id => Item(id, track));

    private void FillEncodingMenu(MenuItem menu)
    {
        menu.Items.Clear();
        foreach (var i in BuildEncodingItems(reopen: false)) menu.Items.Add(i);
        menu.Items.Add(new Separator());
        var view = new MenuItem { Header = Loc.T("Cyrillic.ViewMenu") };
        view.Items.Add(Item("view.cyrNone", track: false));
        view.Items.Add(new Separator());
        foreach (var id in CyrillicViews.Ids) view.Items.Add(Item($"view.cyr.{id}", track: false));
        menu.Items.Add(view);
        menu.Items.Add(new Separator());
        var eol = new MenuItem { Header = Loc.T("Menu.Encoding.Eol") };
        foreach (var item in EolItems(track: false)) eol.Items.Add(item);
        menu.Items.Add(eol);
    }

    private void RebuildRecentMenu()
    {
        if (_recentMenu is null) return;
        _recentMenu.Items.Clear();
        var recent = _settings.RecentFiles.Take(20).ToList();
        var duplicateNames = recent.GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in recent)
        {
            var p = path;
            string name = Path.GetFileName(path);
            // Same name in two folders: add the parent folder so the entries can be told apart.
            if (duplicateNames.Contains(name) && Path.GetFileName(Path.GetDirectoryName(path)) is { Length: > 0 } parent)
                name += $"  ({parent})";
            var item = new MenuItem { Header = name };
            ToolTip.SetTip(item, path);
            item.Click += (_, _) => OpenFileByUserAsync(p).Watch();
            _recentMenu.Items.Add(item);
        }
        _recentMenu.IsEnabled = _recentMenu.Items.Count > 0;
    }

    private void RefreshCommandStates()
    {
        foreach (var (item, cmd) in _checkableItems) item.IsChecked = cmd.IsChecked!();
        foreach (var (item, cmd) in _enablableItems) item.IsEnabled = cmd.CanExecute!();
        if (_conflictsMenu is not null) _conflictsMenu.IsEnabled = InGitRepo || _conflicts.Count > 0;
        RefreshToolbarStates();
    }

    private void RefreshToolbarStates()
    {
        // The status bar's conversions of the file, as the editing commands, wait for the comparison to close.
        if (_wrapCombo is not null) _wrapCombo.IsEnabled = _diffView is null;
        if (_wrapButton is not null) _wrapButton.IsEnabled = _diffView is null;
        StatusEol.IsEnabled = StatusEncoding.IsEnabled = _diffView is null;
        if (_splitButton is { Content: PathIcon icon })
        {
            // It shows how the window is divided now; a click changes it.
            icon.Data = (Geometry)this.FindResource(_settings.SplitStacked ? "IconSplitStacked" : "IconSplitAcross")!;
            ToolTip.SetTip(_splitButton, Loc.T("Menu.View.SplitDirection") + ": " + Loc.T(_settings.SplitStacked ? "Menu.View.SplitStacked" : "Menu.View.SplitAcross")
                + Environment.NewLine + Loc.T("Menu.View.SplitDirectionTip"));
        }
        foreach (var (button, cmd) in _toolButtons)
            button.IsEnabled = CanUseTool(cmd);
        foreach (var (button, cmd) in _toggleButtons)
        {
            button.IsChecked = cmd.IsChecked!();
            button.IsEnabled = CanUseTool(cmd);
        }
    }

    // Keep the cut shortcut routed through CutAsync even without a selection, where it deliberately does nothing.
    private bool CanUseTool(AppCommand cmd) => cmd.Id == "edit.cut" ? CanCut : cmd.CanExecute?.Invoke() ?? true;

    private static string Tip(AppCommand cmd)
    {
        string tip = cmd.GestureText is null ? cmd.Label : $"{cmd.Label} ({ShortcutsPopup.Pretty(cmd.GestureText)})";
        return cmd.TooltipKey is { } key ? tip + Environment.NewLine + Loc.T(key) : tip;
    }

    private void ExecuteTool(AppCommand command)
    {
        if (!CanUseTool(command))
        {
            RefreshToolbarStates();
            return;
        }
        command.Execute();
        if (command.Id is not ("search.find" or "search.replace")) FocusEditor();
        RefreshCommandStates();
    }

    private void BuildToolbar()
    {
        // Flat icons with a muted color per group (files blue, folders amber, editing gray, history violet…).
        PathIcon Icon(string icon, string brush) =>
            new PathIcon { Data = (Geometry)this.FindResource(icon)! }.Res(PathIcon.ForegroundProperty, brush);
        void Btn(string id, string icon, string brush = "IconGrayBrush")
        {
            var cmd = _commands[id];
            var b = new Button { Classes = { "tool" }, Content = Icon(icon, brush), Tag = id };
            ToolTip.SetTip(b, Tip(cmd));
            b.Click += (_, _) => ExecuteTool(cmd);
            if (cmd.CanExecute is not null) _toolButtons.Add((b, cmd));
            Toolbar.Children.Add(b);
        }
        void Toggle(string id, string icon, string brush = "IconGrayBrush")
        {
            var cmd = _commands[id];
            var b = new ToggleButton { Classes = { "tool" }, Content = Icon(icon, brush), Tag = id };
            ToolTip.SetTip(b, Tip(cmd));
            b.IsChecked = cmd.IsChecked!();
            b.Click += (_, _) => ExecuteTool(cmd);
            _toggleButtons.Add((b, cmd));
            Toolbar.Children.Add(b);
        }
        void S() => Toolbar.Children.Add(new Border { Classes = { "separator" } });

        Btn("file.new", "IconNew", "IconBlueBrush");
        Btn("file.open", "IconOpen", "IconAmberBrush");
        Btn("file.save", "IconSave", "IconBlueBrush");
        Btn("file.saveAll", "IconSaveAll", "IconBlueBrush");
        Btn("file.reload", "IconReload", "IconTealBrush");
        Btn("file.close", "IconClose", "IconRedBrush");
        S();
        Btn("edit.cut", "IconCut");
        Btn("edit.copy", "IconCopy");
        Btn("edit.paste", "IconPaste", "IconAmberBrush");
        S();
        Btn("edit.undo", "IconUndo", "IconVioletBrush");
        Btn("edit.redo", "IconRedo", "IconVioletBrush");
        S();
        Btn("search.find", "IconFind", "IconTealBrush");
        Btn("search.replace", "IconReplace", "IconTealBrush");
        S();
        Toggle("view.wrap", "IconWrap");
        Toggle("md.raw", "IconMarkdown", "IconBlueBrush");
        Toggle("view.preview", "IconHtmlPreview", "IconBlueBrush");
        Btn("view.splitDirection", "IconSplitAcross", "IconBlueBrush");
        _splitButton = (Button)Toolbar.Children[^1];
        Toggle("view.allChars", "IconWhitespace");
        BuildParagraphTools(S);
        S();
        Toggle("diff.head", "IconDiff", "IconGreenBrush");
        Toggle("diff.disk", "IconDiffDisk", "IconBlueBrush");
        Toggle("diff.words", "IconWordDiff", "IconAmberBrush");
        Toggle("git.log", "IconHistory", "IconVioletBrush");

        // Caret in a Markdown table: table operations.
        int tableStart = Toolbar.Children.Count;
        S();
        Btn("md.table.rowAbove", "IconTableRowAbove", "IconBlueBrush");
        Btn("md.table.rowBelow", "IconTableRowBelow", "IconBlueBrush");
        Btn("md.table.colLeft", "IconTableColLeft", "IconBlueBrush");
        Btn("md.table.colRight", "IconTableColRight", "IconBlueBrush");
        Btn("md.table.delRow", "IconTableDelRow", "IconRedBrush");
        Btn("md.table.delCol", "IconTableDelCol", "IconRedBrush");
        Btn("md.table.format", "IconTableFormat", "IconTealBrush");
        _tableTools = Toolbar.Children.Skip(tableStart).OfType<Control>().ToList();
        UpdateTableTools();

        // While comparing: navigation, revert/copy and sync. Reverting applies against a base version, copying between two files.
        int diffStart = Toolbar.Children.Count;
        S();
        Btn("diff.prev", "IconPrevChange", "IconTealBrush");
        Btn("diff.next", "IconNextChange", "IconTealBrush");
        int revertStart = Toolbar.Children.Count;
        Btn("diff.revert", "IconRevert", "IconVioletBrush");
        Btn("diff.revertAll", "IconRevertAll", "IconVioletBrush");
        int copyStart = Toolbar.Children.Count;
        Btn("diff.copyLeft", "IconCopyLeft", "IconBlueBrush");
        Btn("diff.copyRight", "IconCopyRight", "IconBlueBrush");
        Btn("diff.copyAllLeft", "IconCopyAllLeft", "IconBlueBrush");
        Btn("diff.copyAllRight", "IconCopyAllRight", "IconBlueBrush");
        int copyEnd = Toolbar.Children.Count;
        Toggle("diff.sync", "IconSync", "IconGreenBrush");
        Btn("diff.refresh", "IconReload", "IconTealBrush");
        Btn("diff.close", "IconClose", "IconRedBrush");
        _diffTools = Toolbar.Children.Skip(diffStart).OfType<Control>().ToList();
        _diffRevertTools = Toolbar.Children.Skip(revertStart).Take(copyStart - revertStart).OfType<Control>().ToList();
        _diffCopyTools = Toolbar.Children.Skip(copyStart).Take(copyEnd - copyStart).OfType<Control>().ToList();
        UpdateDiffTools();
    }

    /// <summary>The menu of a file: its row in the list, or its tab.</summary>
    private ContextMenu BuildFileContextMenu(Func<EditorDocument?> file)
    {
        var menu = new ContextMenu();
        menu.Opening += (_, e) =>
        {
            menu.Items.Clear();
            if (file() is not { } doc) { e.Cancel = true; return; } // an empty menu shows as a thin line
            MenuItem M(string key, Action a, bool enabled = true)
            {
                var mi = new MenuItem { Header = Loc.T(key), IsEnabled = enabled };
                mi.Click += (_, _) => a();
                return mi;
            }
            bool hasPath = doc.FilePath is not null;
            menu.Items.Add(M("Panel.OpenSecondary", () => OpenSecondaryPane(doc)));
            menu.Items.Add(M("Menu.File.Save", () => SaveAsync(doc).Watch()));
            menu.Items.Add(M("Menu.File.Reload", () => ReloadAsync(doc, null).Watch(), hasPath));
            menu.Items.Add(M("Panel.RenameFile", () => RenameFileFromPanelAsync(doc).Watch(), hasPath));
            menu.Items.Add(M("Panel.DeleteFile", () => DeleteFilesAsync([doc.FilePath!]).Watch(), hasPath && File.Exists(doc.FilePath)));
            menu.Items.Add(M("Menu.File.Close", () => CloseByUser(doc)));
            menu.Items.Add(M("Menu.File.CloseOthers", () => CloseManyAsync(_files.Documents.Where(d => !ReferenceEquals(d, doc))).Watch()));
            menu.Items.Add(new Separator());
            menu.Items.Add(BuildDisplayAsMenu(doc));
            menu.Items.Add(new Separator());
            menu.Items.Add(M(doc.Pinned ? "Panel.Unpin" : "Panel.Pin", () => { doc.Pinned = !doc.Pinned; _files.Rebuild(); }));
            var confidential = new MenuItem
            {
                Header = Loc.T("Panel.Confidential"),
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = doc.Confidential,
            };
            ToolTip.SetTip(confidential, Loc.T("Panel.ConfidentialTip"));
            confidential.Click += (_, _) => SetConfidential(doc, !doc.Confidential);
            menu.Items.Add(confidential);
            menu.Items.Add(M("Menu.File.CopyPath", () => CopyToClipboardAsync(doc.FilePath).Watch(), hasPath));
            menu.Items.Add(M("Menu.File.Reveal", () => RevealInFileManager(doc.FilePath), hasPath));
            menu.Items.Add(M("Menu.File.Console", () => OpenConsole(doc.DirectoryPath), hasPath));
            menu.Items.Add(new Separator());
            menu.Items.Add(M("Menu.Compare.WithHead", () => CompareWithHeadAsync(doc).Watch(), hasPath));
            menu.Items.Add(M("Menu.Compare.WithDisk", () => CompareWithDiskAsync(doc).Watch(), hasPath));
            if (_active is not null && !ReferenceEquals(_active, doc))
                menu.Items.Add(M("Panel.CompareWithActive", () => CompareDocumentsAsync(doc, _active).Watch()));
            menu.Items.Add(new Separator());
            menu.Items.Add(BuildGitMenu(doc));
        };
        return menu;
    }

    private ContextMenu BuildGroupContextMenu(TreeViewItem item)
    {
        var menu = new ContextMenu();
        menu.Opening += (_, e) =>
        {
            menu.Items.Clear();
            if (item.DataContext is not FileGroup group) { e.Cancel = true; return; } // an empty menu shows as a thin line
            MenuItem M(string key, Action a, bool enabled = true)
            {
                var mi = new MenuItem { Header = Loc.T(key), IsEnabled = enabled };
                mi.Click += (_, _) => a();
                return mi;
            }
            var inGroup = group.AllFiles.ToHashSet();
            if (group.Directory.Length > 0)
                menu.Items.Add(M("Panel.NewFile", () => NewFileInFolderAsync(group.Directory).Watch()));
            menu.Items.Add(M("Panel.CloseGroup", () => CloseManyAsync(inGroup).Watch()));
            menu.Items.Add(M("Panel.CloseOtherGroups", () => CloseManyAsync(_files.Documents.Where(d => !inGroup.Contains(d))).Watch()));
            menu.Items.Add(new Separator());
            menu.Items.Add(M("Panel.OpenFolder", () => RevealInFileManager(group.Directory, isDirectory: true), group.Directory.Length > 0));
            menu.Items.Add(M("Panel.CopyFolderPath", () => CopyToClipboardAsync(group.Directory).Watch(), group.Directory.Length > 0));
            menu.Items.Add(M("Menu.File.Console", () => OpenConsole(group.Directory), group.Directory.Length > 0));
            menu.Items.Add(M("Panel.CompareFolder", () => CompareFoldersDialogAsync(group.Directory).Watch(), group.Directory.Length > 0));
            menu.Items.Add(M("Panel.FindInFolder", () => ShowFilesDialog(FilesScope.Folder, directory: group.Directory), group.Directory.Length > 0));
            if (group.Directory.Length > 0 && Repositories.FindRoot(group.Directory) is { } root)
                menu.Items.Add(M("Git.FolderLog", () => ShowLog(root, RepositoryComparer.Equals(root, group.Directory) ? null : GitService.RelativePath(root, group.Directory))));
            menu.Items.Add(new Separator());
            menu.Items.Add(M(_files.SortByName ? "Panel.SortByOpenOrder" : "Panel.SortByName", () =>
            {
                _files.SortByName = !_files.SortByName;
                _settings.SortGroupsByName = _files.SortByName;
                _files.Rebuild();
            }));
        };
        return menu;
    }
}
