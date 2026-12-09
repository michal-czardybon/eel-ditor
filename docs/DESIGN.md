# Eel-ditor — design principles and decisions

This document records *why* Eel-ditor is built the way it is, so that new work does not change fundamental design decisions.
When a change conflicts with a rule here, either follow the rule or change the rule here first, with the reason.

Each decision is written as **Decision** — **Why** — and, where useful, **Consequences** (what it forces elsewhere).

---

## 1. Core principles (in priority order)

1. **A clean git history comes first.** Every byte that changes in a file is a change the user made on purpose.
   The editor never "fixes" anything by itself: it does not pad tables in the source, reflow paragraphs, normalize
   line endings, trim whitespace or rewrite Markdown. Saving reproduces the file byte for byte (same encoding, BOM,
   line endings). Any feature that would produce noise in `git diff` is either rejected or made an explicit command.
2. **A plain-text editor first.** Markdown is edited as monospace text. Everything "rich" (hidden markers, aligned
   tables, grids, task boxes, image previews, Cyrillic view) is *display only*: the document text is never changed by
   rendering.
3. **No mixed modes.** The display is predictable: markers are always hidden (or always shown in raw mode); they are
   not revealed around the caret. A display mode that is read-only is fully read-only, not "editable with tricks".
4. **Many files, no tabs.** The open-files list scales to dozens of files; tabs do not.
5. **Diff and git inside the editor**, using the plain `git` command line, never replacing git itself.
6. **Fast and light.** Background work (git, search, diff, measuring) never blocks typing. Single executable,
   splash in a fraction of a second.
7. **Local and private.** Nothing is fetched from the network (images only from local files).
8. **Restrained look.** Classic menu, toolbar and scrollbars; one accent colour, otherwise greys; flat, lightly coloured
   icons; dark theme by default.
9. **Shortcuts: a compromise between Notepad++ and Visual Studio.** AltGr always types its character (§9).

---

## 2. Technology

**Decision:** C# / .NET 10, Avalonia 11, AvaloniaEdit, TextMateSharp for syntax highlighting, DiffPlex-style line diff
(own `LineDiff`/`WordDiff` in Core), `git` CLI.
**Why:** AvaloniaEdit's `VisualLineElementGenerator` and line transformers let the display differ from the document
(hidden `**`, virtual table padding) without touching the text — the foundation of principle 2. Scintilla cannot do
this. Avalonia is cross-platform. The git CLI needs no native libgit2 dependency and works with any installation on PATH.

**Own grammars:** languages missing from TextMateSharp are shipped as embedded `Syntax/*.tmLanguage.json` and
registered in `EelRegistryOptions` (currently AVCODE, `.avcode`, Aurora Vision programs).
**Why:** one executable, no files next to it. TextMateSharp's `GetGrammar` is an interface implementation that cannot
be overridden, so `EelRegistryOptions` re-implements `IRegistryOptions` and hides the language lookups with `new` —
always hold the `EelRegistryOptions` type, never plain `RegistryOptions`.

**Solution layout** (dependencies point downwards only):

| Project | Contents | UI? |
|---|---|---|
| `EelDitor.Core` | encodings, EOL, atomic save, file monitor, search, line/word diff, git wrapper, paragraph wrap, transliteration | no |
| `EelDitor.Markdown` | Markdown display model (line kinds, hidden ranges, styles, table padding), table layout/grid wrap, table and inline-style edits | no |
| `EelDitor.App` | Avalonia app: windows, menus, open-files panel, rendering pieces for AvaloniaEdit, diff view | yes |

Logic that can be tested without UI belongs in Core or Markdown. `MainWindow` is split into partial files by area
(`MainWindow.Files.cs`, `.Diff.cs`, `.Git.cs`, `.Search.cs`, `.CellEditor.cs`, …).

**Build output** goes to `bin/<Project>/` and `obj/<Project>/` next to `src`, not inside each project
(`Directory.Build.props`, `BaseOutputPath`/`BaseIntermediateOutputPath`). **Why:** `src` holds only sources. Not the
SDK's `UseArtifactsOutput` with the repository as `ArtifactsPath`: the SDK excludes everything under that path from
compilation. The paths apply only when no artifacts path is given, so `dotnet test --artifacts-path <dir>` still keeps
test builds away from the running app's folder.

---

## 3. Files, encodings, line endings

- **Byte-exact round trip.** `TextFile` detects BOM → valid UTF-8 → heuristic/ANSI code page, and stores encoding + BOM.
  Saving writes the same. Tests check round trips for UTF-8 (±BOM), UTF-16 LE/BE, single-byte code pages, mixed EOL,
  no final newline.
- **Tabs stay tabs.** The Tab key types a tab by default (width 4); "Insert spaces" is an option. **Pasted text is
  inserted as it is**, tabs included, whatever that option says: AvaloniaEdit's paste turned every tab into spaces,
  changing TSV data, Makefiles and aligned text (principle 1). Only a rectangular copy goes through AvaloniaEdit's
  paste (it pastes a block). Dragged text is still AvaloniaEdit's (with "Insert spaces" on, its tabs become spaces).
- **Line endings.** The dominant EOL becomes the document's EOL; new lines and pasted text get it. Mixed EOL shows a
  warning bar with an explicit "unify" action — never automatic. EOL conversion is an explicit menu command.
- **Encoding menu has two different operations:** "reopen as" (reinterpret bytes) and "convert to" (change how it is
  saved). Unencodable characters on save produce a warning listing the lines.
- **Pasting from Word** (Outlook, LibreOffice, Google Docs: recognised by their HTML) into a Markdown file keeps what
  Markdown can hold: paragraphs, headings, bulleted and numbered lists (Word writes lists as paragraphs with
  `mso-list` styles and the number typed in; nesting comes from their level), tables (a first row that is all bold, or
  marked as a header, becomes the header), bold, italic, strikethrough, links, quotes, code. Fonts, colours and images
  are left out. HTML from web pages still pastes as plain text (only a table becomes a Markdown table): a snippet copied
  from a page should not turn into markup. Edit → Paste as plain text always takes the text alone.
  `HtmlToMarkdown` (Core) does the conversion with the preview's `HtmlParser`; no library.
  **Every marker it writes must work**, because a marker that does not shows as text: a style is closed before a
  line break and opened after it (the editor reads Markdown line by line: `**one<br>two**` showed both stars);
  punctuation at a style's edge next to a letter goes outside the markers (`**Uwaga:**tekst` closes nothing,
  `**Uwaga**:tekst` does); a highlight inside a word and a sub/superscript with spaces or next to `~` are written
  as `<mark>`, `<sub>`, `<sup>`; text that would read as markup (`~x~`, `^x^`, `==`, `<br>` typed in Word, a
  paragraph `---`) is escaped. A header row is taken unbolded only when each cell is one bold span
  (`**Imię** i **nazwisko**` lost its outer stars). A table pasted into a table, or from a web page, goes through
  the same conversion (`HtmlToMarkdown.TableCells`); the regex reader it replaced wrote `**Hello **world`.
- **Atomic save** via a temp file and replace, keeping attributes. The temp file is flushed to the disk itself
  (`Flush(true)`) before the replace, and so are the settings and the session: with only the system cache flushed,
  a power cut just after the replace can leave an empty file in place of both versions.
- **Unsaved work is never lost (Notepad++ style backups).** Every document with unsaved work (changes to a file, or
  an untitled document with text) has a backup, written 10 s after typing stops and at the latest 30 s after the
  first unsaved change (documents over 4 M characters: 60 s / 2 min), also when the window loses the focus. The
  backup is taken from a snapshot of the text and written on a background thread, so typing never waits; it is
  deleted as soon as nothing is unsaved (saved, closed with "Don't save", undone back to the file).
  - **Closing the window does not ask** about unsaved documents (the user's choice, as in Notepad++: notes can wait):
    they are backed up and the next start brings them back. The close is synchronous, without a dialog, so a Windows
    restart or log-off and an installer closing the program (Restart Manager) are never held up. Only a document
    whose backup could not be written is asked about. **Closing one file** (Ctrl+W, ✕, middle click) still asks.
  - **Restoring:** a file opens from the disk and the backup's text is put over it as one edit, so the document is
    unsaved and Ctrl+Z shows the file as it is on disk; nothing is written to the file without the user. A file
    that changed on disk since the backup gets the "changed on disk" bar (reload / compare / keep mine); a file that
    is gone comes back with its path, its text and the "deleted" bar; untitled documents come back with their
    number. Backups the session does not list (a crash before it was written) are restored too, never ignored.
  - **Where:** `%LOCALAPPDATA%\Eel-ditor\backup` on Windows, `$XDG_STATE_HOME/Eel-ditor/backup` (`~/.local/state`)
    on Linux; with `EELDITOR_CONFIG_DIR`, `backup` inside it. **Not** `%APPDATA%`, where the settings are: the
    roaming profile is copied to a server in domains with roaming profiles. **Not** next to the file
    (`x.md.bak`): that is where OneDrive, Dropbox and git look, the same reason as for shadow files in §7.
  - **Encrypted on Windows** with DPAPI for the current user (crypt32 called directly, no package): an
    administrator, another account, or the disk read in another computer cannot read the backups; it costs
    milliseconds. After an administrator resets the user's password the key is gone: such a backup is renamed
    `.unreadable` and logged, and the program goes on. On Linux and macOS the folder is the owner's only (700).
  - **Several windows:** each window holds a lock file in the backup folder while it runs and takes over only the
    backups of windows whose lock is free (closed or crashed), so `--new-window` never takes a running window's work.
  - **Crashes:** an error nothing caught makes a last synchronous backup of every document before the process goes
    down; a killed process or a power cut loses at most the last 10–30 s. `RegisterApplicationRestart` lets Windows
    start Eel-ditor again after a restart for updates (not after a crash: a failing start would loop).
  - **Privacy:** a text pasted into an untitled document (a password, say) stays on the disk until that document
    is closed, as in Notepad++; the encryption above is what protects it.
- **Dirty marker (●)** compares the text with the file on disk shortly after an edit (files ≤ 4 MB), so typing and
  deleting a character by hand clears it. It is not derived from the undo stack alone.
- **External changes.** `FileMonitor` = one debounced `FileSystemWatcher` per directory + polling on window activation
  (watchers are unreliable on network drives and with rename-replace saves). Unmodified files reload automatically
  (setting, default on); modified ones show a bar (reload / keep mine / compare). Own saves are ignored.
- **Reload from disk** (F5, toolbar, file context menu) is undoable with Ctrl+Z.
- **Large files** (default ≥ 10 MB, `LargeFileThresholdMb`): no highlighting, no Markdown rendering, word wrap off by
  default. No memory-mapped mode for multi-GB files — out of scope.

---

## 3a. Binary files (hex view)

- **A document is text or bytes, never both.** A binary file (a NUL in its first 8 KB, not UTF-16/32: the same test
  that used to show a warning bar) is not decoded at all: it opens in the hex view. *Hex view* (Ctrl+Shift+E, also
  "Display as") shows any file this way. Switching **reads the file again**, after asking about unsaved changes, so
  there is never a silent conversion between text and bytes (principle 1). A binary file shown as text on request
  keeps the warning bar.
- **Like HxD:** 16 bytes a row with offsets and the characters of the system's ANSI code page; **overwrite is the
  default**, Insert switches to inserting, Delete and Backspace shorten the file. One typed byte (two digits) is one
  undo step. Paste takes hex digits in the hex column and text in the character column.
- **The whole file is in memory** (`ByteBuffer`), up to 256 MB: huge files are out of scope, as for text.
- **Unsaved bytes are backed up** like unsaved text (Base64 in the same backup file).
- **Text features are off** (Markdown, line commands, compare and blame, secondary pane, export): showing bytes as
  text would mislead. The Git tab, history and saving work as for any file.
- Not done (until asked): Replace, marking changed bytes, comparing two binary files, a full data inspector
  (big-endian, floats, dates), choosing the character column's code page.

## 4. Open-files panel (instead of tabs)

- Files grouped by directory; nested directories are nested in the tree. Group names are shortened from the left by
  **whole folders** (`…\src\EelDitor.Core\Git`, never cut mid-name); full path in a one-line tooltip.
- Filter box, Ctrl+Tab in most-recently-used order (commit on Ctrl release), Ctrl+P quick open.
- Git status per file (M, A, U untracked, D, C conflict) as a coloured letter, VS Code style; a group shows branch and
  change count. On the hovered row a ✕ takes the letter's place and closes that file (unsaved changes are asked about).
- Session (open files, caret positions) and recent files are restored at start; window position is remembered (so a
  window snapped to half the screen comes back there).
- The sidebar has tabs: Open files, Git, Map (document map). The first is named "Open files", not "Files", so it is
  not mistaken for a browser of the disk. Paths (also in the Git tab) are shortened by whole leading folders.
- "Display as ›" in the file context menu replaces a global Language menu.
- **Hints** for features that are easy to miss: **only a bubble**, the feature's own tooltip opened for ten seconds
  (no buttons, it takes neither the keyboard nor clicks; user's decision: a flyout with buttons was in the way), when
  what the user is doing would go better with it, **once ever** (`SeenHints` in the settings). The first: after five
  seconds of browsing a comparison (scrolling, F7; a pause of three seconds starts the count again) with the Map tab not
  shown, the Map tab's bubble says what the map shows and its shortcut. Opening the map while comparing counts as
  having seen it.
- **How the files are listed**: four buttons under the filter, joined into one low bar like the Git tab's actions (`ButtonBar`): *Folders* (the groups above,
  the default), *Name* (one flat list, alphabetical), *Date* (one flat list, the most recently modified on disk
  first; it re-sorts after a save or reload) and *Recent* (one flat list in the order of opening, the last opened
  first). *Recent* is not the order of use: a list that moves under the mouse when a file is clicked is hard to use,
  and Ctrl+Tab already follows the order of use. Opening a file that is already open does not move it. Pinned files
  stay first in every mode; the choice is remembered.
- **Map** (document map): a line of the document has different heights in the map (one thin line) and in the editor
  (wrapped paragraphs, tables as grids), so the frame and the clicks are mapped line by line through both views'
  heights. The map scrolls with the editor like a scrollbar (the frame at its top at the start of the document, at its
  bottom at the end), and dragging the frame moves the editor proportionally, so both ends are reachable. (A single
  default line height for both put the frame in the wrong place and left the end out of reach.)
- **The current file's header** (name and folder above the editor) is larger than the rest of the chrome (name 15 px,
  folder 12.5 px, 34 px high): the open file is the reference point of the whole window, including the Git and Map
  tabs, so it must stand out.
- **Back and Forward between documents** (user's request: after a look at another document, the one being edited
  was forgotten): ← → in the document's header, Alt+Left / Alt+Right, the mouse's back and forward buttons. A history
  like a browser's (Back, then Forward goes again where Back came from; showing another document clears Forward;
  closed documents drop out), not the most-recently-used order of Ctrl+Tab. Alt+Left/Right in a table still move
  columns (that binding comes first); elsewhere they go back and forward. The tooltips say where the buttons lead.
- **Confidential documents** (Open files menu → Confidential, kept in the session): their text is hidden after a
  minute without keyboard or mouse input (the system's idle time, so a user who walked away is covered) and when a
  Teams call starts (Teams using the microphone, from Windows' CapabilityAccessManager records, new and classic Teams).
  Both are moments: a document shown again during a call stays shown. A cover with one link, "Show confidential
  content", takes the place of the text in the editor, and in the secondary pane or preview when they show it; the
  map is hidden too and a cell being edited closes. The link, or choosing the document in Open files, shows it. After
  a restart a confidential document comes back hidden. Nothing is polled while no document is confidential.
- **Back to a document, back to the same place**: the caret, the selection and the view come back exactly. The view
  is kept as the first line in view and how far into it (not as a pixel offset): AvaloniaEdit forgets the measured
  heights of wrapped lines when another document is shown, so the old pixel offset pointed tens of lines away. It is
  set again after each layout until that line is first (a line not drawn yet counts as one row).
- **No scrolling below the last line**: the last line stops at the bottom edge, as in Notepad++ by default
  (`AllowScrollBelowDocument` off). Half a view below the last line was tried and withdrawn (user's decision): the
  editor's option adds a whole view to the scrollbar, so a document shorter than the view got a scrollbar that moved
  while the text stayed put.
- **Syntax by extension only**: a file without an extension is plain text (looked up by "", it got a grammar that
  coloured words such as "in" and "is").
- **A dropped folder** (onto the window, anywhere) opens its files with its subfolders (asked for). Which files: in a
  git repository the ones git does not ignore (`ls-files --cached --others --exclude-standard`), so bin, obj and
  node_modules stay out wherever .gitignore says so; elsewhere every file outside hidden folders (.git, .vs, .idea,
  .venv). Text files are told from binary ones by content (as a single file is), not by extension: a list of "text"
  extensions would miss most source files. Binary files are asked about (skip them, open them too as bytes, or
  cancel), with their names. Over 100 files is asked about; over 2000 is refused (a drive or home folder dropped by
  mistake). The first file becomes active.
- **A window for a Visual Studio solution or project** (`--solution=path`: Explorer's context menu and "Open with"
  for .sln, .slnx, .csproj, .vbproj, .fsproj, .vcxproj; File → Open solution or project): Visual Studio's Solution
  Explorer for browsing and editing, **without building** (user's decision). The sidebar's first tab is "Solution"
  or "Project" in place of "Open files": solution folders, projects, folders, files; a click opens a file (a
  project: its project file); open files bold, the active one coloured; a filter lists matching files. Ctrl+Tab
  still switches among the open files. Projects: SDK-style ones take their folder's files as MSBuild's default globs
  do (without bin, obj, hidden folders and folders of other projects; `Remove` honoured, linked `Include` files
  added under their relative folder); older ones (.vcxproj, old .csproj) list their items. MSBuild properties are
  not evaluated (an item with `$(…)` is left out): no MSBuild, no SDK needed. The window is a process of its own
  that neither hands its files to the ordinary window nor takes files from other starts (they go to the ordinary
  window), keeps its own session (`solutions/<hash>/session.json` in the settings folder) and names the solution
  first in its title. It starts with no untitled document.

---

## 5. Markdown display

**Model.** `MarkdownDocument` (Markdown project) parses line by line into `LineRender`s: hidden ranges, styled ranges,
table padding, `<br>` breaks, images. It is a pragmatic subset of CommonMark + GFM tables + extensions chosen by the
user: task lists, images (local only), highlight `==…==`, footnotes, subscript `~x~` and superscript `^x^`
(Pandoc / markdown-it syntax: single markers, no spaces inside; `~~x~~` stays strikethrough). A few HTML tags that AI
tools and GitHub users write are read as styles: `<br>` (any form, a line break in table cells), `<sub>`, `<sup>`,
`<s>`, `<del>`, `<mark>`; other HTML is plain text.

**Emphasis rules** follow CommonMark 0.31, where punctuation includes symbols (`< > = + | ~ $ ^`): `**(a)**<br>`
closes the bold (.NET's `char.IsPunctuation` alone does not count `<`).

**Hidden markup.** Markers (`**`, `_`, `` ` ``, `#`, link targets) are replaced by `HiddenElement`s: zero width and
**zero height** (a full-height empty element made lines taller and broke scroll height). The caret jumps over a
marker as one unit. `WholeElement` keeps **one visual column per source character** so AvaloniaEdit's hit-testing
stays aligned; the caret skips the inside.

**Styles keep the monospace font.** Bold/italic never change character width, so alignment holds. The default font
must have a real bold face (Consolas; Cascadia's variable bold is not drawn, so it is replaced once).
Exceptions, where nothing has to line up: **heading levels differ in size** (# 1.5×, ## 1.3×, ### 1.15×, deeper levels
as the text; all bold in the accent colour), and sub/superscripts (and footnote references) are 0.75× and shifted. In a
grid cell a sub/superscript is drawn smaller inside its own character cells, so the grid stays aligned.

**Raw mode** (toolbar, Ctrl+Shift+M) turns all of this off. Clipboard always carries source text with markers;
copying a bold fragment must not produce visible stray stars on paste.

**Editing at style boundaries** (decisions made after bug reports):
- Backspace/Delete at a style boundary removes the whole style marker pair, never one star of `**`.
- Typing right after a styled letter extends that style; adjacent identical spans are merged while typing, so the
  source never ends up as `**Prost****y**`.
- Ctrl+B / Ctrl+I / Ctrl+Shift+X / Ctrl+` toggle markers via `InlineStyleEdit`, which is **verified before it is
  applied**: the line must show exactly the same characters afterwards, the whole range must gain/lose the style, and a
  table row must stay the same table row. If verification fails, that range is left unchanged. On a selection over
  table rows the style is applied per cell, never across `|`.
- Edit → Convert style (highlight ↔ bold ↔ italic) rewrites only the markers of each span (`==a==` → `**a**`), in the
  selection or the whole file, as one undo step; each span is verified the same way and skipped (and counted) when
  the change would alter what the line shows. Code blocks and code spans are not touched.
- **On or off** (Ctrl+B and the like): off when every selected letter and digit already has the style; punctuation
  and spaces do not count. A selection of `**adjective agreement**:` up to the line end takes the plain colon, and the
  user means the bold words (it used to add bold instead, writing `****…**:**`, which looked like nothing happened).
  Adding a style to a partly styled range takes in the markers right at its edges, so they do not pile up.
- Taking a style off **part of a span** closes it before the range and opens it again after it. Punctuation left alone
  at an edge of the span goes with the range (`**Ważna uwaga:**` without "uwaga" → `**Ważna** uwaga:`): a marker
  between a letter and punctuation opens nothing (`uwaga**:**` would show the stars), and the old fallback took the
  style off the whole span instead. Bold written `__…__` and italic `_…_` come off with Ctrl+B / Ctrl+I like `**`/`*`.
- **Clear formatting** (Ctrl+Space, Markdown menu, context menu) removes every inline style and link from the
  selection (or the spans at the caret). Part of a span is taken out of it (`**ab**cd**ef**`); a link goes only as a
  whole, keeping its text. Headings and lists are block formatting and stay.
- **Every edit keeps markers hidden** (a review of the ways stars still showed, 2026-11-29). AvaloniaEdit's own
  editing sees the source, not what is shown, so the edits it did itself are done here:
  - **Ctrl+Backspace / Ctrl+Delete** delete the shown word as a selection of it would be deleted (a whole span with its
    markers, part of one keeping them); AvaloniaEdit took the hidden `**` for a word and deleted only it. Shift+Backspace
    is Backspace.
  - **Joining lines** (Backspace at a line start, Delete at its end) is checked like a deletion: `**Uwaga:**` + `tekst`
    or `słowo` + `**(a)**` would show the stars, so the style is dropped (the text stays).
  - **Paste** puts the text where it shows as pasted: next to hidden markers in the place in that run of markers
    that needs the fewest markers (`" x"` at `**|ab**` goes before the `**`); pasted markup or a line break inside a
    style closes the style around it, so the pasted text keeps its own formatting (`*x*` into `**ab|cd**` →
    `**ab***x***cd**`; Word paste works like that); otherwise a marker left showing is moved over a space or dropped.
    Over a selection the selection is deleted as by Delete. Touching spans of one style are joined after a paste
    or a deletion: `**a****b**` is fine for the editor, but CommonMark and GitHub show its stars.
  - **Drag and drop** of text within the document moves it like Cut and Paste (balanced markers, the same paste),
    and tells the drag source "copied" so that AvaloniaEdit does not delete the raw selection again; it moved the raw
    text, and a mouse selection easily takes in a zero-width `**` without its partner.
  - **What shows as text stays text.** Deleting a space (or a selection, a word) or typing a letter or space must not
    make stars shown as text start working as markers: `a * b * c` without its spaces would turn `b` italic and
    the stars would vanish. Their span is escaped instead (`a \*b\* c`), in one undo step, in every view and the cell
    editor. A pasted `*` next to a lone `*` stays a star too (pasted text shows as pasted). **Typed markers do
    work** — typing `*b*` makes italic, the user writes Markdown — and what is typed right after a marker typed
    by hand goes after it (`2*3*` + `4` stays `2*3*4`; the rule that a letter after a styled word extends the
    style applies only when the marker was there before). Joining lines is the exception: `**one` + `two**`
    (bold broken over a line by another editor, its stars showing) becomes bold, as the file meant.
  - **Enter inside a link** gives two links to the same address (split, its brackets and address showed); **Enter
    inside a table row** shown as text writes `<br>` in the cell (it split the row and broke the table), as the
    cell editor does; at the very start or end of the row it is an ordinary line break, on the separator nothing.
  - Not done (limitations): the editor reads emphasis line by line, so `**bold` / `text**` broken over two lines
    of a paragraph (written by other editors) shows its stars until the lines are joined; a line typed as `***`
    or `---` is a rule while it is so, and Backspace on it removes it whole.
  - The parser follows CommonMark's rule of 3 where a lone `*` meets `**` (either can open and close there): in
    `**ab*x*cd**` the first `*` opens the italic instead of half closing the bold (it showed `cd**`), and
    `***ab**cd**ef***` keeps `cd` italic, so taking bold off part of a bold italic word works. Longer runs are matched
    as before, because the editor's own intermediate forms (`**a****b**`) rely on it.

**Lists** (`ListEdit`): Enter in an item starts the next one (the rest of the line moves into it), Shift+Enter adds a
line inside the item indented to its text, Enter on an empty item ends the list. Ctrl+Enter / Ctrl+Shift+Enter (and
the menus) insert an item below / above. An ordered list is renumbered only when it is numbered in sequence; a list
written as `1. 1. 1.` keeps its numbers (fewer changed lines). **Tab right after the marker** (`- |`, `1. |`) nests the
item under the one above it, indented to that item's text (as Markdown nests lists), with its continuation lines and
nested items; Shift+Tab there takes it a level up. The first item of a list has nothing to nest under: Tab types. Wrapped list items cannot get a hanging indent: Avalonia's
text formatter ignores paragraph indentation (verified; AvaloniaEdit's `WordWrapIndentation` has no effect), see §13.

**Renumber items** (list menus, only in an ordered list) numbers the caret's list 1…N, keeping its delimiter and
indentation; nested lists keep their numbers. It is an explicit command because it may change many lines, which
editing never does by itself (see above).

**Links.** Besides `[text](url)`, bare addresses (`https://…`, `http://…`, `www.…`, `mailto:…`, GFM autolink rules:
trailing punctuation and an unbalanced `)` are not part of the address) and autolinks `<https://…>`, `<a@b.org>` are
links: underlined in the accent colour, opaque to emphasis (`a_b_c` in a URL stays as written), opened by Ctrl+click
(a plain click places the caret, as in Visual Studio). In a table drawn as a grid the link is found through the
character under the pointer (the row is one element), so Ctrl+click and the address tooltip work in grid cells and in
the cell editor too; Ctrl+click elsewhere in a grid acts as a plain click (AvaloniaEdit's own selected whole rows). Outside the Markdown view (plain text, code, raw mode)
`PlainLinks` underlines and opens bare addresses the same way. Only web and mail addresses go to the system; paths
open in the editor; nothing else is executed. AvaloniaEdit's own hyperlinks stay off (they would conflict with
hidden markup and open any URI scheme).

**Heading level on the status bar**: in the formatted view a heading's `##` is hidden, so the status bar shows the
level of the caret's heading ("Heading 2").

**Horizontal rules** (`---`, `***`, `___`; not YAML front matter) are drawn as a line across the whole view;
Backspace or Delete anywhere on it removes the whole line.

**More of GitHub's Markdown** (asked for after a comparison with GFM; reference links `[text][ref]` not yet):
- *Setext headings*: a paragraph with `===` (level 1) or `---` (level 2) under it is a heading, as on GitHub; the
  underline is drawn as a line under it (GitHub draws a line under h1 and h2 too). A paragraph that starts as a list
  item or a quote is not one (the "---" is a rule); `- - -` with spaces is a rule. Before, `===` was text and the
  preview turned `---` under a paragraph into a rule. A heading level command on such a heading removes the
  underline, so the heading is marked once.
- *Character references* (`&amp;`, `&copy;`, `&#169;`, `&#x41;`; only names HTML knows) are shown as their
  characters: the reference is hidden but its `;`, drawn as the character, so the caret and the keys treat it as
  one character, as an image (Backspace removes all of it). Not in tables, whose grid and cell editor show text as
  written, nor in code. The preview and export write them as they are (they were encoded twice: `&amp;amp;`).
- *HTML that GitHub keeps*: `<kbd>` (a key, drawn like code), `<details>` / `</details>` (shown dimmed, as written)
  with `<summary>…</summary>` (tags hidden, bold), folded in an exported page; HTML comments are dimmed in the text
  (also over several lines) and left out of the preview and export. Other HTML stays text.
- *Math* (GitHub): `$…$` (a dollar opens before a non-space and not after a letter or digit, closes after a
  non-space and not before a digit, so "$5 and $10" stays text), `$$…$$`, `` $`…`$ ``, blocks between `$$` lines
  and ```` ```math ````. The text shows the TeX source with the dollars hidden (display only: rendering it in place
  would change what the caret walks over). The preview and export render it with `TexHtml`: italics for letters,
  Greek and symbols as Unicode, sub/superscripts, fractions, roots, `\mathbb`, accents; no MathJax or KaTeX (no
  network, no scripts, no embedded browser: principles 6 and 7), so matrices and limits above big operators are
  simplified and an unknown command is shown as written.

**Images** (`![alt](path)`, a local file that loads) are shown in place of their text, at 100%: one image pixel per
screen pixel, as an image viewer shows it, made smaller only to fit the width of the view. View → Images chooses
Large (100%), Medium (75%), Small (50%) or Thumbnails (within 64×64, never enlarged), always keeping the
proportions and fitting the width; one setting for every Markdown view. The alt text, the path and
the size are in the tooltip (user's decision; before, the alt text was shown followed by a thumbnail of at most
480×200). `MarkdownView.RenderFor` hides all of the image's text but its last character, `)`, which the preview is
drawn in place of, so the caret, the arrows and the editing commands treat the image as one character; Backspace
after it or Delete before it (also with Ctrl) removes all of `![alt](path)`. An image that does not load (missing,
remote, in a table) shows its alt text, as before.

**Whitespace display in a grid.** With word wrap on, tables are grids; CR/LF markers are not drawn inside the grid
(the grid has no source columns to put them in).

---

## 6. Tables

**Virtual alignment (no wrap).** `TableLayout` computes per-column widths from *shown* text (hidden markers removed,
East Asian wide characters count as two) and `PaddingGenerator` inserts virtual spaces (dashes in the separator row)
before pipes. Padding is merged with a neighbouring real character so the caret never stops inside padding. After a
cell's text it goes at the cell's last space before the pipe, so a space typed after the text shows where it was typed
(merged with the first space, the caret jumped past the padding). The source
keeps its original spacing.

**Eel mode** is the name of word wrap in the menu and toolbar (View → Eel mode, Alt+Z; user's choice): it does
more than wrap lines, as it also turns tables into grids, and it is the app's own mode. Its icon is the app icon's
eel, flat; the tooltip says what it does. The code and these notes keep saying "word wrap".

**Grid (word wrap on).** A table row is drawn as an ASCII-style box grid (`TableRowElement`, one element for the whole
line) with text wrapped inside cells (`TableWrap`). ASCII-style borders were chosen over continuous lines because the
continuous version misaligned text in the first rows. Column widths: natural widths when they fit; otherwise each
column gets at least its longest word (up to an equal share) and at most its natural width, the rest is shared in
proportion to the amount of text, then single columns of width move between columns while the table gets shorter
(wrapped as the grid wraps). Equal shares of the wide columns (the earlier rule) made a column of long descriptions as
narrow as one of short notes, so its rows were tall and the notes half empty; equal shares are still used when they
give a shorter table. The work is bounded, so typing in a large table stays quick.
**While a cell is edited its column does not get narrower** than it has been during the edit (unless its text gets
shorter): the best layout for each new text could take width from the column being typed into, which looked as if
more text shrank it (a search over many tables found it often).
- **Every character on its own columns.** A grid row is drawn run by run; a character drawn wider or narrower than the
  columns it is counted for (an emoji or symbol from a fallback font, a non-breaking hyphen) is drawn alone, made
  smaller to fit or centred: drawn inside a run, it pushed the rest of the run into the next characters ("(" over a
  link) or over the cell's border; it sits on the text's baseline (a fallback font's own put a non-breaking hyphen low,
  like "_"). Emoji shown as emoji by default (✅ ❌ ⭐, East Asian Width W) count as two columns, and a character above
  U+2000 the editor's font lacks counts as wide as its fallback font really draws it (measured once per character,
  `SymbolWidths`): ✔ ✖ ◍ come from the emoji font about two columns wide, and counted as one they were shrunk to dots.
- A grid row is **not editable in place** (one source line ↔ many drawn lines). Editing goes through the cell editor
  (double click / command). The caret on a grid row is hidden (`CaretBrush` transparent) and **the current cell** — the
  one whose source contains the caret — is outlined instead: cells are what operations act on (editing, Tab). A click
  puts the caret into the clicked cell's text. The outline lies on the grid's own lines (the middle of the │ borders and of
  the +---+ lines above and below, measured where the neighbouring rows really are). The header outline ends on the
  upper stroke of `=`, and the first body row begins on the lower stroke. Outlines snap to device pixels, and the
  cell editor's background fits inside the right edge. Neighbouring body frames share their edges. The editor's current-line band is turned off on grid rows (it covers the whole
  row element including its bottom border, which looked shifted down).
- **Moving between cells like in a spreadsheet:** on a grid row the arrows go from cell to cell (Left/Right stop at
  the row's edge to the previous row's last / next row's first cell, Up/Down keep the cell index), the separator is
  skipped and past the table's edge the caret goes to the line before/after it; Enter edits the current cell. A double
  click edits the cell with the caret where it was clicked (nothing selected); F2 and Enter select the cell's text. Without this the row, being one element, sent the caret to its first or last cell.
  Backspace clears the current cell and edits it, Delete only clears (the spreadsheet convention; user's decision).
  An editor always open in the current cell (the caret in a cell = editing, as in a Word table) was considered and
  not done: the arrows would move through the text instead of from cell to cell, and Shift+arrows, Delete, Copy and
  the style commands would act on the editor's text, not on the selected cells — two models in one table.
- **Images in tables are shown as their text** (italic) in every view — as text, as a grid and in the cell editor —
  because a grid cell cannot hold a preview; before, the preview appeared in some views and not in others.
- **Selecting text in a grid** is a separate display-only selection (`GridTextSelection`): drag inside one cell selects
  its shown text, across cells selects whole cells. Ctrl+C copies shown text for a partial selection. Copying whole
  cells, including the current empty cell, puts Markdown rows and an HTML table on the clipboard.
  Shift-click and Shift+arrow extend a rectangle of whole cells from the selection anchor. Shift+arrow moves the
  active end, skips the separator row and stops at table boundaries. Ctrl-click opens a link or starts a fresh
  selection at the clicked cell.
  Select column / Select row use this selection in a grid (the source ranges the text mode highlights are not drawn there).
  Delete clears the contents of the selected cells in one undo step. The table and the cell selection stay in place.
  Remove rows acts on all selected body rows. Remove columns acts on all selected columns, removing the table if
  they span its full width. Undo restores the previous cell selection after clearing, formatting, pasting, cutting
  cells, or deleting table structure. Redo restores the selection that the original command left.
- **Commands act on the selected cells.** Styles (Ctrl+B…, highlight), clear formatting and convert style apply to the
  cells selected by Select column / row or by dragging in a grid (part of one cell maps back through the hidden
  markup), and the selection stays, so the next command applies to the same cells. In a grid without a selection they
  apply to the current cell. A header cell is bold as a whole in the model (as the grid draws it), so adding a style
  there is not mistaken for a change of its boldness.
- **Selected cells are outlined** on the grid lines, like the current cell, not highlighted: the text stays readable and its styles
  visible. Part of one cell's text is highlighted as text.
- **Editing a grid cell looks like editing in place**: the cell editor has no frame and the cell's background, lies
  exactly over the cell's text (inside the current cell's outline), wraps at the cell's width and is as tall as the
  text. Every change is written into the row and the popup adopts the new column width in the same input turn, before
  layout. This keeps short text from briefly wrapping at the previous width. The whole edit
  is one undo step (Ctrl+Z puts the row back exactly as it was).
- **Keys of the cell editor** (user's decision): Enter starts a new line in the cell (a `<br>`), as Shift+Enter does;
  Ctrl+Enter, Esc or a click elsewhere end the edit and keep it, like in a spreadsheet (Shift+Enter alone was not
  discoverable). Tab / Shift+Tab and an arrow at the edge of the text (before the first or after the last shown
  character, on the first or last drawn line) go on to the neighbouring cell, still editing. **Save (Ctrl+S) and Save all do not end the edit**: the cell's text is written into its row
  and saved, and what is typed afterwards is an undo step of its own. A click on the menu or the
  toolbar does not end the edit: the style commands (bold, highlight, clear formatting…) apply to the text selected in
  the cell editor. Copy, paste and Select all also operate inside the cell editor. Copy balances style markers
  around the selection so pasted paragraphs keep their formatting. (The popup's light dismiss is not used: it swallowed the
  click, so such a click only closed the editor and the style went to the whole cell. A menu's items are in a popup of
  their own, whose clicks reach the window too.) The cell editor is a child of a clipped canvas above the document.
  Opening or dismissing it from a pointer event is deferred until the event has finished routing. Caret requests
  adjust the scroll offset after input. Document scrolling moves the editor with its cell and ends the edit when
  the editor's anchor leaves the viewport. The mouse wheel always scrolls the document, including over the cell
  editor. Leaving the window also ends the edit.
- **A style over a `<br>`** (`==one<br>two==`) is one span in the row, but in the cell editor a span cannot cross a
  line break and its markers showed. The editor gets the style closed and opened again around the break
  (`==one==` / `==two==`), and saving joins it back where those markers are still as made, so the row is written as
  before. A change that would break the row is not written and
  is reported on the status bar. Trailing spaces take their full character width and can widen the column during
  editing. They wrap once the available width is used. The source
  treats spaces at the outer edges as cell padding and preserves spaces inside the content, including around a
  line break. The grid and cell editor use the same visual wrap positions. A visible cell opens at its current
  position. When it grows past the viewport, scroll the document
  first to make room. The editor itself scrolls once the document cannot make enough room, with the same wrap width.
  True in-place editing would need
  a caret, selection, input and IME of our own for grid rows — AvaloniaEdit lays a line out as one flow of elements,
  and cells side by side cannot be expressed — so it is not done.
- **Clipboard:** copying selected cells puts Markdown rows (plain text with outer pipes, a header with a
  separator) and an HTML table (Windows "HTML Format", others text/html) for Word and Excel. With no text or block
  selected, Copy takes the current cell in either table view. Copy column writes the same formats for the current
  column, including its header. Pasting Markdown rows, an HTML table (Word, web), or tab-separated text (Excel)
  overwrites from the top-left selected cell or the current cell; several lines without tabs are one column (Excel
  copies a column so; pasted as text they broke the row). The clipboard determines the footprint, and the
  table gains rows or columns only where that footprint runs past an edge. The separator stays in place. Outside a
  table, pasted Markdown rows or HTML become a new
  Markdown table. Cut copies the selected cells and clears their contents, retaining the rows, columns, and selection.
  `TableClipboard` holds the conversions. A pasted table's first row becomes the
  header only when the source marked it as one (`<th>`/`<thead>`, or a Markdown separator); otherwise the new table
  gets an empty header and every pasted row stays a body row.
  **Text pasted into a cell stays in the cell** (also Paste as text): a `|` is escaped and a line break becomes
  `<br>` (a `|` split the cell). Formatted text from Word that is not a table goes into the cell at the caret as
  Markdown, its paragraphs and list items as lines of the cell (they became rows of their own, without their bold).
  Nothing is pasted onto the separator row. A table inside a pasted cell gives a line per row (` · ` between cells).
- **Insert table** puts the table on lines of its own with blank lines around it (in the middle of a line the rest
  of the line was joined to its last row); in a table it goes after the table, because a table cannot hold one and
  inserted in a row it split the row.
- **Split table** (at a body row): a blank line ends the first table, the second starts with copies of the header and
  the separator (column names and alignment stay).
  The document selection is not used because it can only take whole rows.

**Structural edits — minimal diff** (`TableEditor`): new cell `|  |` (separator `| - |`), existing cells are never
re-padded, deleting a column cuts only its segments. Physically aligning a table in the source is an explicit command
("Format table") only.

**Cell editor** (`MainWindow.CellEditor.cs`): a popup editor sized so a scrollbar is rarely needed (up to ~110
characters wide, up to 75 % of the view tall). It shows the cell's Markdown without hidden quotes or escapes added for
display; style shortcuts work inside. Saving goes through `TableCellEdit.ApplySource`, which guarantees the table is
never broken: bare `|` escaped, backticks that would swallow following cells escaped, trailing backslash doubled; the
row must keep the same number of cells and the other cells unchanged — otherwise nothing is written and the reason is
shown. Line breaks (Enter) are saved as `<br>`; an unchanged cell keeps its tags as written. Hints in the editor
are minimal (no style hints).

**CSV files** (.csv, .tsv, .tab, or Display as → CSV) are shown as tables with the same views as Markdown tables
(aligned columns without word wrap, a grid with it, the cell editor, Tab between cells, row and column commands,
copy/paste of cells), through the same model (`TableSyntax.Csv`: no separator row, literal cells). The source is
written only where something changes: a command rewrites only the lines it touches, and in them only its fields
(`CsvEdit`); a value is quoted only when it must be. Quotes around a field and the first of a doubled quote are
hidden markup, as `**` in Markdown (raw mode shows them). The delimiter is detected (`,` `;` tab `|`); the first row
is a header when it looks like one (names, none repeated, none a number), with a toggle kept in the session. A few
columns without a name (merged header cells of a spreadsheet) still allow a header when most columns have a name and
a column of numbers has a text name above it; an empty last column of lines that all end with the delimiter is no
column at all (and gets no padding after it: it lay outside the grid row and broke double clicks). A field
over several lines cannot be shown in a line-per-record table: such a file is shown as text, with a notice. No
Markdown applies in CSV (styles, lists, typing rules); Enter in the cell editor ends the edit (a record is one line).
A CSV file is **always a grid** and its lines never wrap (a record is a line): a table wider than the window scrolls
sideways instead of being cut off at the window's edge (with word wrap on, a grid cannot scroll sideways). Word wrap
(Alt+Z) chooses for it whether the columns share the window's width (their text wraps in the cells) or have their
full width. Sharing the width, a CSV grid may still be wider than the window (it scrolls): a column keeps the
words of its typical cell (95 of 100 cells have no longer word) and the parts of its header's words (split after a
hyphen: `keyboard-` / `intensity`), up to 12 cells, and is at least 6 wide (or its whole text), so words are rarely
cut into pieces to squeeze every column into view (4 cells, the minimum of a Markdown grid, which cannot scroll, made
unreadable columns). Not the longest word of the column: one odd value ("not a number" among small numbers, a URL
among titles) widened the whole column, and with a limit of 20 a 24-column dictionary needed 430 characters, more than
a 3440 px screen. A word longer than its cell is cut after a hyphen when one is in reach (Markdown grids too).
Opening a large file (12 000 records × 24 columns) is kept quick: the text of the columns is read once per model
(not again when the width changes as the window opens), the padding after delimiters is added in the alignment pass,
and plain characters are counted without a Unicode lookup. A double click on any cell edits it; the header row is underlined with `+===+` (it draws the line itself,
there is no separator row), and once scrolled out of view it is **kept at the top** (`StickyHeader`, as a spreadsheet
freezes its first row; clicks there do not reach the lines under it). The current cell is known as soon as the file
opens (Enter edited nothing until the caret moved). A Markdown table wider than the window is still cut off when
words wrap: its paragraphs need word wrap, which rules out scrolling sideways.
**Irregular CSV files are told, marked and repaired only on request.** The usual number of fields is the most common
one (`CsvDocument.Check`); rows with fewer or more fields and empty lines (in a file of more than one column) are
counted in the info bar, and their missing or extra cells are tinted in the grid. Nothing changes by itself (the file
may be read by a program that expects it as it is): the bar offers *Next* (the caret to the next such row, on its first
marked cell), *Repair* and *Leave as is*; the same are in the Table menu. Repair (`CsvEdit.Repair`, one Ctrl+Z) pads
short rows with empty fields, removes extra fields only when they are empty and deletes empty lines; a row with text
in its extra fields is left for its author, since only they know where that text belongs. Lines above the header
(a title, notes) are not moved out of the table: a CSV file has no "outside", so that could only delete them. A quoted
field that does not end on its line (several lines, or a missing quote) shows the file as text, and the bar names that
line with *Go to the line*.

**Alt+Q / long-line wrap never touch tables.** Long table rows are left long; with word wrap on they are shown as a grid.

---

## 7. Line breaking of paragraphs (git-friendly)

**Decision:** paragraph wrapping applies to **new text only**. Modes: one line (default), 80, 120, one sentence per
line (semantic line breaks). Settings are global; Markdown and plain text only, never code.
**Why:** reflowing existing paragraphs rewrites many lines and pollutes diffs. Semantic line breaks are the most
diff-friendly mode.
- While typing in width mode, overflow joins the next line of the same paragraph if the combined line fits.
  Otherwise the overflow starts a new line. This leaves the rest of the paragraph in place.
  A paragraph that was already one long line stays one line.
- Sentence mode breaks after `.`, `!`, `?`, `…` followed by a capital, but not after abbreviations (np., m.in., e.g.),
  initials, or inside inline code.
- **A broken line never starts with something Markdown would read as a block** (`#`, `-`, `1.`, `>`, `|`, ```` ``` ````),
  and breaks never split an inline span (stars would show). Headings, tables, code, HTML and YAML front matter are skipped.
- Alt+Q reflows the paragraph(s) at the caret, on request only.
- **Long lines are not a problem to warn about.** One line per paragraph is a legitimate style, and lines over
  AvaloniaEdit's 3000-character limit render fully (§12). There is no warning bar.
- **The convention is a key Markdown setting, so it is on the toolbar** (prose files only):
  - "Line breaks at edit:" — a combo box with the setting for new text: Disabled / 80 / 100 / 120 columns / After each
    sentence. The toolbar has the short names; the full ones ("Disabled (one line per paragraph)", "Break after each
    sentence") are in the tooltip and in Edit → Line breaks at edit. The default is Disabled. Word wrap (View) is on by
    default, so one-line paragraphs and wide tables fit the window.
  - Nothing on the toolbar about the open file (user's decision: too much information). A "Current file:" drop-down
    with the detected convention and a ⚠ when it differed from the setting was removed.
  - Converting is in Edit → Line breaks at edit: "Convert to one line per paragraph / 80 / 100 / 120 columns /
    sentence per line". Converting to a width or to sentences splits long lines; converting to one line per paragraph
    joins the lines of each paragraph (an explicit command, so allowed). URLs are never cut and no word changes; a
    "Show word diff" button proves it. When there is nothing to convert, nothing changes and only the status bar says
    so (no "split 0 lines" notice).
  - The status bar shows "Longest line: N" for Markdown files. Detection runs 600 ms after typing stops.
- **Long lines are read with the editor's word wrap** (View → Word wrap), which wraps paragraphs on screen and draws
  tables as grids. A **soft "hybrid" wrap** (breaks at 120 kept in the buffer with an invisible marker, joined on save)
  was assessed and **dropped by the user's decision** in favour of word wrap: it would need a mapping between editor
  and file lines in every feature (diff, change bars, search, go to line); if ever revisited, keep the logical text in
  memory rather than a shadow `.tmp` file (untracked file in git, sync tools, stale after a crash).

---

## 8. Diff and git

- **Diff is a view mode of the current document**, not a separate window. Each side is a live document (editable,
  recomputed as you type) or read-only text (HEAD, index, disk version, a commit). Copy blocks left/right and revert
  change/all, like WinMerge. Synchronized scrolling on by default.
- Diff commands appear on the **main toolbar** after a separator only while comparing (no separate diff toolbar);
  commands that make no sense outside a comparison are disabled. Menu items and toolbar buttons are greyed out when
  not applicable — everywhere.
- **Lines are matched as WinMerge and git do**, after the plain line diff (DiffPlex, Myers): inside a changed block
  (lines deleted and others inserted in one place) the lines are paired by similarity, in order (character-pair Dice
  coefficient, indentation and case left out, ≥ 0.5; the pairing with the most similarity overall). A line with no
  similar line on the other side is shown as deleted or inserted (red / green), not as changed; paired lines get the
  character diff, the caret's counterpart and the scrolling follow the pairs. A block with nothing alike at all (or
  larger than 250 000 line pairs) is paired in order, as before. **Why:** by position the first old line was compared
  with the first new one whatever they were, and the marked character changes were nonsense (user's report). An
  inserted or deleted block that could equally stand a line higher or lower is moved to where its edges are blank
  lines (git's slider heuristic): a new method ends with its own blank line, not the previous method's `}`.
- **F7 / Shift+F7 stop at the last and the first change** (the status bar says so) instead of wrapping around: in a long
  review a jump back to the top lost one's place (user's decision).
- **Refresh (F5 while comparing; Compare menu, toolbar)**, WinMerge's: what the comparison was made of is read again
  (the file on disk, HEAD, the index) and compared anew. Open documents are compared live as they are edited; the
  snapshots are what can go stale (a file changed by another program). F5 is "Reload from disk" outside a comparison.
- **Bottom line panel** shows the current line from both sides across the full window width with changed characters
  highlighted; resizable by dragging.
- **Word diff** (`git diff --word-diff` semantics: a word is a run of non-whitespace) is one read-only text with
  deleted/inserted words; it follows edits of the working copy. Lines are compared first, words only inside changed
  blocks. It shows that re-breaking lines changed no words. The word view is always wrapped (one text, nothing to
  align), the change F7 / Shift+F7 went to is outlined, and the bottom line panel is hidden there (the word view shows
  both versions already). Switching between the modes keeps the place (the current block's change, or the caret's line).
- **Reverting in the word view** (Revert change, Alt+Right, and "Revert this change" on a right click, also side by side):
  only the change at the caret goes back, exactly as it was, whitespace included — not its whole line, which with one
  line per paragraph would be the whole paragraph. The word diff keeps, for every change, the range of the new text and
  the old text that replaces it (`WordRevert`); whole inserted or deleted lines are reverted as lines. It was disabled
  at first because the word view is one combined text with no sides to copy between.
- **The word view can be edited** (when the working copy is editable): everything but the removed runs is the new text
  itself, so an edit there is made in the working copy at the same line and column (its line endings kept) and the
  word diff follows. Removed runs are not in the file and are read-only; a deletion over them takes only the file's text.
  The runs are text segments that move with the edits until the diff is computed again after a pause; a recomputed word
  view with the same text is not replaced, so the caret and the view stay. Any edit of either side discards a diff
  still being computed on a worker: its runs are of the old text and would map the next edit to the wrong place.
- **The document map follows the comparison**: it shows the working side (or the word view) and marks the changed
  lines — added green, removed red (a line where lines are missing), changed amber — above the frame of the visible part.
- **Next / previous change brings the change itself into view:** the caret goes to the block's first changed character
  (the common beginning of the two lines when a line is too long for the character diff) and the view scrolls
  horizontally to it. With one line per paragraph a change is often far to the right; going to the line's start or only
  moving the caret looked like the command did nothing.
- **Closing never closes the compared file by surprise:** while a file is compared, the first close (Ctrl+W, ✕ in the
  file list, its menu, a middle click) ends the comparison and only the next one closes the file; the file header's ✕
  is hidden then, leaving only the comparison's ✕.
- While comparing, only Undo/Redo of the editing commands are allowed; they go to the editable side (so "Revert all"
  is undone by Ctrl+Z, also in word mode).
- **Git panel:** unstaged/staged lists, commit message, Rescan / Commit / Push. File context menu: log, diff vs HEAD,
  stage/unstage, revert (with confirmation), remove from repo = `git rm --cached` (the safer variant: the file stays on
  disk). No credentials are requested; push relies on the user's credential manager.
- **A row of the Git tab shows its changes as a git comparison:** unstaged = index ↔ the file itself (opened when it is
  not open, so its side is editable and Alt+Right takes a change back from the index), staged = HEAD ↔ index (two
  snapshots: the index is not edited as text). "Diff vs HEAD" is down during either, and "Diff vs version on disk" is
  about that file: **in a git comparison the active document is always the compared file** (opened when it is not, for
  staged changes too; only a file deleted from the work tree has none, and then "with disk" is off). In a window
  started on a repository (Explorer's "Eel-ditor Git"), files opened only to be compared (`OpenedToCompare`) do not
  make it save its session over the user's; a file the user opens (Open file, Ctrl+O) does, as before.
  **Why:** two read-only snapshots left nothing to do but look, the toolbar did not say what was shown, and "with
  disk" compared whatever document happened to be active. **Open file** (and a double click) leaves the comparison
  and shows the file in the editor: selecting the row already shows the changes, so both used to end in the same view.
  Only a click shows a row's changes: a rescan (after a save, a file opened, F5) gives the lists new rows, and the
  list selected the equal row again, which brought back a comparison the user had left (a file opened from Explorer
  stayed hidden behind the comparison of another). **A file the user opens** (Explorer's "Open with", File → Open,
  Recent, a drop, a link) is shown to be edited: a comparison over it ends, a comparison still being read gives way.
  A slower comparison still being read does not come back over a later click.
- **Repository log** (Git panel → Log, Compare → Repository log), TortoiseGit-like: the selected commit's whole message,
  hash, parents, author with e-mail and committer; its files; for a file (double click: the changes) Show changes,
  Open this version, Compare with working copy. Two commits selected (Ctrl+click) list the files that differ
  between the oldest and the newest of them, and Show changes compares those two versions. "Load more" goes 100
  commits further back.
  The lists and details are in the editor's font: hashes, dates and counts are of fixed length and line up in
  columns. The filters, buttons and menus use the interface font (asked for: the whole window had been in the
  editor's font, which was too much for controls). When the filters need a second row, both date fields (with
  Clear) move there together. The details are separate
  fields (label dimmed, value selectable so a hash can be copied), a rule, then the message as plain text, not one
  block of text. Colours only where they carry meaning: hashes amber (as `git log` prints them), dates dimmed, the
  size `+added -removed` green/red (`--shortstat` against the first parent, so a merge counts what it brought in,
  like its file list; the number of files in the tooltip), the file's change coloured as in the Git panel, and the
  branches and tags pointing at a commit as framed labels (HEAD blue, local green, remote violet, tags amber).
  A **branch graph** left of the hashes: each lane waits for one commit, a commit takes the leftmost lane waiting
  for it, its first parent continues there and further parents get the first free lanes, so a lane keeps its colour
  down the list (`GitGraph`, state carried across "Load more"). It is hidden while filters list only some commits:
  lines between them would join commits that are not parent and child.
  The **date column** shows the author's date or, after a click on its header, the commit's date (`%cI`: when the
  commit was made in its present form; a rebase, cherry-pick or amend makes it later), as TortoiseGit's two date
  columns; the choice is kept. The date a commit reached the branch (by a merge) is not a property of the commit,
  so it is not offered. The **font size** of the lists and details is the user's (Ctrl+wheel, Ctrl+plus / minus,
  Ctrl+0, the A− / A+ buttons at the right edge of the filter bar, apart from the filters as a display option;
  kept in the settings); the filter bar keeps the window's, and the columns follow. The title bar names the folder,
  then the current branch.
  **Refresh** (F5) and **Pull** at the right of the filter bar, before A− / A+ (asked for: the log stays open while
  work goes on elsewhere, and new commits from the server are looked at in the log). Refresh reads the branches and
  commits again, keeping the selected commit, and the Git tab's status too; Pull is the Git tab's, with its questions
  over the log. Other repository commands stay in the Git tab.
  **Filters** above the list, done by git (so they search the whole history, not the loaded page): which commits
  first (all branches, or one branch or tag; the current branch is listed under its name with a blue "HEAD" label,
  as in the list of commits, and chosen by default; it was a separate "Current branch" item, so the branch appeared
  twice, and bold did not stand out in a proportional font), then, after a wider gap, how they
  are filtered: "Search…" followed by where (in the message, in the author, in a commit hash; case-insensitive,
  fixed string; git ANDs `--grep` with `--author`, so the field is chosen rather than both searched); a path, a
  separate field because git ANDs it with the text (commits about X that touch this file), where a file is
  followed through renames (`--follow`) and a directory is not (git follows one file only); a range of days. Typing
  filters after a pause, Enter at once. The hash does not filter: it finds the commit (`rev-parse`) and
  selects it, loading further back, because the commits around it matter. Compare → "File in repository log" opens
  the log on the current file; its file is selected among each commit's files. Each file shows its lines
  `+added -removed` (`--numstat`), "binary" when git counts none.
  **Commands on commits** (context menu of the list): copy the hash (also Ctrl+C; several commits: one per line)
  or the whole message; checkout of a local branch at the commit, of a remote one (as a new local branch tracking
  it: `switch --track`) or of the commit itself (detached HEAD, confirmed with an explanation, because new commits
  there belong to no branch); new branch (switched to by default) or tag (annotated when given a message) at the
  commit; reset of the current branch (soft / mixed / hard chosen in a dialog, mixed preselected as in git, hard in
  red); revert and cherry-pick of the selected commits (confirmed with their list; a merge against its first parent,
  `-m 1`, i.e. what it brought into the branch). Names in commands are quoted (Checkout branch „works”): bare,
  a branch name read as part of the command. A dialog about one commit shows its hash in amber and subject in bold. Like pull, the commands that touch files ask first when documents
  of the repository have unsaved edits, then reload the files git changed and refresh the Git tab; every command
  shows in the git console, which opens when one fails. A revert or cherry-pick stopped by a conflict is left to the
  conflict bar and the terminal (`--continue` / `--abort`, said in the console): no sequencer UI. Merge, rebase (both only
  through Pull), branch deletion and push of tags are not offered here.
- **Blame** (Compare → Blame): a column left of the line numbers with the commit that last changed each line (short
  hash, date, author; the label on the first line of a block in view, blocks of one commit shaded alternately, the
  subject in the tooltip). It is the blame of the text as it is in the editor (`git blame --contents`), so lines
  changed since the last commit say "not committed", and it follows the edits after a pause and the document shown.
  A click opens the repository log at that commit (loading further back until it is found).
- **Git panel toolbars**, one per section: Rescan, Stage, Pull, Log, … above the unstaged list; Unstage, Commit, Push,
  Console under the "staged" header, followed by the commit message. **Why:** one row of seven buttons usually wrapped,
  and the split shows what each button acts on. Git's commands keep git's English names in
  every language (the user's decision: they are the words of git itself); tooltips explain them. Stage / Unstage act on
  the files selected in the lists below.
- **Pull does the safe case at once and asks about the rest** (it was `--ff-only` only, which left diverged branches to
  the terminal). `fetch` first; then a fast-forward that touches no uncommitted change just happens. When it would touch
  one, "Stash + Pull" is offered; when both branches have new commits, Rebase or Merge (both with `--autostash` when
  there are uncommitted changes). Nothing that can leave conflict markers happens without a click. A merge or rebase
  stopped on a conflict offers Abort; otherwise the branch line says it is in progress, and the "…" menu has Continue
  and Abort. Stashed changes that do not apply cleanly are reported (git calls that a success) and stay in the stash.
  `--autostash` does not restore what was staged as staged. Files the pull changed are reloaded (or reported as changed
  on disk when they have unsaved edits). The setting `pull.rebase` is not read: the question is asked each time.
- **Submodules:** after a pull, only the submodules the new commits changed or added are offered for
  `submodule update --init --recursive`; one left uninitialized on purpose, or holding the user's own work, is not
  nagged about. The "…" button has update (all) and sync.
- **The branch name is the branch switcher** (a drop-down: local branches, remote ones without a local branch, new
  branch). **Why:** it is where the eye looks for the branch, and the button rows are full. A switch that git refuses
  (changes would be overwritten) is left as git says it, in the console.
- **Amend is a checkbox** by the commit message, not a menu command: it changes what Commit does. Ticking it fills an
  empty message with the last one. It asks first when that commit is already on the server, and refuses if HEAD moved
  since the box was ticked.
- **Push offers what git would refuse without it**, instead of separate commands: `--set-upstream` for a branch that
  tracks none; after a rejection it fetches and looks at the remote's extra commits. If the local branch had all of them
  once (reflog: they are its own versions from before an amend or rebase), "Force push" is offered
  (`--force-with-lease` pinned to the commit shown). If any is somebody else's, only Pull is: force would destroy work.
- **The "…" menu** has what is used less: continue / abort, fetch --prune, merge a branch into the current one (asked,
  autostash), delete a local branch (`-d`; `-D` only after a second question; remote branches are not deleted), stash
  (new files included), pop, the list of stashes with apply / pop / delete, and the submodule commands.
- **git never opens an editor** (`GIT_EDITOR=:`): its default messages are kept.
- **Git console** (like Git GUI's output window): every git command started from the editor (stage, unstage, discard,
  untrack, commit, push, pull) is shown as typed in a shell, with git's output and whether it succeeded. It opens by
  itself for commit, push and pull and when a command fails (instead of message boxes); the Console button opens it
  any time. **Why:** a push that seemed to do nothing gave no feedback at all; a commit (only a dim line under the Git
  tab, now with the new commit's hash) left the user unsure whether it was made. Its font size is the repository log's
  (one setting, A− / A+, Ctrl+wheel, Ctrl+plus / minus / 0): both show git's text. Web addresses in git's output (the
  server's "create a pull request" link) are underlined and open with **Ctrl+click** (a plain click selects text, as
  in the editor).
- **A submodule with only new files of its own is not listed as changed** (`--ignore-submodules=untracked`), as in
  TortoiseGit: they are the submodule's business, not this repository's. A submodule with another commit or changed
  tracked files is still listed.
- **Delete** (Git tab's file lists and the open files' menu): after a question naming the files (and warning about
  unsaved changes) an open file is closed and the file goes to the Recycle Bin (Windows; elsewhere deleted for good,
  and the question says so). An untracked file had no other way out of the Git tab's list.
- **A file changed on disk while edited: "Merge"** (next to reload / compare / keep mine) is a three-way merge of the
  text the edits started from (`EditorDocument.BaseText`: as opened, saved or reloaded), the editor's text and the
  file. **Why the base:** with two versions only, a line present in one could be added there or deleted in the other.
  The bar says beforehand whether it merges cleanly or has conflicts; conflicts are announced again before they are
  put in (`<<<<<<< your version` / `>>>>>>> on disk`, resolved with the conflict bar, also outside repositories), and
  saving with markers left asks. The result is one undoable edit, never saved by itself; undoing it brings the
  "changed on disk" bar back. By lines, with our own diff (no git, no temporary files). Not offered for binary files,
  without unsaved changes (reload is the same), or when the base is unknown (a restored backup of a file that changed
  meanwhile). In a comparison with the disk the editor stays on the right (as `git diff` and VS Code: left is the
  reference, right is what you keep), and the headings say which is which and when the file was saved.
- **Merge conflicts:** marker blocks highlighted, a bar to move between them and resolve (current / incoming / both),
  then offer `git add`. Git features are disabled outside a repository.
- `GitService` runs git at below-normal priority, results cached per repository and refreshed after save, on
  activation and when `.git/index`/`HEAD` change.

---

## 9. Commands, shortcuts, localization

- Every user action is an `AppCommand` (id like `file.reload`, `edit.undo`) reachable from menu, toolbar and keymap,
  with Visual Studio-style two-step chords supported.
- **AltGr always types.** On Windows AltGr = Ctrl+Alt; when Ctrl+Alt+key produces a character in the current layout,
  the character is typed and no shortcut fires (`KeyMap.IsAltGrText`). Commands therefore have non-Ctrl+Alt shortcuts
  (Ctrl+Shift+…, F-keys); Ctrl+Alt remains only as an alias and for non-character keys (arrows, Backspace, Delete).
- Shift+Insert / Ctrl+Insert work as paste/copy.
- **All UI text goes through `Loc`** (`Lang/<code>.json`: `pl`, `en`, `isv`, `isv-Cyrl`). Missing keys fall back to English,
  then Polish. A test checks that keys and `{0}` placeholders match Polish. Interslavic notes are in `Lang/isv-notes.md`.
  `isv-Cyrl.json` is generated from `isv.json` (`py tools/make_isv_cyrl.py`; official Cyrillic alphabet, git terms, key
  names and Markdown syntax stay Latin): edit `isv.json` only, then regenerate.
  `IsvCheckTests` runs `isv.py check` of the isv-translator skill on `isv.json` and on the website translation, with
  the accepted words in `tools/isv-allow.txt` (instructions alone did not stop mistakes). Skipped without the skill.
  One word per concept: *redok* line, *red* table row, *větka* branch, *commit*, *aktualny* current, *odstraniti*
  delete; standard orthography only (no etymological letters).
  Interslavic UI rules (user's decisions): buttons and menu items are imperatives (*Anuluj*, *Kopiuj*, *Vstavi*),
  never infinitives (infinitive only in yes/no questions); *Kopijuj* (dictionary *kopijovati*, not *kopiruj*); *Izsěči* for Cut; *iz diska*
  (from the disk, not *s diska*); *vo vsih* before *vs-*; verbal nouns of the imperfective for ongoing actions
  (*pisanje, vstavjanje, odstranjanje*); strikethrough is *izčrknuty* (a dictionary word; *prěčrknuty* does not exist).
  Labels are short; explanations (including Markdown syntax such as `==text==`) go into tooltips, never into the label.
  Buttons on info bars are a word or two ("Reload", "Hide"). Info bars are for things that need a decision (file
  changed on disk, mixed EOL, lossy decoding), not for styles the user may well want (long lines).
- **Everything shown about the text follows the text, including Ctrl+Z.** A notice about a result ("Split 8 long
  lines…") goes as soon as the text changes; state derived from the text (line endings, the file's line-break
  convention, the longest line, conflicts, the dirty marker) is recomputed from the text after edits (debounced),
  never kept from the last command. Choices the user made ("Leave as is" for mixed endings) are kept.
- **Insert special character…** (Edit menu): any Unicode character, category by category (punctuation, spaces and
  invisible characters with their names, arrows, mathematics, scripts, numbers, currencies, Latin with diacritics,
  Greek, Cyrillic, box drawing, shapes, symbols, technical, emoji), never all mixed together as in Word; recently used
  first; a search takes the character itself or its code (U+2713). A click inserts at the caret and the window stays
  open. .NET has no Unicode character names, so there is no search by name.
- **Find bar scope "Selection"** is a remembered range (anchors that survive Replace All inside it), set from a
  multi-line selection when the bar opens, or from the editor's selection when "Selection" is chosen by hand (an empty
  selection keeps the remembered range). Find, Find All, Replace and Replace All stay inside it; switching documents
  drops it and goes back to "Document". A selected match is replaced only if it is a match in the whole text (a
  whole-word match must not continue past the selection) and lies inside the scope.
- Comparison commands say what they do: "Diff vs HEAD", "Diff vs version on disk", "Diff vs another file…".
- **Menus are shallow where work happens often:** tables have a top-level Table menu; the Markdown menu lists the
  heading levels in place (no submenu); the plain-text view of Markdown is a View option.
- **One place per setting:** Preferences holds only what has no menu (theme, language, font, large files); tab width,
  spaces and automatic reload live in the Settings menu only. Every window and dialog uses the app's grey background
  (`ChromeBrush`), never the theme's near-black default.
- Window title: app name first, then the file name.

---

## 10. Cyrillic

- **Convert** (Edit → Latin ↔ Cyrillic): Russian, Ukrainian, Serbian, Interslavic and Polish Cyrillic A/B
  ("Polska cyrylica 2.0"), in one list without separators. Changes the text (undoable).
- **Show Latin text in Cyrillic** (Encoding menu): the same alphabets, display only; the file is unchanged and **the
  editor is read-only** while it is on (editable Cyrillic was tried and withdrawn: a mixed mode). **Markdown
  formatting stays**: the Cyrillic generator runs after the Markdown ones, leaves hidden markup and code in Latin,
  cuts words where a style changes, keeps each word as wide as its Latin source in table rows (alignment), and grid
  cells are converted through `MarkdownView.WordTransform`.

---

## 10a. Export (HTML, PDF)

- File → Export to HTML / PDF. The HTML comes from **the editor's own Markdown parser** (`MarkdownHtml`), so the export
  shows what the editor shows (same emphasis rules, tables, `<br>`, footnotes, tasks); no Markdown library is added.
  Blocks: headings, paragraphs, nested lists, quotes, fenced code, tables, rules. Raw HTML is escaped. Non-Markdown
  files are exported as preformatted text.
- **PDF is printed by a Chromium browser in headless mode** (Edge on Windows, Chrome/Chromium elsewhere) with a
  throw-away profile: best layout of tables and text, no PDF library. Without such a browser the user is told to
  export HTML instead.
- Privacy: the page has a Content-Security-Policy allowing only local files (`img-src file: data:`), so remote
  images are not fetched; relative image paths resolve through `<base href>` to the document's folder.
- **File → Print** (trial): the same page (an HTML file: the file itself, with `<base href>` added) goes to a temporary
  file opened in the default browser, with one inline script that opens the browser's print dialog (print preview,
  printer, margins, Save as PDF). **Why:** Avalonia has no printing; the browser's dialog is better than anything we
  would draw, and no library is added. The export pages stay without scripts.

## 10b. Preview (HTML and Markdown)

View → Split direction sets one remembered layout for HTML preview and the secondary editor pane.
The divider stores the second pane's share along the selected axis. Each pane has a minimum of 200
device-independent pixels along that axis.

- View → Secondary pane opens a passive, read-only editor. The open-files context menu chooses its document,
  and View → Swap main and secondary panes moves the secondary document into the main editor for editing.
  Two views of one file share its text and undo history, with independent caret and scroll positions.
  Its header says "Read-only" in words (a padlock was not clear); typing, Delete or Paste there puts "This pane is
  read-only. Edit the text in the main editor." on the status bar. Paste and Cut with the keyboard in that pane went
  to the main editor, out of sight; they are refused there.
  HTML preview, the secondary editor, and comparison are mutually exclusive. Opening one closes the current mode
  so the window shows at most two document panes.
- View → HTML preview (Ctrl+Shift+V, as in VS Code) renders the current file to the right of or below the text: an
  HTML file as itself, a Markdown file through `MarkdownHtml` (the same rendering rules as the export).
  Its split proportion and visibility are remembered. ✕ on its bar closes it.
- **Live preview:** edits mark the preview dirty and the next render takes the latest snapshot. Larger snapshots are
  converted and parsed off the UI thread, as are preview image loads. Markdown pages are indexed by source line.
  The preview mounts the section containing the first visible source line and adds following sections until the
  panel is filled, plus a small buffer. It reuses controls for unchanged sections. Control construction yields to
  input between batches.
  Plain edits to a single-line paragraph or a table cell can update the existing Markdown section directly.
  Changes that may affect Markdown structure reparse the snapshot. A visible section stays mounted until its
  replacement is ready, so edits do not leave an empty placeholder in the preview.
  Switching documents clears the previous preview immediately. The pause between renders is at most 150 ms.
- **Drawn by Eel-ditor itself, not by a browser engine:** `HtmlParser` (Core, forgiving, implied end tags, entities)
  builds a tree and `HtmlRenderer` turns it into Avalonia text blocks, lists, tables (colspan/rowspan), code blocks,
  quotes and images. **Why:** principle 6 (no embedded browser, single light executable) and 7 (nothing runs, nothing
  is fetched). Consequences: scripts, CSS (except `text-align`) and forms do not work; iframes, video and SVG are a
  placeholder; images only from local files or `data:` URIs.
- It is a separate read-only view beside the text, never a mode of the text (principle 3); text in it can be
  selected and copied. A click on a link opens it (no caret to place, so no Ctrl). A `#anchor` link scrolls the
  source editor to the anchor's source line. Other links go through the same rules as Ctrl+click in the editor.
  Documents over 3 MB are not previewed.

### Scrolling

- The editor and each diff pane scroll to the end of the laid-out document. Wrapping, resizing and measuring rows
  in the background update the scrollbar range. During background measurement the visible source position stays
  anchored. A view already at the bottom stays there as its range changes.
- Side-by-side diff synchronization is enabled by default and can be turned off. Either pane drives the other.
  Corresponding source lines are aligned through the diff, so inserted or removed lines do not introduce a permanent
  offset. At the top or bottom both panes reach their own endpoint, including when their lengths differ. A delayed
  scroll notification from the receiving pane does not override a new scroll in the opposite direction.
- The HTML preview has no vertical scrollbar or independent scroll position. The source editor supplies the first
  visible line, and the matching HTML block starts the preview. With the mouse over the preview, vertical wheel
  input scrolls the source. Fenced code maps each rendered line to its source line, including blank lines inside
  the fence. In the Markdown editor, a blank separator at the top of the viewport anchors the preview to the
  next nonblank source line. Other lines without a more precise anchor use the closest preceding block. Markdown and
  HTML can end at different source lines on screen because they wrap and lay out content differently. There is no
  document-wide HTML height estimate or conversion between scrollbar ranges.

---

## 11. Performance and startup

- A local edit in plain text or inside a fenced code block keeps the Markdown model and redraws only the edited
  lines when their Markdown interpretation is unchanged. The HTML preview can update a code line directly. On
  opening a preview inside a code block in a very long document, the visible code can render while full parsing
  runs in the background.
- For documents longer than 20,000 lines, the editor measures line heights as lines come into view. Smaller
  documents still get a background pass with a pause between batches.

- **The Markdown model is reparsed lazily**, once per edit or per document update (commands, undo, redo run inside
  one update), not once per changed line: a column command on an 800-row table used to reparse 300 KB 800 times (and
  freeze for seconds, also on undo). Commands that change many lines take their line parsers before the update and
  never read the model inside it. A test keeps column commands on such a table under a few seconds.

- Single-file executable (self-contained publish) + native splash shown before Avalonia starts; `Warmup` prepares
  non-UI objects (code pages, TextMate registry) on a background thread.
- Files load and decode in the background.
- `LineHeightPrimer` measures lines of non-default height (grid rows, images, styled lines) in small background
  steps so the scrollbar is right from the start and the caret does not outrun the thumb. The first visible line is
  kept in place while heights above it change.

---

## 12. AvaloniaEdit workarounds (read before touching rendering)

| Problem | Workaround |
|---|---|
| `TextEditor.ScrollToVerticalOffset`/`Horizontal` do nothing in 11.4 | `EditorScroll` sets the inner ScrollViewer's offset |
| Lines longer than `VisualLine.LENGTH_LIMIT` (3000) run no element generators | `LongLineGenerators` (first line transformer) rebuilds the elements with AvaloniaEdit's own algorithm and `ReplaceElement`; text run properties set via the internal `SetTextRunProperties` by reflection; if that is missing, the colorizer's fallback collapses markers |
| Elements covering N chars with 1 column shift hit-testing | `WholeElement`: one visual column per source character |
| Line heights are known only after drawing | `LineHeightPrimer` |
| `TextView.Bounds` holds the old width while a resized view builds its lines | grids take the wrap width from the private `_lastAvailableSize` (`WrapWidth`), set before any line is built; with Bounds every resize showed the previous width's columns and rows built at other times differed (a jagged table) |
| "Show all characters" marks (ShowSpaces/ShowTabs/ShowEndOfLine) are elements in the line: ␍ ␊ are missing from Consolas, so a fallback font with a taller line changed line heights; a space mark is a normal-size space, so headings got narrower | `WhitespaceMarks` draws ·, → and ␍␊ beside the text, outside the layout; AvaloniaEdit's options stay off |
| Table rows are repainted often (scrolling, caret, height primer) | `TableRowRun` shapes its text once and keeps it until the row is rebuilt |
| `Application.FindResource` cannot see theme dictionaries | `Themed` binds code-built controls to theme resources |
| When the text gets shorter (a wider window: table rows wrap less), the ScrollViewer moves its offset back to the end but the TextView keeps the old one, showing up to a whole empty screen past the last line; setting the ScrollViewer then does nothing | `EditorScroll.KeepOnText` sets the TextView's own offset (`ILogicalScrollable`) after layout |
| Avalonia makes an emoji font (Segoe UI Emoji) bold by itself and draws it white; and asked for normal weight it takes the nearest glyph typeface it already has, so when the first emoji of the session was bold (a bold line in raw mode, from the TextMate theme), every emoji was white until a restart (verified, Avalonia 11.3; reproduced in the app) | `SymbolText.WarmUp` loads the normal faces of the symbol fonts at start; symbols and emoji are never bold: `SymbolWeight` (the editor's last line transformer, every mode), the Markdown colorizer, grid rows, the preview |
| While another document is shown, AvaloniaEdit moves the caret before it clears the old selection; a handler reading the selection then used the old document's offsets, threw, and left the switch half done (Ctrl+N with text selected: the old selection drawn over the new document failed every frame, the window stood still) | the status bar skips a selection beyond the document, and caret/selection handlers never throw into AvaloniaEdit (`Safely`, errors go to the log) |
| A Tab-once container (the sidebar's tabs) and a focus scope remember their last focused element in attached properties, also a row of a file that has been closed: through the row's DataContext the whole closed document stayed in memory (found with a heap dump: 120 MB for a 30 MB file) | `ForgetRemovedFocus` clears a remembered element that is no longer in the window; closing a document over 4 M characters runs one compacting collection, so the memory goes back at once |
| On a grid row, `GridTextSelection`'s press handler runs before `MarkdownView`'s and marks the press handled | it leaves a Ctrl+click on a link alone, so the link opens |

---

## 13. Rejected or deferred (and why)

| Idea | Status | Reason |
|---|---|---|
| WYSIWYG Markdown editor (rewrite from a model) | rejected | rewriting the file normalizes markup → diff noise; violates principle 1 |
| Revealing markers around the caret (Typora/Obsidian style) | rejected | "mixed mode", same reason editable Cyrillic was withdrawn |
| Editable Cyrillic view | withdrawn | the user did not accept the combined behaviour |
| Read-only formatted preview (Markdig → Avalonia controls) | done differently | own HTML renderer, see §10b |
| PDF preview (read-only) | possible later | not requested yet |
| Markdig (or another Markdown library) for export | not used | the export must match the editor's parser; adding packages needs the user's approval |
| Single `~x~` as strikethrough (GitHub) | rejected | `~x~` is subscript (Pandoc, markdown-it); strikethrough is `~~x~~` |
| Soft "hybrid" wrap with marker characters | dropped | word wrap does the job; see §7 |
| Hanging indent for wrapped list items | not possible directly | Avalonia ignores `Indent`; a workaround would insert virtual indent elements at the break points found by a first layout (relayout until stable) — fragile, not done |
| A warning bar for long lines | removed | one line per paragraph is a valid style |
| Auto-aligning tables in the source on save | rejected | only as the explicit "Format table" command |
| Memory-mapped multi-GB files | out of scope | target is up to a few hundred MB |
| libgit2 | rejected | native dependency; git CLI is enough |
| Network images | rejected | privacy |
| Half a view of space below the last line | withdrawn | the scrollbar moved while a short document did not; the last line stops at the bottom, as in Notepad++ |

---

## 14. Quality and testing

- xUnit for Core and Markdown; Avalonia headless tests for the App (`[AvaloniaFact]`), driving real key and mouse
  input where behaviour depends on it.
- Every reported bug gets a regression test that fails without the fix.
- Table and inline-style edits have randomized tests ("never breaks the table").
- `RandomEditingExplorer` (enabled with `EELDITOR_EXPLORE=1`) types random keys into Markdown documents and reports
  states where visible markers or broken tables appear.
- Tests must not touch the user's settings: `SettingsStore.UseDirectory(TestDirs.New())`.
- Unexpected exceptions that did not stop the program go to `%APPDATA%/Eel-ditor/errors.log`.
