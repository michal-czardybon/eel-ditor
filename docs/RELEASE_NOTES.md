# Release notes

## Unreleased

- **NEW:** Backspace on a table cell shown as a grid clears the cell and starts editing it, as in a spreadsheet. Delete still only clears.
- **FIXED:** Pasting several lines without tabs (a column copied from Excel) into a table fills the cells below each other instead of breaking the table row.

## 0.3.6

- **NEW:** Create and open a file from a folder's context menu in Open Files.
- **FIXED:** The Markdown editor and HTML preview keep their proportions when resizing. Each pane has a minimum width of 200 pixels.
- **FIXED:** Trailing spaces widen the active table column when space permits, avoiding an extra row that disappeared after the next letter.
- **FIXED:** Closing a table cell returns keyboard focus to the document. Caret scrolling in a cell is deferred to prevent a scroll callback from re-entering itself.
- **FIXED:** Delete removes a blank line before a Markdown heading while preserving the heading's formatting.

## 0.3.5

- **FIXED:** Wrapped table cells use the same line breaks before and during editing, including in narrow columns with long text.
- **FIXED:** Single-line cells aligned to the right or center keep their position when editing starts. Tabs have the same width in both views.
- **FIXED:** The mouse wheel scrolls the document even when the pointer is over the active cell editor.

## 0.3.4

- **NEW:** Rename files from the Open Files panel and compare the editor buffer directly with the file on disk.
- **FIXED:** The HTML preview follows the visible Markdown lines and updates the affected sections. Large files load without waiting for a full preview layout, and switching documents clears the old preview.
- **FIXED:** Opening a table cell keeps its wrapping. Spaces use their full width, wrap normally, and remain visible with Show All Characters. The editor keeps the caret and cell outline visible as the cell grows.
- **FIXED:** Double-clicking successive cells no longer opens separate popup windows. The cell editor follows document scrolling and finishes editing when its anchor leaves the viewport.
- **FIXED:** Down continues through the document after leaving a table. Cut transfers the selected cells to the clipboard and clears their contents.
- **FIXED:** Typing in a fixed-width paragraph moves overflow into the following line when it fits.

## 0.3.3

- **NEW:** Shift-click and Shift+arrow select rectangular blocks in wrapped tables. Ctrl-click starts a fresh cell selection or opens the link under the pointer.
- **NEW:** Paste overwrites cells from the top-left of the selection or from the current cell. The table grows only where the pasted block runs past its edges.
- **NEW:** Delete clears selected cell contents and leaves the cells selected.
- **FIXED:** Copy uses the selected cell, row, column, or block. Pasting a copied body row outside a table creates a standalone Markdown table and preserves formatting.
- **FIXED:** Wrapped cells resize before layout as you type, avoiding a brief wrap at the old width. Up and Down use the caret's new visual column after typing in a multiline cell.
- **FIXED:** Remove Rows and Remove Columns apply to the full selection. Undo restores the cell selection after clearing, formatting, pasting, cutting rows, or removing table structure.
