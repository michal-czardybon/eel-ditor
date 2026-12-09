# Release notes

## Unreleased

- **NEW:** A folder dragged onto the window opens its files, with its subfolders: in a git repository the ones git does not ignore, elsewhere all outside hidden folders. Binary files are asked about: skip them or open them too (as bytes).
- **NEW:** Visual Studio solutions and projects (.sln, .slnx, .csproj, .vcxproj …) open in a window of their own, with the solution's projects, folders and files in place of the open files (File → Open solution or project, or Explorer). For browsing and editing; nothing is built.
- **NEW:** Comparisons match lines better: among lines deleted and inserted in one place, similar lines are paired (and their changed characters marked), the others shown as deleted or inserted; an inserted method ends with its own blank line.
- **NEW:** Refresh comparison (F5 while comparing): the file on disk, HEAD or the index are read again and compared anew.
- **NEW:** Delete file in the open files' menu and in the Git tab's lists (into the Recycle Bin, after a question).
- **NEW:** The git console's font size can be changed (A− / A+, Ctrl+wheel), together with the repository log's; web addresses in it open with Ctrl+click.
- **NEW:** A hint at the Map tab while browsing a comparison, once.
- **CHANGED:** Commit opens the git console and names the new commit, so it is clear that it was made.
- **CHANGED:** Next / previous change stops at the last and the first one instead of going round.
- **CHANGED:** A submodule with only new files of its own is no longer listed as changed (as in TortoiseGit).
- **FIXED:** A file opened from Explorer ("Open with") while the Git tab showed a comparison stayed hidden behind that comparison. A comparison the Git tab showed also came back by itself after it was closed or another file was opened, whenever the tab read the repository again (after a save, for example).
- **FIXED:** A file from the last session or a restored backup was shown, the first time it was switched to, with everything from its start to the caret selected.

## 0.7.2

- **CHANGED:** The toolbar no longer shows the line-break convention of the current file ("Current file: …"). Converting a file is in Edit → Line breaks at edit.

## 0.7.1

- **NEW:** Repository log: *Refresh* (F5) reads the branches and commits again, and *Pull* gets the new commits from the server, as in the Git tab.
- **CHANGED:** Repository log: the filters, buttons and menus use the interface font; only the lists and details use the editor's. When the filters take two rows, both date fields move to the second one together.
- **FIXED:** Mistakes in the Interslavic texts of the interface were corrected.

## 0.7.0

- **NEW:** Binary files open in a hex view, as in a hex editor (View → Hex view, Ctrl+Shift+E, shows any file this way): offsets, 16 bytes a row and their characters. Typing overwrites (Insert switches to inserting), Tab moves between the two columns. Copy and paste as hex or text, find bytes or text, go to an offset, undo and redo; the status bar reads the bytes at the caret as numbers. Files up to 256 MB.
- **NEW:** Open files can be listed by *Recent*: in the order the files were opened, the last opened at the top.
- **NEW:** Git tab: click the branch name to switch to another branch (also a remote one) or to create a new one.
- **NEW:** Submodules: after a pull that changed them you are asked whether to update them; the "…" button has update (--init --recursive) and sync.
- **NEW:** Git tab: an *Amend* checkbox replaces the last commit; the "…" button also has fetch, merging and deleting branches, and stashes.
- **NEW:** *Merge* for a file that changed on disk while you were editing it: both sets of changes are joined; the bar says first whether there are conflicts.
- **NEW:** Push of a new branch offers to set its upstream; after a rejected push it offers Pull, or a safe force push when the server only has your own earlier commits.
- **CHANGED:** Pull no longer stops at a fast-forward. A safe fast-forward happens at once; when it would touch uncommitted changes it offers to stash them, and when both sides have new commits it offers Rebase or Merge. Conflicts can be aborted, or resolved and continued from the new "…" button.
- **CHANGED:** The comparison with the file on disk says which side is which and when the file was saved.
- **FIXED:** In Polish, the message after a pull was in Interslavic.
- **FIXED:** The editor could close by itself when moving between comparisons in the Git tab after some text had been selected, or on Ctrl+Z in a comparison.
- **FIXED:** Typing over a selection of several lines in the word-by-word comparison caused an error.

## 0.6.0

- **NEW:** An image dragged onto a document is inserted where it is dropped: `![name](path)` in Markdown, `<img>` in HTML, its path in other text and source code (before, it was opened as a binary file).
- **NEW:** More of GitHub's Markdown: headings underlined with `===` or `---`; character references such as `&amp;` and `&copy;` shown as their characters; `<kbd>`, `<details>` with `<summary>`, and HTML comments (dimmed, left out of the preview and export); math with `$…$`, `$$…$$` and ```` ```math ````, rendered in the preview and export.
- **NEW:** Repository log: the date column switches between the author's date and the commit's date (click its header). The font size of the lists and details can be changed (Ctrl+wheel, Ctrl+plus / minus, A− / A+ at the right).
- **CHANGED:** Images in Markdown are shown at their real size (100%) in place of their text, made smaller only to fit the window. The alt text, path and size are in the tooltip. Backspace and Delete remove an image as a whole. View → Images sets their size: large (100%), medium (75%), small (50%) or thumbnails (64×64).
- **CHANGED:** Word wrap is called *Eel mode* (View menu, Alt+Z), with the app's eel as its icon; its tooltip says what it does.
- **CHANGED:** The view no longer scrolls below the last line. A document that fits in the window has no scrollbar (it got one that moved while the text did not).
- **CHANGED:** Repository log: the current branch is listed under its name with a "HEAD" label, instead of as a separate "Current branch", and is shown in the title bar. The search box comes before where to search. Branch names in commands are in quotes.
- **CHANGED:** The splash screen and About say "Plain text editor + Markdown + CSV + diff + Git".
- **FIXED:** The commit in the git reset, new branch and new tag dialogs was black on the dark background.

## 0.5.0

- **NEW:** CSV and TSV files open as tables: aligned columns, a grid with word wrap, cell editing, row and column commands and copy/paste of cells. Only the changed fields are written; quotes are hidden like Markdown markers. Rows with too few or too many fields and empty lines are reported in the info bar and marked in the grid; *Next* visits them and *Repair* fixes what it safely can (one Ctrl+Z).
- **NEW:** A row of the Git tab shows its changes as a git comparison. For an unstaged change, the right side is the file itself (opened if needed), so you can edit it or take a change back from the index with Alt+Right; a staged change shows HEAD against the index. "Diff vs version on disk" and the other file commands act on the compared file.
- **NEW:** Back and Forward between the documents shown: ← → in the document header, Alt+Left / Alt+Right (outside tables) and the mouse's back and forward buttons.
- **NEW:** Confidential documents (Open files menu): their text is hidden after a minute without input and when a Teams call starts; one click shows it again.
- **NEW:** Repository log (Git tab → Log, Compare menu), in the editor's font: the branch graph, each commit's size (`+added -removed`, green and red) and the branches and tags pointing at it; a commit's details as separate fields above its whole message; its files with their lines added and removed. It opens a file's changes or that version, compares it with the working copy, compares two commits (Ctrl+click) and loads older commits.
- **NEW:** Filters in the repository log: a branch, a tag or all branches; text in the message or the author; a file (followed through renames) or folder; a range of days. The field *Commit* finds a commit by its hash. Compare → *File in repository log* opens the log on the current file.
- **NEW:** Commands on commits in the repository log (context menu): copy the hash (Ctrl+C) or the message, checkout of a branch or of the commit, create a branch or a tag, reset (soft, mixed or hard), revert and cherry-pick. Open files that git changes are reloaded.
- **NEW:** Blame (Compare menu): who last changed each line, next to the line numbers; a click opens that commit in the log.
- **NEW:** The status bar shows the level of the heading at the caret ("Heading 2").
- **NEW:** Tab right after a list marker (`- `, `1. `) nests the item under the one above; Shift+Tab takes it a level up.
- **NEW:** A long document scrolls until its last line is in the middle of the window.
- **CHANGED:** *Open file* (and a double click) in the Git tab leaves the comparison and shows the file in the editor.
- **CHANGED:** The secondary pane says "Read-only" in words instead of a padlock, and typing or pasting there explains that it is read-only.
- **FIXED:** Going back to a document restores the caret, the selection and the exact place in view (it often came back elsewhere in long wrapped documents).
- **FIXED:** Saving (Ctrl+S) no longer ends the edit of a table cell.
- **FIXED:** While a table cell is edited, typing more text no longer makes its column narrower.
- **FIXED:** A file without an extension is shown as plain text (words such as "in" and "is" were coloured as keywords).
- **FIXED:** Paste and Cut with the keyboard in the secondary pane no longer change the main editor's text.
- **FIXED:** Stars, tildes and equals signs shown as text no longer turn into formatting when a space between them is deleted or a letter is typed between them (`a * b * c` without its spaces stays as it is, instead of turning italic). A star pasted next to another stays a star.
- **FIXED:** Text typed right after a marker typed by hand goes after it: typing `2*3*4` gives `2*3*4`, not `2*34*`.
- **FIXED:** Enter inside a link gives two links to the same address instead of showing its brackets and address.
- **FIXED:** Enter inside a table row shown as text adds a line break in the cell (`<br>`) instead of breaking the table.
- **FIXED:** Joining two lines of bold broken over a line break by another editor (`**one` / `two**`) makes it bold.

## 0.4.1

- **NEW:** Backspace on a table cell shown as a grid clears the cell and starts editing it, as in a spreadsheet. Delete still only clears.
- **FIXED:** Style markers no longer show as text after editing around formatted text in Markdown: Ctrl+Backspace and Ctrl+Delete delete the shown word, Shift+Backspace works as Backspace, and joining two lines keeps the text clean.
- **FIXED:** Pasting next to or into bold, italic or highlighted text puts the text where it shows as pasted, and pasted formatting keeps its own style. Text moved by drag and drop keeps its formatting markers balanced.
- **FIXED:** Text pasted from Word keeps working formatting: bold over a line break, bold ending in punctuation before a letter, subscripts with spaces, and header rows that are only partly bold no longer show stars or tildes. Text such as `<br>` or `---` typed in Word stays text.
- **FIXED:** Text pasted into a table cell stays in the cell: a `|` no longer splits it, and paragraphs from Word become lines of the cell with their formatting. A table pasted from Word or a web page into a table keeps its bold and italic.
- **FIXED:** Insert table inside a table puts the new table after it, and in the middle of a paragraph on lines of its own, instead of breaking the text around it.
- **FIXED:** Italic inside a bold word (`**ab*x*cd**`) is shown correctly, and taking bold or italic off part of a bold italic word keeps the style on the rest.
- **FIXED:** Pasting several lines without tabs (a column copied from Excel) into a table fills the cells below each other instead of breaking the table row.

## 0.4.0

- **NEW:** Unsaved work is kept, as in Notepad++. Closing the window no longer asks about unsaved documents: they come back at the next start, still unsaved, including documents that were never saved. Ctrl+Z goes back to the file on disk. Closing a single file still asks.
- **NEW:** Backups are written 10 seconds after typing stops (at the latest 30 seconds after the first change) and deleted once a document is saved or closed. They stay on this computer (`%LOCALAPPDATA%\Eel-ditor\backup`, never the roaming profile or the file's folder, so OneDrive does not sync them) and are encrypted for the current Windows user.
- **NEW:** A Windows restart or sign-out, and an installer closing Eel-ditor, are no longer held up by a save prompt. After an update restart, Windows can reopen Eel-ditor with its documents. After a crash, the unsaved documents are restored too.
- **NEW:** Secondary pane: a second, read-only view of any open file (from the Open Files context menu), with View → Swap main and secondary panes. View → Split direction places it, or the HTML preview, beside or below the editor.
- **CHANGED:** The HTML preview, the secondary pane and a comparison replace each other, so the window shows at most two document panes.
- **FIXED:** Saving writes the file through to the disk, so a power cut just after saving cannot leave an empty file. Settings and the session are written the same way.
- **FIXED:** Comparisons keep the editing, search and Show All Characters controls, which act on the focused side. Toolbar buttons follow the selection, undo and redo state, and show their tooltips while disabled.
- **FIXED:** "Look in: Selection" chosen by hand in the find bar searches the editor's selection. An invalid regular expression no longer breaks Find Next or Replace.
- **FIXED:** Table editing on tables without outer pipes, header-only tables and short rows. Shift+arrow on a table row without cells no longer fails.
- **FIXED:** An edit made while a word diff is being computed no longer brings back an outdated diff. The HTML preview shows edits made while it was hidden.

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
