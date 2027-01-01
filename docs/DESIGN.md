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
4. **Many files, no tabs.** The open-files list scales to dozens of files; tabs do not. (Tabs of the open documents are
   an option, off by default: §4.)
5. **Diff and git inside the editor**, using the plain `git` command line, never replacing git itself.
6. **Fast and light.** Background work (git, search, diff, measuring) never blocks typing. Single executable,
   splash in a fraction of a second.
7. **Local and private.** Nothing is fetched from the network (images only from local files).
8. **Restrained look.** Classic menu, toolbar and scrollbars; one accent colour, otherwise greys; flat, lightly coloured
   icons; dark theme by default. Scrollbars keep one width, in trees and lists too: a bar that grows
   on hover covered the close buttons of the open files.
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
- **Converting indentation** (Edit, status bar) takes the selected lines, or the whole document (it was the caret's line, which looked
  broken: user's report). To tabs, the spaces of one level are found in the whole file (`Indentation.Analyze`: the usual step to a deeper
  line), not taken from the tab width: a file of two-space levels with tabs four wide got tabs only at every second level, as in
  Notepad++. When the steps differ, the user is asked, the most frequent first. To spaces, a tab becomes what it takes on the screen.
- **Edits of many lines** are one change with an offset map (`ReplaceAtOnce`), not one per line: AvaloniaEdit and its listeners took 7 s
  for 4000 of them.
- **Line endings.** The dominant EOL becomes the document's EOL; new lines and pasted text get it (`NewLines.At`, not AvaloniaEdit's
  `GetNewLineFromDocument`, which takes the system's in a document of one line). Mixed EOL shows a
  warning bar with an explicit "unify" action — never automatic. EOL conversion is an explicit menu command.
  Its menus (Edit, Encoding, status bar) name the states, "Unix (LF)", with a radio mark at the document's own (none when
  mixed). **Why:** "Convert to Unix (LF)" with a check mark was neither a command nor an option (user's feedback).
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
  the same conversion (`HtmlToMarkdown.TableCells`); a merged cell leaves its other places empty, so the rest keep their columns; the regex reader it replaced wrote `**Hello **world`.
- **Atomic save** via a temp file and replace, keeping attributes. The temp file is flushed to the disk itself
  (`Flush(true)`) before the replace, and so are the settings and the session: with only the system cache flushed,
  a power cut just after the replace can leave an empty file in place of both versions. A symbolic link is followed
  and its target replaced (the link stays a link); a file with several hard links is written in place, because a
  replace gives the saved name a new file and the other names would keep the old text. **One save of a document at
  a time** (`EditorDocument.SaveGate`): a save started while another is writing waits, then writes the text as it is
  then. **Why:** Ctrl+S pressed again while a large file was written replaced the file twice at once; the second save
  took the first one's write for another program's change and asked about it, or failed under load.
- **Regex lines are the editor's lines.** .NET's multiline `^`, `$` and `.` know only "\n"; in a CRLF file `$`
  stood between "\r" and "\n" (`;$` found nothing, `$` → `!` split the line breaks) and `.` took the "\r". The
  pattern is rewritten (`SearchOptions.WithEditorLines`) so that lines end at "\r\n", "\n" or "\r", as Notepad++
  does; escapes and character classes are left alone, and `(?s)` keeps the dot matching everything.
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
    that changed on disk since the backup gets the "changed on disk" bar (reload / compare / reject the changes on disk); a file that
    is gone comes back with its path, its text and the "deleted" bar; untitled documents come back with their
    number. Backups the session does not list (a crash before it was written) are restored too, never ignored.
  - **Where:** `%LOCALAPPDATA%\Eel-ditor\backup` on Windows, `$XDG_STATE_HOME/Eel-ditor/backup` (`~/.local/state`)
    on Linux; with `EELDITOR_CONFIG_DIR`, `backup` inside it. **Not** `%APPDATA%`, where the settings are: the
    roaming profile is copied to a server in domains with roaming profiles. **Not** next to the file
    (`x.md.bak`): that is where OneDrive, Dropbox and git look, the same reason as for shadow files in §7.
  - **Encrypted on Windows only** (macOS and Linux: plain text in the owner's folder; marking a document
    confidential there says so, user's decision) with DPAPI for the current user (crypt32 called directly, no package): an
    administrator, another account, or the disk read in another computer cannot read the backups; it costs
    milliseconds. After an administrator resets the user's password the key is gone: such a backup is renamed
    `.unreadable` and logged, and the program goes on. Only a damaged or undecryptable backup is: one that cannot
    be opened now (a sharing violation: a backup program, or its window replacing it) or that a newer version wrote
    is skipped and kept. **Why:** any `IOException` set the backup aside for good, a running window's included, and
    it was never restored after that window crashed. On Linux and macOS the folder is the owner's only (700).
  - **Several windows:** each window holds a lock file in the backup folder while it runs and takes over only the
    backups of windows whose lock is free (closed or crashed), so `--new-window` never takes a running window's work.
  - **Only the main window takes files from later starts** (listens on the single-instance pipe): a `--new-window`
    window listened too and took about half of the files meant for the main one.
  - **`--wait` (an editor for programs that wait for it: git's `core.editor`)** opens its files in a window of its
    own, which closes, ending the process, when all of them are closed (Ctrl+W, ✕). It neither hands its files over
    nor takes files, reads and writes no session, adds nothing to the recent files and keeps **no backups**: closing
    the window asks about unsaved changes instead. **Why:** git reads the file once the process ends; a start that
    handed the file to the running window ended at once (git found the message unchanged and gave up the commit), a
    backup would bring the message back after git had used it, and `--new-window` restored the whole session.
  - **The session belongs to the main window** (the one taking files from later starts, holding the single-instance
    mutex). A `--new-window` window neither reads nor writes session.json while a main window runs; when it is the
    only window left it does both (user's decision). **Why:** each window wrote its own list of files into the same
    session.json a second after every change, and the last to write decided which files came back. Its unsaved
    work is safe either way: backups do not depend on the session.
  - **Settings are merged, not overwritten** (`SettingsStore.Save`): a window writes only the settings it changed
    since it loaded (or last saved) them, into settings.json as it is now, under a named mutex; a changed list
    (recent files, find history) keeps what another window added, and what this one removed stays out. The merged
    list holds what this window added, then what the other added, then the rest, cut to the list's own limit
    (`AppSettings.Max…`; the hints seen have none): cut to the longer of the two lists, with the other window's
    additions last, each window adding one entry lost the other's. A window
    does not take over other windows' changes while it runs (its theme stays until restart). **Why:** every
    process (a solution window, `--new-window`) wrote its whole copy loaded at its start: a theme or the recent
    files changed in one window were undone when another saved.
  - **Writes of one backup** run one at a time, newest last (an older text never replaces a newer one), each with
    a temporary file of its own; temporaries older than an hour (a crash) are deleted at start. **Why:** the
    close-time write and a background one shared `<id>.eelbak.tmp`, and the second failed: the document was
    reported as unprotected.
  - **Crashes:** an error nothing caught makes a last synchronous backup of every document before the process goes
    down; a killed process or a power cut loses at most the last 10–30 s. `RegisterApplicationRestart` lets Windows
    start Eel-ditor again after a restart for updates (not after a crash: a failing start would loop).
  - **Privacy:** a text pasted into an untitled document (a password, say) stays on the disk until that document
    is closed, as in Notepad++; the encryption above is what protects it.
- **Dirty marker (●)** compares the text with the file on disk shortly after an edit (files ≤ 4 MB), so typing and
  deleting a character by hand clears it. It is not derived from the undo stack alone.
- **External changes.** `FileMonitor` = one debounced `FileSystemWatcher` per directory + polling on window activation
  (watchers are unreliable on network drives and with rename-replace saves). Unmodified files reload automatically
  (setting, default on); modified ones show a bar (reload / reject the changes on disk / compare). Own saves are ignored.
  With the setting off an unmodified file gets the bar too, saying only that the file changed (not "unsaved changes").
  **"Reject the changes on disk"** (was "Keep mine") asks first, explaining that the next save overwrites what the other
  program wrote: the old name hid how destructive it is. **"Compare"** is not on the bar while the comparison with the
  disk is open: it would only open the same comparison again.
- **Saving never writes over a change the editor has not noticed yet.** Before a document is saved into its own file,
  the file is compared with what the editor last read or wrote (time and size, then the hash); when another program
  changed it and no "changed on disk" bar has said so yet, the user is asked first ("Save my version" / Cancel; Cancel
  brings up the bar: reload, compare, merge). A change the bar already announced was seen: saving then asks nothing.
  **Why:** Ctrl+S right after another program wrote the file (before the watcher or the window's activation noticed)
  replaced that program's change without a word.
- **Reload from disk** (F5, toolbar, file context menu) is undoable with Ctrl+Z.
- **Work that takes a moment never takes the user's edits with it** (a review of what happens when the user acts while
  something is still going on):
  - **Saving** marks as saved what was written, not what the editor holds when the write ends: text typed while the
    file was being written leaves the document unsaved (`EditorDocument.MarkSaved(SavedState)`). **Why:** typing right
    after Ctrl+S was marked saved but was not in the file, and closing it then lost it without a question.
  - **Reloading** (by hand or because the file changed) gives way to edits made while the file was being read: the
    text stays, and the "changed on disk" bar offers to reload or compare. **Why:** the replace wiped what was typed
    during the read of a large file.
  - **A deleted file that comes back with the same content** returns to its state before the deletion
    (`EditorDocument.StateBeforeDeletion`), not to "changed on disk". **Why:** a branch switched away and back, or a
    program saving by deleting and creating, left a bar offering to reload identical content.
  - **A file is read once**, however many ask for it while it is read (two clicks, the user and the session's
    restore): the later ones wait for the same read. **Why:** two documents of one file, the second save overwriting
    the first.
  - **The open files' list** waits only while the session's files are added: a closed document, the filter or a
    document being shown update it at once. **Why:** a document closed during the start stayed in the list and a
    click on it showed a document no longer open.
  - **A closed document is never shown again** (`EditorDocument.IsClosed`): a search result, a file's history or
    work that waited for git or the disk uses its file opened again, or nothing. A comparison showing it (the other
    side of "Compare with an open file") ends with it. **Why:** a click on the result of a closed file brought back
    the closed document; edits in it were in no list, no backup and no save.
  - **Tables:** a cell being edited goes into its row before a reload is decided (it wrote by line number, into
    whatever line that was after the reload); the next cell's editor after Tab or an arrow opens only if the same
    document is still shown; a column or row selected in a table shown as text ends when the text changes by anything
    but a style command on those cells.
  - **A paste goes where it was asked for**: Word hands its HTML over only when asked, which can take a while; if
    another document is shown by then, nothing is pasted (the same for the hex view's bytes).
  - **"Save as" onto a file open in another document** is refused, as renaming onto one is (two documents of one file).
  - **A search replaced by a newer one** keeps adding to its own results (each result set has its own file headers),
    never to the newer one's.
- **Large files** (default ≥ 10 MB, `LargeFileThresholdMb`): no highlighting, no Markdown rendering, word wrap off by
  default. No memory-mapped mode for multi-GB files — out of scope.
- **Long lines** (`LongLines`; hostile and generated files, not written by hand). Avalonia lays a line out at once, by a
  cost that grows faster than its length and its number of pieces: the comparison of a one-line JSON file of 1.9 MB
  froze the window for tens of seconds (user's report), a 600 KB line of letters (no place to break it) for minutes
  with word wrap, and each key press in a line of a million characters took seconds. So:
  - **Only the first 10 000 characters of a line are drawn** (`LongLineCut`, VS Code's `stopRenderingLineAfter`): the
    rest is one dimmed mark, "… more characters: N", as a fold is one mark for its lines. Display only (principle 2):
    the text is whole, copied, searched, saved and edited as it is; the caret goes over the mark at once. In every
    editor: the main one, the second pane, both sides and the word view of a comparison, the map. A grid row of a
    table is drawn to the same width (a "…" at the end of its frame lines). The HTML preview draws a paragraph and a
    line of code to the same length with the same mark (a link of 200 000 characters kept it busy for minutes), and at
    most 200 columns of a table, with a note that counts the rest (3 000 columns took it half a minute); the line panel
    of a comparison shows the same length. The user's choice: "such files are absurd,
    not for editing by hand". Rejected: wrapping off for lines with no place to break (it leaves the seconds per key
    press), a button to show the whole line (it brings the freeze back).
  - **A line over 3000 characters is not coloured** (AvaloniaEdit's own limit for element generators); the rest of the
    file is. A subclass of AvaloniaEdit's TextMate transformer (`SyntaxColouring`), put in the view before TextMate is
    installed (TextMate takes the transformer it finds there). Colouring cuts a line into a piece per token: a hundred coloured lines of
    18 000 characters froze the window for over a minute without word wrap, and a comparison never wraps.
  - **A text with a line over 10 000 characters is not tokenized at all** and is shown as plain text, as a large file
    is, unless a syntax is chosen with "Display as". TextMate tokenizes the lines on screen, and all lines before them,
    on the window's thread, and a long line takes it the longest; such a line is not drawn whole anyway (VS Code's
    `maxTokenizationLineLength` is 20 000).
- **A CSV file with a row of more than 1000 fields is shown as text** (`CsvDocument.MaxColumns`), with the reason in the
  info bar and "Go to the line", as a file with a quoted field over several lines is: a grid of 50 000 columns is no
  table to read, and building its rows took seconds at each key press. Its lines are cut as any long line.
- **No step may take time by the square of a line's length** (found with `HostileFileExplorer`, files of a few
  hundred KB): emphasis openers are searched down to "openers bottom" as in CommonMark (`InlineParser`; a line of
  `_` closers before `*` openers took 7 s per key press); a link's address is checked once, not at each of its
  characters (`MarkdownHtml.Inline`; a line of `www.` kept the preview busy for minutes); the brackets at the end of an
  address are counted once (`UrlFinder`); the borders of a grid row are summed once (`TableWrap.Borders`); a CSV line
  is read once, not for each of its fields (a file of 50 000 columns took minutes to open). **`HostileFileExplorer`**
  (`EELDITOR_EXPLORE=1`) runs 26 such files through the editor's features and fails on any step that keeps the window
  busy for over 15 s; the Markdown ones are also a fast regular test (`PathologicalInputTests`). Headless text layout is
  a stub, so what it finds is checked in the real app.
- **A large CSV file makes as few objects as it can** (a file of 200 000 short rows kept the window busy for 7 s in
  a Debug build, 5 s now; half the memory made): each line is read from the document once (`ArrayLineSource`; it was
  read in four passes), the header check makes the values of the rows it reads (`RowValues`; it made every value of
  the file), number columns are found in the same pass and a plain number is known without making its value
  (`IsPlainNumber`), and measuring the columns reads cells as spans and shares the arrays of the commonest cells (a
  number or a word: `TableWrap.Words`). Most of the time had gone to collecting the objects again.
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
- Not done (until asked): Replace, marking changed bytes, comparing the bytes of two binary files side by side (a comparison
  says "identical" or from which byte they differ, § 8b), a full data inspector
  (big-endian, floats, dates), choosing the character column's code page.

## 4. Open-files panel (instead of tabs)

- Files grouped by directory; nested directories are nested in the tree. Group names are shortened from the left by
  **whole folders** (`…\src\EelDitor.Core\Git`, never cut mid-name); full path in a one-line tooltip.
- Filter box, Ctrl+Tab in most-recently-used order (commit on Ctrl release), Ctrl+Shift+O quick open.
- Git status per file (M, A, U untracked, D, C conflict) as a coloured letter, VS Code style. The sign ⎇ marks a folder
  in a repository, whose branch and number of changed files are in the folder's tooltip. **Why:** they stood beside the folder's name ("main · 3"),
  which said nothing by itself, and a long branch name took the room of the path (user's feedback).
- **Numbers in the lists** (on by default; user's request): the size on the disk of each open
  file, and the lines added and removed (+12 −3) in each file of the Git/SVN tab. Each has its own item in the View menu (user's decision; it was one for both). The lines are counted after the list is
  shown, since a diff of everything can take longer than the status; a new file up to 2 MB has all its lines added.
- On the hovered row a ✕ takes the letter's place and closes that file (unsaved changes are asked about).
- Session (open files, caret positions) and recent files are restored at start; window position is remembered (so a
  window snapped to half the screen comes back there). **The file the user opens comes first**: a file from Explorer
  (or, without one, the session's active file) is read with its backup and shown before the session's other files,
  which are read while it is edited, and the list is rebuilt once after them, not after each file. **Why:** with a
  hundred files in the session a file opened from Explorer waited for all of them (seconds; the list was rebuilt a
  hundred times). The files still all come into memory; reading them only when clicked (as Visual Studio does) would
  touch search in all files, backups and the disk watcher, and was left for later. A window closed before the session
  is read does not save it, so the files not read yet stay in it.
- The sidebar has tabs: Open files, Git, Map (document map), Contents (a Markdown document's headings; § Contents of code and markup). The first is named "Open files", not "Files", so it is
  not mistaken for a browser of the disk. Paths (also in the Git tab) are shortened by whole leading folders.
  **They look like classic tabs** (a box each, the chosen one in the panel's colour with an accent line on top, the
  others in the chrome's colour, dimmed), not like Fluent's words with a line under the chosen one (user's request:
  those looked like links).
  **The chosen tab is one piece with the panel** (user's request: it looked set apart): the panel below the tabs has
  the chosen tab's colour, and the tab reaches 1 px down over the panel's top line (the tab strip is drawn above
  the panel), so the line runs only under the other tabs.
- "Display as ›" in the file context menu replaces a global Language menu.
- **Hints** for features that are easy to miss: **only a bubble**, the feature's own tooltip opened for ten seconds
  (no buttons, it takes neither the keyboard nor clicks; user's decision: a flyout with buttons was in the way), when
  what the user is doing would go better with it, **once ever** (`SeenHints` in the settings). The first: after five
  seconds of browsing a comparison (scrolling, F7; a pause of three seconds starts the count again) with the Map tab not
  shown, the Map tab's bubble says what the map shows and its shortcut. Opening the map while comparing counts as
  having seen it.
- **How the files are listed**: four options, the first row of the tab (`OptionBar`): *Folders* (the groups above,
  the default), *Name* (one flat list, alphabetical), *Date* (one flat list, the most recently modified on disk
  first; it re-sorts after a save or reload) and *Recent* (one flat list in the order of opening, the last opened
  first). *Recent* is not the order of use: a list that moves under the mouse when a file is clicked is hard to use,
  and Ctrl+Tab already follows the order of use. Opening a file that is already open does not move it. Pinned files
  stay first in every mode; the choice is remembered. **Options, not buttons** (user's decision): a choice of how a
  list is shown is not an action, so not a button (they were a bar of buttons like the Git tab's actions). They are
  **radio buttons** (a small circle before each word, a dot in the chosen one; they wrap to a second row in a narrow
  panel). Tried before: words with the chosen one underlined, which did not show that choosing one turns the others
  off (user's request), then the segments of one framed group with the chosen one filled, which looked like a second
  row of tabs right under the tabs (user's request). The Git tab has the same options (*Folders* as a tree, *Name*, *Date*; no *Recent*: its files
  are not opened) in the same place, the first row under the tabs, with a choice of its own.
- **Map** (document map): a line of the document has different heights in the map (one thin line) and in the editor
  (wrapped paragraphs, tables as grids), so the frame and the clicks are mapped line by line through both views'
  heights. The map scrolls with the editor like a scrollbar (the frame at its top at the start of the document, at its
  bottom at the end), and dragging the frame moves the editor proportionally, so both ends are reachable. (A single
  default line height for both put the frame in the wrong place and left the end out of reach.)
- **The current file's header** (name and folder above the editor) is larger than the rest of the chrome (name 15 px,
  folder 12.5 px, 34 px high): the open file is the reference point of the whole window, including the Git and Map
  tabs, so it must stand out.
- **Back and Forward between documents** (user's request: after a look at another document, the one being edited
  was forgotten): ← → in the document's header, Alt+Left / Alt+Right, the mouse's back and forward buttons. One row of
  documents in the order of viewing, each in it once (`NavigationHistory`): Back and Forward go along it and never change it;
  another document shown, also by its tab, goes to the end, with the one shown before right before it, so Back returns there;
  closed documents drop out. It is not the order of Ctrl+Tab, which Back and Forward change. The row is kept in the session
  (`SessionFile.Viewed`). **Why not a browser's history** (as it was): it held a document several times
  and showing another one cleared Forward. Alt+Left/Right in a table still move
  columns (that binding comes first); elsewhere they go back and forward. The tooltips say where the buttons lead.
  **Tabs** (`DocumentTabs`; user's request, a setting, off by default; also a button in the document's header and View →
  Document tabs) stand above the header, **each in its place, as in a browser** (user's decision): a new one is the last, one
  opened from a link stands right after the document with the link, and only the user moves them, by dragging. **Why:** they
  showed the row of Back and Forward, so going to a document by the list, Ctrl+Tab or a search result moved its tab;
  the user expected people to find that irritating. One row cannot both stay in place and show what was used last: that is what
  Back, Ctrl+Tab and the list of recent documents are for.
  When they do not all fit in the one row, **it has arrows of its own** (‹ ›, at its right end;
  user's decision) that scroll it, as the mouse wheel does, without showing another document; a document that comes to be shown
  brings its whole tab into sight. **The tab after the last whole one is drawn cut off at the arrows**, as in Notepad++ (user's
  request). **Why:** the empty place there looked like the end of the row. A click on it shows its document, and the row scrolls
  when the button is released, not when it is pressed: the tab would jump away from the pointer. A tab closes with its ✕ (shown on the current tab and the one under the pointer; its place is always kept, so
  the tabs do not move), a middle click, or its context menu, which is the one of the file's row in the list.
  A line runs under the whole row, broken only by the current tab, which has the header's colour; the others have the
  chrome's. **Why:** the others had the header's colour and no line, so they ran into the document (user's feedback).
  **Every open file has a tab, and their order is kept in the session** (`SessionFile.Place`; user's decision), also a file opened
  without being shown. **Why:** only the documents shown since the start had one, so after a restart the
  open files had no tabs, and closing the only tab showed a file that had none.
  **After the document shown is closed comes the tab to its left**; after the first one, the tab to its right (user's
  decision, the same without tabs). **Why:** it was the document used last, as in Ctrl+Tab, which could be
  anywhere in the row and looked chosen at random.
  A session of an older version has its files in the order of opening. The order of viewing also gives the order of use (Ctrl+Tab) of the files not shown since the start.
  Beside the arrows a small one opens the ten documents shown last (order of Ctrl+Tab); while search results are shown, the
  document the search was started in stands first. **Why:** each result clicked is one more step of Back, so the way to
  the document one came from was long. The arrows stay arrows (a browser's meaning; the user wondered about other icons).
- **The signs on the chrome's buttons are drawn** (`Glyph`, strokes in a 12×12 box in Styles.axaml), not characters. **Why:**
  ← → ✕ come from different fonts, so they had different sizes and stood at different heights.
- **Confidential documents** (Open files menu → Confidential, kept in the session): their text is hidden after a
  minute without keyboard or mouse input (the system's idle time, so a user who walked away is covered) and when a
  Teams call starts (Teams using the microphone, from Windows' CapabilityAccessManager records, new and classic Teams).
  Both are moments: a document shown again during a call stays shown. A cover with one link, "Show confidential
  content", takes the place of the text in the editor, and in the secondary pane or preview when they show it; the
  map is hidden too and a cell being edited closes. A comparison over the editor lies under the cover too, with its
  line panel hidden (it was added on top of the cover and stayed readable). The link, or choosing the document in Open files, shows it. After
  a restart a confidential document comes back hidden. Nothing is polled while no document is confidential.
- **Back to a document, back to the same place**: the caret, the selection and the view come back exactly. The view
  is kept as the first line in view and how far into it (not as a pixel offset): AvaloniaEdit forgets the measured
  heights of wrapped lines when another document is shown, so the old pixel offset pointed tens of lines away. It is
  set again after each layout until that line is first (a line not drawn yet counts as one row).
  **The measured line heights stay with the document** (`LineHeightMemory`; user's report: going quickly between tabs, the
  scrollbar was worked out again each time): they are put back into AvaloniaEdit's private height tree before the first
  layout, so the scrollbar and the view are right at once and nothing is measured. They hold only while the text, the
  width, the font, word wrap and the way of drawing are the same; otherwise the lines are measured as before.
- **No scrolling below the last line**: the last line stops at the bottom edge, as in Notepad++ by default
  (`AllowScrollBelowDocument` off). Half a view below the last line was tried and withdrawn (user's decision): the
  editor's option adds a whole view to the scrollbar, so a document shorter than the view got a scrollbar that moved
  while the text stayed put. **The one exception is the HTML preview's room** (§10b, Scrolling): exactly the part of
  the page the preview could not show otherwise, and the text moves up with it.
- **Syntax by extension only**: a file without an extension is plain text (looked up by "", it got a grammar that
  coloured words such as "in" and "is"). **The grammar is taken away before the editor takes another document**: TextMate
  makes the new document's model with the grammar it has and tokenizes the lines in view at once; set to none after,
  it kept those tokens (a Markdown file shown after a Python file had "for" and "and" coloured as keywords).
- **A dropped folder** (onto the window, or given on the command line) opens a window of its own with its tree, as File → Open
  folder does (§ Usability); its files are not opened in this one. **Why** (user's decision, replacing the earlier one): files
  opened in bulk would soon make the main window a browser of the whole disk.
- **Windows beside the main one say what they are** (`MainWindow.ExtraWindow.cs`; user's decision): the title names the folder,
  solution or repository instead of the file (the header above the text names the file), and an orange badge by the window's
  buttons says "Folder mode", "Solution mode", "Project mode", "Git mode" / "SVN mode" (`--git=`), "Folder comparison" / "File comparison" (`--compare`, § 8b), or "Extra window" (`--new-window` beside a main
  window, `--wait`). The main window has neither. On Windows such a window draws its own title bar (a system one has no room for
  a badge); elsewhere the badge is at the end of the menu's row. The badge says how the window was opened: a
  dropped folder with a repository in it is in "Folder mode" (its files are the first tab), with the system of the repository the folder,
  solution or project is in added: "Folder mode (SVN)", "Solution mode (Git)" (user's request).
- **Folder and git windows remember nothing** (user's decision): no session, no backups taken over from other windows, and
  unsaved text is asked about on closing (its backups are for a crash or a shutdown of the system only). `--git=` always starts
  such a window; it used to go to the main window when one ran. A solution window keeps its session.
- **A git window has the repository's tree in place of Open files** (user's decision), the same as a folder window; it starts on
  the Git tab, and another repository chosen there changes the tree. **Why:** the window remembers nothing, so its list of open
  files was empty and seemed to have no purpose. The badge still says how the window was opened.
- **Explorer's menu has one command for every folder** (user's request): "Open in Eel-ditor (Git)" for a repository, "Open in
  Eel-ditor" (a folder window) for any other. **Rejected:** both for a repository (user's decision: its window has the folder's
  tree too). The menu extension hides the one that does not apply.
- **A window for a Visual Studio solution or project** (`--solution=path`: Explorer's context menu and "Open with"
  for .sln, .slnx, .csproj, .vbproj, .fsproj, .vcxproj; File → Open solution or project): Visual Studio's Solution
  Explorer for browsing and editing, **without building** (user's decision). The sidebar's first tab is "Solution"
  or "Project" in place of "Open files": solution folders, projects, folders, files; a click opens a file (a
  project: its project file); open files bold, the active one coloured; a filter lists matching files. Ctrl+Tab
  still switches among the open files. The tree is what
  Visual Studio shows (`ProjectFiles`, compared with `dotnet msbuild -getItem`): SDK-style projects take their folder's files
  as the default globs do (without their own bin and obj, and hidden folders), older ones list their items; Include,
  Exclude, Remove (in order and by item type), `Link` and `LinkBase`, the project's own properties, `$(SolutionDir)`,
  Directory.Build.props and .targets, imported files (*.projitems) and the filters of a C++ project are read. Still no MSBuild
  and no SDK: conditions are not evaluated (what they add is listed, what they remove stays), and an item with a property not
  known here is left out. A subfolder with another project belongs to that project if the solution has it; otherwise its
  files would show nowhere.
- **No "..\" in the tree** (user's request): a file from outside the project's folder stands where its `Link` says, else under
  the folders below the `**`, else directly in the project, as in Visual Studio, with an arrow for its icon and the full path in the
  tooltip. **Rejected:** a folder named by the way there ("..\..\Common"), which was so before. The filter names the place in the tree too.
- **The tree is read again** when the window is activated and when a file is made, saved under a new name or deleted here; what
  is still there keeps its rows, so folders stay unfolded. **Why:** it was read only at the start, and later files never appeared
  (user's report). No watching of the disk; a tree slow to read is given at most a tenth of the time.
- **The window of a solution or project** is a process of its own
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
- **A style switched on with nothing to style** (Ctrl+B, words, Ctrl+B) is typed as in a word processor: it goes on over spaces as one
  span, and the second Ctrl+B ends it (`TypedStyle`). It is over when the caret leaves its end. **Why:** the first space ended it
  silently, and the second Ctrl+B took the bold off the word just typed. On a word that was there before, the key still takes the style off.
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
- **Clear formatting** (Ctrl+Shift+Space, Markdown menu, context menu) removes every inline style and link from the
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

A number that gets wider or narrower (9 → 10) moves the item's continuation lines and nested items with its text, so
they stay nested on GitHub (Enter, Insert item, Renumber).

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
- *Links to headings* (`[Install](#install)`, `notes.md#install`): headings get GitHub's anchors (lower case,
  letters with diacritics and digits kept, spaces to `-`, punctuation and emoji left out, `-1`, `-2` for repeated
  ones; `HeadingAnchors`). The export writes them as `id`s (so the preview and an exported page follow such links),
  and a link opened in the editor moves the caret to its heading, in this file or the linked one; an anchor written
  in another case still finds it, one without a heading is said in the status bar. **Why:** a README's table of
  contents did nothing anywhere (from other editors' bug reports).
- *Paths with spaces* in links and images (`![a](my photo.png)`) are read whole, as Typora and Obsidian write and
  read them (CommonMark keeps such a link as text); a quoted title after a space (`"…"`, `'…'`) is left out of the
  address, and `<…>` still works. **Why:** the image was cut at the space and not found (from other editors' bugs).
- *A pipe in code in a table cell* is written `\|` and shown as `|` (GFM spec example 200); the cell editor shows the
  backslash, as written.
- *YAML front matter* is data: the text shows it plain and the export writes it as preformatted text, as written (its
  `---` lines are no rules).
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
- *Mermaid diagrams* (```` ```mermaid ````, as GitHub shows them): the text shows the code (it is what the user
  edits); the preview and export draw the diagram. Every type of Mermaid 12 is drawn except ZenUML (a plugin of
  Mermaid's, not part of it), which stays code with a note; `docs/mermaid-examples.md` has an example of each. Drawn by Eel-ditor itself (`EelDitor.Markdown/Mermaid`): Mermaid is a JavaScript
  library, and pages run no scripts and the preview has no browser (principles 6 and 7). The syntax is Mermaid's:
  `dateFormat` (day.js tokens), `axisFormat` (strftime), `tickInterval`, `excludes`/`includes`/`weekend` (a task of a
  duration skips excluded days, a task with an end date does not, as in Mermaid), `inclusiveEndDates`, `topAxis`,
  `todayMarker off`, `displayMode compact`, tags `done`/`active`/`crit`/`milestone`/`vert`, `after`/`until` with
  several ids, tasks referring to tasks written later; `click` is ignored (nothing runs). One layout, `GanttSvg`,
  writes SVG with each element's class (`band0`, `task done crit`, `today`…): the export puts it in the page with the
  light page's colours, the preview draws the same elements (`DiagramView`: rect, line, polygon, text only) in the
  theme's colours, made smaller to fit its width. Text widths are estimated (the browser lays out the export's text).
  What cannot be read (a bad date, an unknown id, a cycle) is said under the chart with its document line, in the
  user's language, and the rest is still drawn: a chart that is being written should not vanish at each typo, as
  Mermaid's does. Limits against hostile files: 2000 tasks, 1000 axis ticks, excluded days walked for at most
  100 000 days, dates out of range reported as problems. Axis dates use English names, as Mermaid (the same file on
  GitHub shows the same chart).
  The other types: each reads its lines (`DiagramInput`: comments, `accTitle`/`accDescr` and `title` taken out) and
  writes SVG through one writer (`Svg`) that keeps the picture's box around what is drawn. Graphs (flowcharts and
  swimlanes, agent flows, class, state, entity-relationship, requirement, C4 and use-case diagrams) share a layered
  layout (`GraphLayout`, after dagre, which Mermaid uses): cycles broken, longest-path ranks, long edges through
  invisible nodes (labels on one of them), barycentre ordering that keeps a cluster's members together, positions
  pulled toward their neighbours, nodes of other clusters pushed out of a cluster's box, lines to a cluster cut at its
  box. The rest have layouts of their own (sequence columns and rows, squarified treemap, sankey columns, git lanes,
  grids for block and architecture diagrams, a two-sided tree for mind maps…). The layouts are not Mermaid's to the
  pixel: the same file draws the same diagram, not the same picture. The colours in the SVG are the light page's;
  the preview keeps them in a light theme (white becoming its background) and, in a dark one, reverses each colour's lightness between the theme's
  background and text (white becomes the background, dark text light, pale fills dark, hues kept): one rule for
  every type and for colours the user writes (`style`, `classDef`), instead of a class for each element as the
  Gantt chart has. Limits: 600 nodes and 2000 edges in a graph, and limits of the same kind in each type, reported
  as problems; a renderer's exception, which should not happen (a test mangles every example), shows the code with a
  note instead of breaking the page.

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
  **Typing on a selected cell does nothing unless turned on in the settings** (`TypeToEditTableCell`, asked for by a
  macOS user; user's decision): then the text replaces the cell's and the edit goes on. Off by default, because a key
  pressed by mistake clears the cell, and Esc keeps the change (Ctrl+Z brings the text back).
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
  the cell editor. Copy, paste, Select all, **Cut, Undo and Redo** also operate inside the cell editor and keep it
  open (user's report: Cut was off and Undo closed the cell and undid the whole edit in the document). Copy balances style markers
  around the selection so pasted paragraphs keep their formatting. (The popup's light dismiss is not used: it swallowed the
  click, so such a click only closed the editor and the style went to the whole cell. A menu's items are in a popup of
  their own, whose clicks reach the window too.) The cell editor is a child of a clipped canvas above the document.
  Opening or dismissing it from a pointer event is deferred until the event has finished routing. Caret requests
  adjust the scroll offset after input. **Scrolling never ends the edit** (user's decision: a tall cell closed as soon
  as its first line left the view): the editor moves with its row, out of sight with it (still focused), and typing or
  moving the caret in it brings the row back. The mouse wheel always scrolls the document, including over the cell
  editor. Leaving the window also ends the edit, but not for a window of its own (special characters, which types into
  the cell; opening it closed the cell, user's report).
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
full width. Sharing the width, a CSV grid may still be wider than the window (it scrolls): no word of up to 15
characters is ever cut (user's decision; keeping only the words of the typical cell, 95 of 100, still cut a single
"communicatione" among short values), a column whose typical cell has a longer word is 15 wide, and every column is
at least 6 wide (or its whole text). The minimum of a Markdown grid, which cannot scroll, is 4 cells, which made
unreadable columns here. One longer value (a URL among titles) does not widen its column: with a limit of 20 and the
longest word counted, a 24-column dictionary needed 430 characters, more than a 3440 px screen. A word longer than its cell is cut after a hyphen when one is in reach (Markdown grids too).
Opening a large file (12 000 records × 24 columns) is kept quick: the text of the columns is read once per model
(not again when the width changes as the window opens), the padding after delimiters is added in the alignment pass,
and plain characters are counted without a Unicode lookup. A double click on any cell edits it; the header row is underlined with `+===+` (it draws the line itself,
there is no separator row), and once scrolled out of view it is **kept at the top** (`StickyHeader`, as a spreadsheet
freezes its first row; clicks there do not reach the lines under it). The current cell is known as soon as the file
opens (Enter edited nothing until the caret moved). A Markdown table wider than the window is still cut off when
words wrap: its paragraphs need word wrap, which rules out scrolling sideways.
The status bar says how a CSV file is shown ("CSV: table" or "CSV: plain text", a click switches; it said "Markdown: formatted")
and, as a table, its columns (the usual number of fields) and rows without the header and empty lines: the number of lines
next to it already counts those.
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
Lines of a cell break at spaces and after a comma or semicolon (not between digits), so a list written without
spaces is not cut inside its words.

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
  Tables are found as the display finds them, without outer pipes too (`a | b` above `--|--`): a line on its own
  cannot tell. A footnote definition starts a paragraph of its own and a link definition is no prose, so neither is
  joined to the line above (two definitions joined into one line were no longer two).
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
- **While a comparison covers the editor, nothing acts on the document under it unseen.** The commands that edit or
  move in the main editor's text (Edit, Format, Markdown, CSV, paragraph wrapping, the status bar's line endings and
  encoding) are disabled — in the menu, on the toolbar and for their keys alike, by one rule
  (`AllowedWhileComparing`); those that know the comparison (undo, the clipboard, the find bar, Find's "current
  document") act on its editor. **Why:** "Trim trailing whitespace", Alt+Q or "Replace all" changed a file the user did not see.
- **A comparison is of the active document, or of no document.** A comparison of a file that is not an open document
  (a file of a commit from the git log, a file deleted from the work tree) sets the shown document aside: no document
  is active while it is shown (no file selected in Open files, no file header, Save and the file's commands off), and
  the document comes back, as it was left, when the comparison ends (Ctrl+W, its ✕); a document chosen meanwhile is
  shown instead. A file's history compares its commits with the file shown under them. **Why:** the document left
  under such a comparison was the target of whatever acted on "the file" (reload, hex view, compare with disk, its
  header), each of which needed its own check; with no document there is nothing out of sight to act on.
  **The same rule holds with the keyboard in the read-only secondary pane** (`MainEditorOutOfReach`): copy and select
  all act on the pane, cut, paste, undo and redo are refused there with a word why, the editing commands cannot run.
  **Why:** in the pane Ctrl+C copied the main editor's line, Ctrl+D, Ctrl+Q and Ctrl+Z changed the main document.
  **Going to a search result of the active document ends a comparison over it** and selects the result in the editor.
  **Why:** the result was selected in the hidden editor; nothing seemed to happen.
- **Lines are matched as WinMerge and git do**, after the plain line diff (DiffPlex, Myers): inside a changed block
  (lines deleted and others inserted in one place) the lines are paired by similarity, in order (character-pair Dice
  coefficient, indentation and case left out, ≥ 0.5; the pairing with the most similarity overall). A line with no
  similar line on the other side is shown as deleted or inserted (red / green), not as changed; paired lines get the
  character diff, the caret's counterpart and the scrolling follow the pairs. A block with nothing alike at all (or
  larger than 250 000 line pairs) is paired in order, as before. **Why:** by position the first old line was compared
  with the first new one whatever they were, and the marked character changes were nonsense (user's report). An
  inserted or deleted block that could equally stand a line higher or lower is moved to where its edges are blank
  lines (git's slider heuristic): a new method ends with its own blank line, not the previous method's `}`.
- **Lines (and words) found on one side only are left out before the diff** (GNU diff's first step,
  `SharedItemsDiff`): they can pair with nothing, so the longest common part is the same, but Myers takes time by the
  number of differences, and two very different files of 40 000 lines took 13 s on the UI thread. The word comparison
  and the merge use the same; positions in a block are counted on from the last one, not from its start.
- **Nesting has a depth.** Parsers that recurse (TeX formulas, the preview's quotes and lists, the HTML tree of a
  paste) stop at a depth no real text reaches (TeX 100 levels, quotes/lists 32, HTML 256): deeper TeX is shown as
  written, a deeper list item or HTML element becomes a sibling of the deepest. **Why:** some thousands of `{`, `>`
  or `<div>` overflowed the stack, and a stack overflow ends the process without a backup of the unsaved work.
- **A file is content from anywhere.** Images are loaded without a click, so one on another computer
  (`\\server\…`, `file://server/…`) is not loaded unless it is on the document's own share: Windows would connect and
  offer the user's NTLM credentials. An image is decoded only up to 64 million pixels (the size is read from the
  header first): a small file can say 100 000 × 100 000 and the out-of-memory error ends the process. The exported
  page writes no `javascript:`/`vbscript:`/`data:` link and no image of another computer (`MarkdownHtml.SafeUrl`).
  Links are only of the kinds a document links to (http(s), ftp, mailto, tel, a local file); images only local or
  `data:image`. **Why:** the same HTML goes to the clipboard when table cells are copied, where no page policy holds:
  pasted into Word or a mail program, `ms-msdt:`-like addresses start programs and network images are fetched.
- **A repository's own configuration names no program git runs for the editor.** A folder from an archive brings
  its .git, and the editor runs status and diff by itself when a file is opened: `core.fsmonitor`, `filter.*.clean`
  and `diff.*.textconv/command` there ran their programs, and `gpg.program` with `log.showSignature` at every log.
  Every git call has `core.fsmonitor=false` and `log.showSignature=false`, the filters the repository's files define
  emptied, its signing programs set to git's defaults, and diff-making commands
  `--no-ext-diff --no-textconv` (`GitService.GuardsFor`). The editor reads those files itself first, one by one with
  `git config --file --no-includes` outside any repository: .git/config, config.worktree, the files they include, the
  submodules' configs. **Why:** a path to another computer in them (the .git file's gitdir, commondir, alternates,
  an include, `core.worktree`, `core.excludesFile` …) makes git connect there at the first status, and Windows
  offer the user's sign-in; git is then not run in that repository at all (remote addresses excepted: only fetch and
  push use them). Only the exact commands `git lfs install --local` writes (`git-lfs clean -- %f`, `git-lfs
  filter-process` …) are kept, since emptying them shows every LFS file as changed. **Why exact:** a filter is a
  shell command line, so anything that merely starts with `git-lfs` (`git-lfs version; evil`) runs the rest too. A
  filter whose name holds `=` stops git in the repository: `-c` splits at the first `=`, so `-c filter.a=b.clean=`
  sets `filter.a` and the filter stays (`GIT_CONFIG_COUNT` would take any key, but older git ignores it silently). The user's own (global, system) configuration is trusted. Not covered: hooks and the programs of
  fetch, push and signing commits, which run on what the user asks for (as in every git client).
- **Paths the editor gives git are literal** (`--literal-pathspecs` on add, restore, rm, ls-files, log, blame and
  diff, `GitService.LiteralPaths`). **Why:** git reads a path after `--` as a pattern too, and `[`, `]` are allowed
  in Windows file names: Discard changes on `notes[1].md` also threw away the work in `notes1.md`. The editor never
  passes a pattern on purpose (the git console only shows the commands it ran). **Not on every call:** the setting
  passes to the git processes a command starts, and `stash push --include-untracked` uses pathspec magic of its own
  there; with it literal, untracked files were stashed and left in place.
- **Paths in solutions and projects on another computer are left out** (`SolutionReader.Resolve`), for the same
  reason: opening a .sln looks at its projects at once.
- **What another computer is** (`FolderFiles.OnAnotherComputer`, one rule for images, solutions and git): any path
  beginning with two slashes, unless it names the same server and share as the base. A server without a share
  (`\\server`) counts too, and the long form `\\?\UNC\server\share` is read as its server and share. The paths are
  compared as text, not by `Path.GetPathRoot`, which is `/` for all of them on macOS and Linux.
- **Web addresses go to the browser written out by `Uri`** (`WebAddress.ForBrowser`): quotes and spaces escaped, so
  the address stays one argument of the browser's command line; a mail address loses `attach=` (some mail programs
  attached any file a link named).
- **Programs are started by their full path** (`Executables`): git and the terminal from the folders of PATH given in
  full, PowerShell and Explorer from Windows' folders. By name alone Windows (and .NET) looks in the current folder
  first, which can be a folder a document was opened from. For the same reason DLLs are not looked for in the current
  folder (`DllSearch.LeaveOutCurrentFolder`, first thing in `Main`): a program started for a file from Explorer has
  that file's folder as its current folder.
- **Walks of a folder do not go through links** (`FolderFiles.IsLink`: the file tree, a solution's project folders,
  search and replace in files): a junction to a folder above made the walk endless, one elsewhere took outside files in.
- **The single-instance pipe is the user's own** (`PipeOptions.CurrentUserOnly` on both ends): its name is
  predictable, and another user of the computer could take it first and be given the paths of opened files.
  Each start that connects is served on its own pipe instance, with 10 s to send its files; the window listens
  before it is made, and a later start waits up to 15 s for it. **Why:** one read without a limit on the only
  instance let a start that connected and sent nothing stop every later hand-over, and a first window slower than
  3 s to start (restoring backups) made files from Explorer come up in windows of their own.
- **A link to another computer is opened after a question**: its address is hidden in the formatted text, and
  Windows connects (and offers the user's sign-in) already to look whether the file is there.
- **Line pieces are handled at once, by index.** `LineRender` answers by column through indexes built once
  (`IsHidden`, `BreakAt`, `StylesAt`, `EntityAt`); colorizers queue their changes and apply them in one pass
  (`BatchedColorizer`: AvaloniaEdit's `ChangeLinePart` walks the whole line each time); symbols are made normal weight
  only inside bold text; the preview appends text of one style to one run and writes `<br>` as "\n" (Avalonia walks a
  paragraph's inlines from the first), shows a missing picture as text, and splits long lists into sections like long
  tables. **A line of more than 1000 pieces of markup is shown as written** (`MarkdownView.MaxPiecesShown`), as
  AvaloniaEdit shows lines over 3000 characters without generators: AvaloniaEdit itself walks a line's elements to find
  a position and its rows to draw each background. Not ours to fix: Avalonia wraps a very long run without a break
  opportunity (`&amp;&copy;…`, a minified line) in time by its square, and lays out long bidirectional text slowly.
- **Pairs of brackets are found in one pass** (`InlineParser.Closers`): a scan from each `[` to its `]` went to the end
  of the line for every unclosed one, a line of them took seconds at each key press.
- **F7 / Shift+F7 stop at the last and the first change** (the status bar says so) instead of wrapping around: in a long
  review a jump back to the top lost one's place (user's decision). In a comparison of folders they go on to the next and
  the previous file (§ 8b).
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
- **The changes are marked on the comparison's scrollbars too** (`ScrollBarMarks`), in the Map's colours: on each
  side its own lines, in the word view its lines. **Why** (user's request): the Map is often not shown (the Git tab is
  open), and other comparison programs show where the changes are on the scrollbar. A mark is at the place of the
  track the thumb has when the line is at the top of the view (the line's height in the editor, so wrapped lines and
  grids count), at least 2 px. Drawn as an adorner over the scrollbar that takes no clicks: the scrollbar and its
  thumb work as before. The marks are a strip along the left edge, a third of the track's width, as in Visual Studio:
  over the whole width they hid the thumb where much was changed (user's report). Fainter marks were rejected: a
  change of one line would hardly be seen.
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
  staged changes too; only a file deleted from the work tree has none, and then no document is active). In a window
  started on a repository (Explorer's "Eel-ditor Git"), files opened only to look at them (`Temporary`, below) do not
  make it save its session over the user's; a file the user opens (Ctrl+O) does, as before.
  **Why:** two read-only snapshots left nothing to do but look, the toolbar did not say what was shown, and "with
  disk" compared whatever document happened to be active. **Open file** (and a double click) leaves the comparison
  and shows the file in the editor: selecting the row already shows the changes, so both used to end in the same view.
  Only a click shows a row's changes: a rescan (after a save, a file opened, F5) gives the lists new rows, and the
  list selected the equal row again, which brought back a comparison the user had left (a file opened from Explorer
  stayed hidden behind the comparison of another). **A file the user opens** (Explorer's "Open with", File → Open,
  Recent, a drop, a link) is shown to be edited: a comparison over it ends, a comparison still being read gives way.
  A slower comparison still being read does not come back over a later click.
- **Files opened from the Git tab are for a look** (`EditorDocument.Temporary`, user's request: every file looked at
  from the Git tab ended in Open files): a row's comparison and "Preview file" open a file that is not open yet without
  adding it to Open files, the session, Recent or Ctrl+Tab; it is closed (unchanged, so nothing is asked) when another
  document or comparison is shown, as VS Code's preview tab is replaced. It joins the open files when it is edited
  (an edit must be in a list, a backup and the session), opened in any other way (Ctrl+O, Explorer, a link), or with
  "Open file" in the row's menu, which keeps a comparison of it on screen. A file open already stays as it is.
  The menu's two items are **"Preview file" and "Open file"** (user's naming: "Open file" next to "Add to Open files"
  read as the same thing twice; opening means joining the open files everywhere else too).
- **An old version of a file is a view, not a file** (`EditorDocument.Version`, user's request; it was an unsaved document
  "Untitled 2" without an extension, at the end of Open files): "Open revision" in a file's history and "Open this version" in
  the log show it read-only, named "a.md (3f07b79a)", next to its file, which stays marked in Open files. It is for a look as
  the files above: in no list, session or backup, gone when another document is shown. A bar says which commit it is, with
  "Show changes" (what the commit changed), "Compare working copy" (the version on the left, the working copy on the right: hence not
  "Compare with working copy", user's remark) and "Close"; "Save as" writes a copy. **Rejected:** a row under the file or a section "Old versions"
  in Open files: something more to close by hand, for a thing looked at once.
- **One table of commits** (`LogTable`; user's request): the repository log, svn's log and a file's history have the same columns, header,
  font, size, colours and names of commands. The history shows the lines changed in that file, as the log narrowed to it does; svn
  gives no such numbers, so there the column is missing. "Full log…" in the history opens the log at the chosen commit, for its message
  and other files. **Why the panel stays:** it is about the file in view and follows it; the log is about the repository.
  Its commands need a chosen commit and are disabled without one, except "Full log…". The font size is one setting for the log and the history;
  the zoom keys act on the history while the keyboard is in it, otherwise on the text.
  Preferences have both sizes in one row (user's request); what is open takes them at once.
- **The command that a double click runs is bold in the context menu** (`AsDefault`; user's request, as in Windows): "Show changes" in the log
  and the history, "Preview file" in the Git tab. Where a double click does nothing of its own, nothing is bold.
- **The history's button is a state, not an action** (user's request): the panel follows the file, so the button says whether it is there and
  turns it on and off, with its menu command and keys. It is on from the click, while the commits are read. "File history" in the menu of a
  file only ever shows it.
- **A file's history in the bottom panel is always of the file shown** (user's report: file A in view over the history of
  file B). Another document shown, by whatever way, brings its own history; without a repository the list is empty, and the panel
  stays, so that going through files does not open and close it. For svn the login is not asked for on the way.
- **A right click on a Git row only selects it for its menu**: it does not show the row's changes (that took the focus
  to the comparison and closed the menu as it opened), nor fold a folder.
- **A context menu is held by its list, not by the clicked row** (`ContextMenus`, one handler for the whole program). Avalonia closes a menu
  whose row goes away, and a refresh makes the rows anew: a right click in a window without the focus activated it, refreshed the Git tab and
  closed the menu. It looked like the bug above but had another cause. A test opens every menu of the window and activates the window.
- **The Git tab's two lists share their height by a splitter** between them (user's request: the proportion could not
  be changed); the unstaged list's share is kept in the settings (`GitListsSplit`). The splitter is drawn as the
  window's other splitters are: a transparent one would be as hard to find.
- **The Git tab's lists by folder** are a tree as the open files' groups are (folders first, a folder inside another
  named relative to it, a count of the files in it), and **look as that tree does** (user's question whether the
  difference was meant: it was not): the same arrows (one shape and size for every tree, `TreeArrowCollapsed`/`Expanded`
  in Styles.axaml, between the theme's 12×6 chevron and the Git tab's 8×4 arrow: user's request), indents, row
  height, fonts and path separators, a file's name
  in the colour of its state and the state's letter on the right; a click on a folder folds or unfolds it and does not select it
  (Stage, Unstage and the files' menu act on files only; "Stage all" includes the files of folded folders). **A right
  click on a folder** gives "Stage the whole folder" (in the staged list "Unstage the whole folder"): its files and
  its subfolders' files, also folded ones (user's request: a narrower "Stage all"). A menu with nothing in it does not
  open (it showed as a thin black line beside the folder). By name and by date (modified on disk) they are flat lists
  naming each file's folder.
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
  shows in the git console, which opens when one fails. A revert or cherry-pick stopped by a conflict asks what a pull asks:
  resolve it or abort; Continue, Skip and Abort are then in the Git tab's "…" menu (it was left to a terminal, although the editor resolves the
  conflict itself). While one operation waits no other is started: its "Abort" would abort the earlier one. A tag is sent by "Push tag" on its commit, or
  at once by a box in the dialog that makes it. **Why** one at a time and not `--tags`: that sends every local tag; the box is not ticked, because a
  public tag is hard to take back.
- **Blame** (Compare → Blame): a column left of the line numbers with the commit that last changed each line (short
  hash, date, author; the label on the first line of a block in view, blocks of one commit shaded alternately, the
  subject in the tooltip). It is the blame of the text as it is in the editor (`git blame --contents`), so lines
  changed since the last commit say "not committed", and it follows the edits after a pause and the document shown.
  A click opens the repository log at that commit (loading further back until it is found).
- **Staging a part of a file** (user's request) is done in the comparison a click on the file in the Git tab opens; there is no
  separate "staging mode" and no patch to edit. One button over the index's side: "Stage change" in index ↔ file, "Unstage
  change" in HEAD ↔ index; also in the context menu and the Compare menu, Ctrl+Shift+Enter for both. The traps, and what is done about them:
  - *What exactly will be staged?* What is outlined: the change F7 goes to, or, when text is selected, the changed lines of the
    selection (the outline shrinks to them and the button says "Stage selected lines (3)"). A line goes with the similar line it
    replaces. A selection with no change in it stages nothing (the button is off), never the change around it. In the word view it is one
    change of words, the rest of the paragraph stays: staging the whole line there would take changes the outline does not show.
  - *Text not saved.* The comparison shows the editor's text, git and the next commit know the file: "Save and stage" is asked
    for, or nothing happens. Otherwise a commit would hold text that is in no file.
  - *The change disappears from view.* It went to the other list: the status bar says so and how many are left, the next change
    becomes the current one, and a file in both lists is marked "in part" in each.
  - *A stale comparison* (the file or the index changed by another program): both texts are compared with git's just before; when they
    differ nothing is staged, the comparison is refreshed and the status bar says it.
  - *Noise in the commit.* Staged lines take the index's line endings and byte order mark. When only those differ in the end, the
    status bar says why the file is still in the unstaged list.
  - *HEAD ↔ file* (Compare with HEAD) has no such button: its left side is not the index, so a change shown there may be staged already.
  - The key is not Alt+Left (copy to the left, as in WinMerge): Alt+Left is Back everywhere else, and would stage by mistake.

  How: the new content of the index is built from the bytes git stores and written with `hash-object` and
  `update-index --cacheinfo`, not with `git apply` (no patch that may fail to fit, any subset of lines). The file's lines as git stores them come from `git add` into a copy
  of the index, so line endings and attributes are git's own. Staging the last part is a plain `git add`; unstaging the last one a
  plain `git restore --staged`. Binary files, UTF-16, links and files that go through a filter (git-lfs) are staged whole only.
- **A comparison opens at its first change**, also when that one is on the first line (it opened at the second one).
- **Log and Blame of a file, log of a folder in the context menus** (user's request): of the Git tab's rows and of the Open files' files and
  folders, for git and svn. They open the repository log narrowed to the path; "Log" of the panel shows the whole one again. The command was
  only in the Compare menu, as "File in repository log", where the user did not find it. A renamed file not committed yet has its log under the old
  name. New files have neither. Blame opens the file for a look and turns the column on.
- **Clone** (user's request): File → Clone repository, and the last item of the Git tab's list of repositories, under a line (there also while
  the list is empty). **Why there:** it adds a repository to that list; a button beside the list took the room of the repository's path, and the "…" menu
  is about the current repository. Only a choice in the open list runs it, not the arrow keys or the wheel over the closed one. An address in the clipboard is filled in only when it is surely a repository's; the folder to be made is shown before it is made.
  The folder's name follows the address until the user types another one. The branches are read from the server when their list is opened, not while the address
  is typed: each reading is a connection and may ask for a password. "Download the submodules too" is ticked each time (a project seldom builds without
  them; the user's decision: a checkbox, for who does not want them at once). They are a second command (`submodule update --init --recursive`): when one cannot be
  read, the repository is there and opens, and a message says what is missing. No options for LFS (git runs it by itself where it is
  installed) nor for a PuTTY key (ssh and its agent have the keys). The git console
  shows the command; the new folder opens in a window of its own, as "Open folder" does. That window's Git tab shows the folder's
  repository before any file is open.
- **Unstaged files: All / Changed / New** (user's request), a second row of options under By folder / name / date (user's request; under the list's header they did not fit), below a line, as the two rows looked like one setting (user's feedback), with the counts of both kinds. **Why a filter and not a third
  list:** the sidebar has no height for three. The traps of a filter: the counts always tell of the hidden files; "Stage all" becomes "Stage
  new" / "Stage changed" and takes only the listed ones; with one kind only the filter is off and cannot be chosen (never an
  empty list; the row stays, so that nothing jumps); the staged files are never filtered, or a commit would hold unseen files; it is not remembered between runs or repositories.
- **Clone and Create git repository in the list of repositories have the colour of links**: they read as two more repositories (user's report).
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
  tracks none (with several remotes the question has their list; the server is asked first whether it has a branch of that name: then tracking it is
  offered, and its other commits are dealt with as after any rejected push); after a rejection it fetches and looks at the remote's extra commits. If the local branch had all of them
  once (reflog: they are its own versions from before an amend or rebase), "Force push" is offered
  (`--force-with-lease` pinned to the commit shown). If any is somebody else's, only Pull is: force would destroy work.
- **The "…" menu** has what is used less: continue / skip / abort, fetch --prune, merge a branch into the current one (asked,
  autostash), rebase the current one onto a branch, rename a local branch, remotes, delete a local branch (`-d`; `-D` only after a second question; remote branches are not deleted), stash
  (new files included), pop, the list of stashes with apply / pop / delete, and the submodule commands.
- **Rebase onto a branch** (user's request): the question lists the commits that are made again, and says how many are on the server
  already: rewriting those is the trap of rebase, and merge is named as the way out. When the branch has all the other's commits nothing is run.
- **Renaming a branch** renames the local one only. When it tracks the branch of its old name, it stops tracking it (git refuses to push to a
  branch of another name) and the next Push offers to create the new one. The old one on the server stays: others, or an open pull request, may use it.
- **A new repository** (File → Create git repository, and in the list of repositories after Clone): `git init` in the active file's or the
  window's folder. The first branch is the user's `init.defaultBranch`, else "main" as on servers. A folder inside a repository is asked about. **Its first Push asks for the
  server's address** and adds it as "origin", instead of git's "No configured push destination". Addresses are otherwise in "…" → Remotes; a
  password in one is not shown in the menu.
- **Left to a terminal** on purpose: interactive rebase, worktrees, bisect, deleting tags and branches on the server.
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
  unsaved changes) an open file is closed and the file goes to the Recycle Bin (Windows) or the Trash (macOS:
  NSFileManager; Linux: `gio trash`, else the freedesktop.org Trash in `~/.local/share/Trash`); on another system it
  is deleted for good, and the question says so. macOS and Linux deleted for good before (a macOS user's report). An untracked file had no other way out of the Git tab's list.
- **A file changed on disk while edited: "Merge"** (next to reload / compare / reject the changes on disk) is a three-way merge of the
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
  **The bar and its commands (F8, accept …) are not at hand while a comparison covers the editor** (e.g. of the
  conflict's sides): they act at the hidden editor's caret. **Why:** "Accept incoming" under "Compare sides" resolved a
  conflict the user did not see.
- `GitService` runs git at below-normal priority, results cached per repository and refreshed after save, on
  activation and when `.git/index`/`HEAD` change. On activation also the repository shown in the Git tab without an open file of
  its own: a file deleted there and brought back outside the editor stayed listed as deleted.
- **Unstaging a renamed file takes both its names** (`GitEntry.StagedPaths`): with the new one only, the old one stayed staged as
  a deleted file. In a repository without a commit unstaging is `git reset`, as `git restore --staged` needs HEAD.
- **A console beside the window is followed at once**: the index, HEAD and its log of the repositories shown are watched
  (`GitService.StateFiles`). Refreshed only on activation, the lists showed what was staged before, and the first click acted on it.
  The comparison shown is read again too, after staging, unstaging and discarding in the lists as well.
- **Staging a file with unsaved changes saves it first or stages nothing**, as staging a part of it does: git takes the text from
  the disk, and what was typed stayed out of the commit without a word.
- **Discard is offered only where the index has a text to bring back** (`GitEntry.CanDiscard`): `git restore` writes an empty file
  over a new one added with `git add -N`, and refuses all the files chosen when one is in conflict. `DiscardAsync` asks git again
  before it runs. A file renamed on the disk and added so is a new file and a deleted one, each staged on its own.
- **Many paths go to git on its standard input**: a Windows command line has at most 32 767 characters, and "Stage all" of a thousand
  files did nothing.

- **Contents of code and markup** (user's request; `EelDitor.Core/Outline`): the Contents tab also lists the namespaces, types and functions
  of C, C++, C#, Java, JavaScript, TypeScript, Python and Rust files, nested, what an SQL script creates, and the elements of HTML and XML files, at most 4 levels deep (user's decision: deeper ones are the content, not
  the structure). "Display as" decides, then the extension. The text is read beside the window's thread.
  - *C++ without a compiler:* includes and macros are not known, so a declaration goes by its shape, and what has no clear name is left
    out: a missing entry is better than a wrong one. Declarations are listed too, not only definitions (a header would be empty). Each
    branch of `#if` is read as if it were the only one: both often open the same brace. `Type name(a, b);` looks the same for a function
    and a variable and is listed as a function. Functions are shown without their parameters.
  - *Our own readers, no library* (asked by the user): libclang and the like are compilers of tens of MB per platform that need the project's settings, and
    tree-sitter is native code to ship for each platform. A list of names needs only strings, comments and brackets told apart (`Code`),
    and each language's declarations found among them. If "go to definition" is ever wanted, tree-sitter is the thing to consider.
    The Python, C# and JavaScript / TypeScript readers were compared with `ast`, Roslyn and the TypeScript compiler on thousands of files.
  - *Listed are types and functions*, not fields, properties or constants, nor what is inside functions. In JavaScript a constant that holds a
    function counts as one. In SQL, only `CREATE`.
  - *HTML* leaves out parts of a sentence (`a`, `b`, `span`…). An entry shows what tells it from others of its name: `#id`, `.class`, the
    `name` or a similar attribute, or the text of an element that has only text.

---

## 8a. Subversion

- **The Git tab serves svn working copies too** (user's request), with what both systems share in the same places. The nearest
  `.git` or `.svn` above a file decides (`Repositories`); a folder with both is git's. The tab is always named "Git/SVN", whatever the
  repository, so that it is clear what is supported (user's decision; "Repo" was tried before). It is called the Git tab in this file.
- **One list with check boxes, no staging area** (user's request; TortoiseSVN's commit window does the same). Changed files come first
  and are ticked, new ones follow under their own heading and are not. **Why:** svn has nothing like git's index, and a
  second list would look like it; a new file is often a build's output and gets into the repository only on purpose. Ticking a new
  file adds it with the commit. Ticks are kept while the files change, for the window's lifetime. Files of the changelist
  "ignore-on-commit" start unticked, as in TortoiseSVN; files in conflict cannot be ticked (svn refuses the whole commit).
  Ticking does not fill the list anew: it would jump to its beginning.
- **What a commit needs besides the ticked files is added to it**: new folders above them and the other half of a move. A file missing
  from the disk is committed as deleted.
- **A commit goes to the server at once**: the message field and the button's tooltip say so. No Push, Amend, branch menu or staging of
  parts. When the server has newer versions, the editor offers Update. Update postpones conflicts; they are settled in the
  editor as git's, then "Mark resolved".
- **Switch, merge and branch / tag are left to TortoiseSVN** (its windows open from "…" where it is installed). **Why:** they work on
  folders of the server and need a browser of the repository.
- **The log is a window of its own**, much simpler than git's (no graph; the only filter is a path), read from the server 100 revisions at a time.
- **Blame is of the saved file** (svn has no `--contents`), laid onto the editor's text by our line diff; it is asked from the server once
  per saved version.
- **The password goes through standard input**, never the command line (other programs can read that), without a line end: svn on
  Windows takes that for a part of the password. Svn remembers it where TortoiseSVN does; the editor stores nothing.
- **File names go to svn through a `--targets` file in the code page svn reads.** svn on Windows takes its arguments in one code page and
  reads them in another, and a letter missing there becomes `?`, which Windows expands to *other files*. A name that cannot be written
  is given by its short (8.3) name, or refused (`SvnText`). Known limit: a file with such a name that is already gone from the disk
  has no short name, so its deletion cannot be committed here.
- **Externals are left out** (`--ignore-externals`): they are other working copies.

## 8b. Comparing any two files and two folders

Code: `FolderComparison` (Core), `MainWindow.Compare.cs`, `ComparePanel`, `CompareDialog`. The model is WinMerge and CSDiff.

- **Two files: both sides are open documents**, editable, each with its own ● when unsaved. Ctrl+S saves the side with the
  caret. It used to save the right one whichever was being edited. "Diff vs another file…" works the same way. Files opened
  only for a comparison are closed with it unless they have unsaved changes.
- **Folders are compared in a window of their own** (user's decision), started by Compare → Compare folders…, by a folder's menu
  in the tree, by Explorer or by `--compare <left> <right>`. Like other windows beside the main one it remembers nothing and
  takes no files from other starts.
- **One tree of both folders at the side, the chosen file beside it** (user's decision), not WinMerge's full-width table: it is the
  layout of every other Eel window. Signs: ≠ different, ← → on one side only, ≈ the same text with other line endings or
  encoding, = identical, ! unreadable. Identical files are hidden at first. A file that becomes identical while it is shown stays.
- **≈ is a state of its own**: such a file shows no changed line, so "different" would look like a mistake, and "identical"
  would be untrue.
- **Files are compared by content**, never by date: dates of a copy or a checkout say nothing.
- **Browsing only** (user's decision): nothing copies or deletes files between the folders. Lines can be copied and saved as in
  any comparison. A file that is on one side only is shown read-only beside an empty text.
- **The dialog shows the dates** (user's request): when each folder was created and its newest file, with "newer" at the later
  one. The newest file is used because Windows changes a folder's own date only when its direct entries change. There are
  buttons to swap the sides and to choose a recent pair.
- **Options** (user's request): skip files ignored by git (on at first), skip binary files, ignore spaces and tabs. When one folder
  is in a repository and the other is a plain copy, the rules of the repository apply to both, or the copy's `bin` and `obj`
  would all be "only on the right". A folder that is itself ignored by the repository around it is read from the disk.
  `.git`, `.svn`, `.hg` and `.vs` are always left out; links are not followed.
- **Ignoring whitespace is for comparing only, never for staging**: staging a shown change must take what git sees.
- **Explorer**: two selected folders or two files, "Compare in Eel-ditor"; one folder, "Compare in Eel-ditor with…". This is an
  `IExplorerCommand` in our menu extension, as a plain registry command starts once for each selected item. Folders open the
  dialog first. Elsewhere than on Windows there are the Compare menu and the command line.

---

## 9. Commands, shortcuts, localization

- Every user action is an `AppCommand` (id like `file.reload`, `edit.undo`) reachable from menu, toolbar and keymap,
  with Visual Studio-style two-step chords supported.
- **AltGr always types.** On Windows AltGr = Ctrl+Alt; when Ctrl+Alt+key produces a character in the current layout,
  the character is typed and no shortcut fires (`KeyMap.IsAltGrText`). Commands therefore have non-Ctrl+Alt shortcuts
  (Ctrl+Shift+…, F-keys); Ctrl+Alt remains only as an alias and for non-character keys (arrows, Backspace, Delete), and
  only from the left Ctrl and Alt: with AltGr itself held (`KeyMap.IsAltGrHeld`) no shortcut fires at all. **Why:** "ą" and
  at once Backspace deleted a table row. New code that looks at Alt asks `KeyMap` (`IsAltShortcut`), not the modifier.
- **macOS: Cmd for Ctrl, the menu at the top, Finder** (a macOS user's report; `Shortcuts`, `MacMenu`). The commands
  are written with Ctrl and on macOS every Ctrl in them is Cmd (also in the menus and the shortcuts list, shown as
  ⌘ ⌥ ⇧), so there is one list of shortcuts, not two that drift apart; moving and deleting by words and copying a
  dragged selection use Option there, as Mac programs do. Ctrl+Tab stays Ctrl (Cmd+Tab is the system's). The window's
  menu is hidden and mirrored into the bar at the top of the screen: one menu built once, whose native items click
  the window's items and are built again from them before they open (states, encodings, recent files); About and
  Settings are in the program's menu, set in `App.Initialize`, before Avalonia makes its own. macOS takes a shortcut
  from the menu before the window sees the key, and not from a disabled item, so items with a shortcut are enabled
  while their menu is closed (Find stayed disabled from the start, and the text went into the document: user's report);
  in a text box the menu's clipboard and undo act on the box and the editor's commands do nothing (`DoneInTextBox`). Files opened from Finder come as an activation (`App.FinderFiles`), not as
  arguments; the bundle declares text and any file in `CFBundleDocumentTypes` for Open With. Untested on a Mac by us:
  the reporter tests it.
- **Option types on macOS** (macOS's AltGr): Option (+ Shift) + a key that gives a character (ż, ć, Ω) is text, never
  an Alt shortcut (`KeyMap.IsOptionText`; user's report); Option with arrows or Enter is still a shortcut.
- **Alt alone opens the menu bar** (Avalonia, as in every Windows program), **but not an Alt released after the window
  lost the focus**: Alt+Tab away presses Alt in the window and Alt+Tab back releases it there, which Avalonia took for
  Alt pressed alone; the menu then had the focus and the arrows went into it, while Ctrl+V still pasted (user's report:
  "after a paste, Up went into the menu"). The release still reaches Avalonia, so that it forgets its Alt (swallowed,
  the next Alt pressed alone did nothing), and the menu it opens is closed at once with the focus given back.
  **AltGr never opens the menu** either, by the same way: Windows sends it as Ctrl+Alt, and released without a letter in
  fast typing it moved the user to the File menu (user's report). The right Alt of a layout without AltGr comes without
  Ctrl and still opens it.
- **Underlined letters** (`AccessKeys`; user's request) in the menus, context menus and dialogs. They are chosen from the
  label shown (first letter, first of another word, any free one), not written in the translations: each language gets
  its own, a new command needs nothing, and a label without a letter that a Latin keyboard types without AltGr (Cyrillic)
  has none. **Not in "Find and replace in files"**: its letters go by the English labels and are the same in every
  language (user's decision: Alt+A, C, W, E are known from Visual Studio), underlined where the label has them, always in the
  tooltip; Alt+R, Replace in the find bar, is left without a meaning there. The bar
  leaves out the letters of Alt shortcuts (Alt+Z, Alt+Q). As in Windows, the bar and the dialogs show them while Alt is
  held (always with Windows' own setting for it), an open menu always. Lists of names (recent files, branches) have none.
  An open menu is a window of its own on Windows, where Avalonia does not find its letters: `OnMenuKey` does; headless
  tests do not show that difference. Not on macOS.
- **In a text box** (the find bar, the filter, a dialog) the commands that edit or move in the document's text
  (`ActsOnTheEditorsText`: those not allowed while comparing, `edit.*`, copying a side of a comparison) do not run:
  Ctrl+D in the find box duplicated a line of the document behind it (user's report). The line commands (duplicate,
  delete, move, comment, case, trim, indentation) are off in a read-only document: AvaloniaEdit's read-only mode stops
  typing only, not changes made through the document.
- Shift+Insert / Ctrl+Insert work as paste/copy.
- **All UI text goes through `Loc`** (`Lang/<code>.json`: `pl`, `en`, `isv`, `isv-Cyrl`, `neolatino`, `folkspraak`). Missing keys fall back to English,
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
  Neolatino (the pan-Romance language of Vía Neolatina; no ISO code, so the code is `neolatino`): commands are
  **infinitives** (*Salvare*, *Annullare*), as its course prescribes for programs, unlike Polish and Interslavic. Words
  come from the Grande Dictionario Neolatino; a missing word is built by the user's rule: the Italian or the Spanish
  word, whichever is closer to Latin, else a compromise, with Portuguese, French and Romanian deciding a tie. The
  dictionary, the grammar and the built words are in the neolatino-translator skill, `NeolatinoCheckTests` runs its
  `neo.py check` (accepted names in `tools/neolatino-allow.txt`), notes in `Lang/neolatino-notes.md`.
  Folkspraak (the pan-Germanic language; it has neither an ISO code nor an official standard): commands are infinitives
  too, after their object (*Linie eliminere*). Words come from the Folkspraak column of the same dictionary; a missing
  word is chosen by a vote between German, Norwegian and Dutch, ties go to German (user's rule), and a word that is
  clearer to Dutch and Norwegian readers is preferred when Germans lose little. The user's choices: *feler* (not
  *falt*), *und*, *oder* (not *and*, *or*: too English). Same arrangement: folkspraak-translator skill,
  `FolkspraakCheckTests` with `folk.py check`, `tools/folkspraak-allow.txt`, `Lang/folkspraak-notes.md`.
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
  first; a search takes the character itself, its code (U+2713) or words of its **English Unicode name** ("plus minus"
  → ±; every word starts a word of the name, short names first). .NET has no character names: they come from Python's
  `unicodedata` (`tools/make_unicode_names.py` → `Assets/unicode-names.txt`, about 4,900 names, 150 KB) for the
  window's categories and the ASCII symbols. **English only**, and the window says so under the box (user's decision):
  there is no Polish or Interslavic list of the names. A click inserts at the caret and the window stays open.
- **Find bar scope "Selection"** is a remembered range (anchors that survive Replace All inside it), set from a
  multi-line selection when the bar opens, or from the editor's selection when "Selection" is chosen by hand (an empty
  selection keeps the remembered range). Find, Find All, Replace and Replace All stay inside it; switching documents
  drops it and goes back to "Document". A selected match is replaced only if it is a match in the whole text (a
  whole-word match must not continue past the selection) and lies inside the scope. A block (Alt) selection gives
  one range per line (`Selection.Segments`). **Why:** its SelectionStart/SelectionLength cover everything from the
  top-left to the bottom-right corner, and Replace All changed the text left and right of the block too.
- **Searches never cut the text** (`TextSearch.MatchesIn`, `FindNext`, `ReplaceIn`): a scope or the caret limits
  where a match may lie, but the regex runs on the whole text. **Why:** `text[s..e]` and `Regex.Match(text, s, len)`
  make the cut's edges the text's edges, so Whole word, `^`, `$` and lookarounds matched there ("foo" of "xfoo" in a
  selection starting after the x; "foo" of "foobar" searched backward from inside it). Backward search is a
  right-to-left regex started at the caret. A match crossing the scope's edge is not found.
- **Whole word** checks a word edge only where the match's own edge is a letter, digit or `_` (as VS Code and
  Notepad++ do): "inc=" is found in "inc=5" but not in "xinc=5", "(b)" in "a(b)c". **Why:** the check wanted no
  letter after the match whatever its last character was, so a pattern ending in punctuation was never found before a
  word (found by the search tests). Letters are those of every alphabet (`\p{L}`), so "żółw" is not found in "żółwik".
- **The find bar follows the text and the caret** (review of 2026-12-25): the count is made again when the text settles;
  typing in the bar searches from the caret if it was put elsewhere since the last search; Ctrl+F3 puts its word into the
  open bar, so that F3 goes on with it; Ctrl+H (or Ctrl+F again) at a match inside the remembered selection keeps the
  selection and the pattern that found the match. **Why:** each went on with something older than what was on the screen,
  and Replace All after Ctrl+F, Enter, Ctrl+H changed the whole document instead of the selection.
- **The current match has a mark of its own** (`CurrentMatchMark`: an opaque amber box with a frame, over the selection and
  under the text, also in table cells). **Why:** the blue of the selection beside the pale blue of the other matches did
  not show where F3 had gone, least of all within one line. When what is typed is not found, the match selected before is
  no longer selected (it looked like a result beside "No results"); the search still starts from where it began.
- **"Look in: Selection" is off without a selection**, not hidden (the list keeps its order, a tooltip says why). The match
  the search itself selected does not count as a selection; a remembered range does.
- **The bottom panel** (search results, a file's history) closes with Escape when the keyboard is in it, and the keyboard
  goes back to the text; Escape in the text leaves it open. "Clear all" forgets all searches: "Clear" removed only the one
  shown and put the one before in its place, which looked like clearing piece by piece. The results have the
  editor's font and size: one setting for both (user's decision: few settings), changed in the settings, by Ctrl+plus /
  minus / 0 and by Ctrl+wheel over either. The repository log and git's console keep their own, shared by the two. Menus
  and trees follow the system's scaling. The default is 14 (10.5 pt; it was 13, small beside other editors).
- **"Find and replace in files"**: where to look is the first row, since it decides what the rest means, and a folder is
  its first choice (user's decision: the others repeat the find bar); it and the mode
  are radio buttons (all choices in sight). The window is as wide as its rows need in the language used. What the search
  says goes into a box of fixed height under the buttons, so the window does not jump; the text can be copied.
- **"Entire solution" and "Current project"** come first in the window of a solution (only the project in that of a project; user's
  request). They search the files the tree shows, read again first, and the project files; the filters and exclusions apply, a
  linked file is searched once. The current project is that of the active file, else the one chosen in the tree. "Folder" is everything
  under the folder given, in a project or not; in the window of a solution, folder or repository it starts with that folder.
- **Tab goes through the search forms as they are seen** (`FindBar.TabInOrder`). **Why:** from "Find" it went to "Replace all".
- **Alt keys of the search forms** (Alt+A Replace all, as in Visual Studio and Notepad++; Alt+Enter Find all; Alt+C / W / E / X
  the options) are the same in the bar and in the files window (`KeyMap.IsAltShortcut`: never AltGr). Replace all with the
  replacement field hidden only shows the field. **Why:** it replaced with the hidden, usually empty text, and "ą" typed
  in the bar ran it too.
- **Empty matches** (`^`, `$`) are counted, found and replaced one by one, as Replace All replaces them (the bar said "No
  results"). The editor selects "\r\n" only whole: a match of its "\n" alone is remembered beside the selection
  (`_searchMatch`), or Replace never took it for a match.
- **An expression that takes too long** is tried once (5 s), then its matches are not marked or counted until the user asks
  again. **Why:** every drawn frame tried it, so the window stood still. In files, only the file it was too slow in is
  skipped; it ended the whole search.
- **Replace All leaves out what cannot be edited** (a file shown as bytes, whose text is empty; the read-only Cyrillic
  view) and says how many it skipped. The caret stays at its text, not at its old offset.
- **Find in files says what it left out**: files it could not read, over 256 MB or too slow ("Skipped: n"). Files that another program is writing are read, as when a file is opened (`TextFile.ReadShared`; one held for a moment by a virus scanner is tried again for a second). Filters and exclusions are separated by
  ";" or ","; "*.*" among several filters means every file.
- **A search of many files stops at 10,000 matches** (`FileSearch.MaxHits`) and says so. **Why:** "e" in a large folder
  filled the memory with results nobody reads. Replace All in one document has no limit.
- **Confidential documents and binary files are searched only when asked** (user's decision): "Search confidential
  documents" (in the find bar only while there is one and all open documents are searched) and "Search binary files" (in
  the files window), both off at the start. **Why:** the results panel kept showing the text of a confidential document
  after it was hidden; matches in binary files are mostly noise. The current document is searched as it is. The mark
  is on open documents, so a closed file is not known to be confidential. Binary files are searched as bytes (the text in
  UTF-8 or the system's code page), a result selects its bytes in the hex view, and they are never replaced in.
- **Replace All in files and in all open documents shows every match with what it becomes** (`ReplacePreview`), each with
  a check box, before anything is changed: files on disk cannot be undone, and most open documents are out of sight, each
  undone on its own (user's decision). In one document it replaces at once. Only what is checked is replaced; a file whose matches are not those shown
  any more (`TextSearch.StillThere`) is skipped. At the limit, only the matches listed are replaced.
- **Going on from the other end of the text is said** in the find bar (in the status bar when it is closed), also while
  typing the search text. **Why:** the user does not like the view jumping to the top without a word.
- **Search results follow edits without any cost while typing**: a result set keeps each document's version
  (`ITextSourceVersion`), and a chosen result is moved through the changes made since. Not anchors: 10,000 of them
  would be updated at every key. The line numbers in the list stay those of the search. Text replaced as a whole (a
  reload, Replace All) falls back to the line and column.
- **F3 stays in the document shown**, also when all open documents are searched (user's decision: jumping between files
  loses the user); the results panel is the way through many files.
- **Up and Down in the find bar's boxes** bring back earlier texts (the history shared with the files window), and past the
  newest what was being typed. A text gets into it when it is used (Enter, Find all, Replace) or when the bar closes.
- **A selection taken as the search text is escaped** while "Regular expression" (or "Extended") is on
  (`SearchOptions.Literal`); changing the mode later leaves the text as it is.
- Comparison commands say what they do: "Diff vs HEAD", "Diff vs version on disk", "Diff vs another file…"; "Compare files…" and "Compare folders…" ask for both sides
  and stand first in the Compare menu. They were in the File menu at first; the user looked for them under Compare, where
  the comparisons of the current file are.
- **Menus are shallow where work happens often:** tables have a top-level Table menu; the Markdown menu lists the
  heading levels in place (no submenu); the plain-text view of Markdown is a View option.
- **Navigate menu** (user's decision): going to another document or place (Back, Forward, open file, next and previous
  document, line, bookmarks) has its own menu; View had thirty items.
- **The list of shortcuts (F1) takes its groups from the menus** (`CommandsByMenu`), not from the commands' ids. **Why:** a
  guess from the id put Back, Forward, Alt+Q and the conflict keys under Help. A command with a shortcut must be in a menu.
- **A digit's key is written D8**, not 8: the key gesture parser reads a bare number as a key's number (8 is CapsLock), so
  "Ctrl+Shift+8" was Ctrl+Shift+CapsLock. Both work, and Ctrl+Shift+CapsLock is the one shown in
  the tooltip and the menu (user's decision; on a Mac only the 8).
- **The split's direction is on the toolbar** (user's request): one button whose icon shows how the window is divided now;
  a click changes it. It can be used only while there is a second view (the secondary pane or the HTML preview). A
  comparison is always side by side.
- **The word diff's icon is not columns of lines** as those of the two comparisons (user's remark: the three looked the same):
  a word with a minus and one with a plus, amber beside their green and blue.
- **Toolbar buttons that cannot be used have no box**, only a dimmed icon: with the theme's grey box they stood out more than
  the ones that can be used.
- **Welcome screen** (`QuickStartWindow`; user's decision): a greeting and one page of features, not of shortcuts
  (Eel mode first, then the side panel and why it is there instead of tabs, comparing and Git, diagrams, integration with
  the system, good to know), not a manual, all on one screen without scrolling. Shown once ever, at a start with only the empty untitled document (never over
  a file just opened); later from Help → Quick introduction. Not modal: what it describes can be tried. Its text is one
  Markdown string in the translations, with the names of menus and options filled in, so they cannot differ.
- **Open folder…** opens the folder's tree in a window of its own, as a solution's (`--solution=` takes a folder too), and a
  file only when it is clicked. **Why not its files in this window** (user's decision): opening files in bulk would soon make
  the editor a browser of the whole disk. At most 20,000 files are listed, and the panel says so. The tree is read once.
- **Find a command** (`CommandPalette`, Ctrl+Space as in Aurora Vision Studio, user's decision): the menus' commands by words
  of their name or menu, diacritics ignored. Those that cannot run now are listed dimmed and last: a search that finds nothing
  would say that the command does not exist. Clear formatting moved to Ctrl+Shift+Space. On macOS it is Cmd+Shift+P (Cmd+Space
  is Spotlight, Ctrl+Space the keyboard's language), and the files filter keeps only Cmd+Option+F there.
- **Ctrl+P prints** (user's decision), as nearly everywhere; "Go to open file" is Ctrl+Shift+O.
- **Line breaks at edit gets smaller only where the toolbar has no room** (user's decision: only then): first the label is
  short ("Line breaks:"), then a small button with a menu takes the place of the label and the combo box. Together they take over
  250 px, and the table's buttons did not fit in half a Full HD screen.
- **On a selected row the text has the theme's plain colour**, not the accent's or git's, and the icon of an option that is on
  is white: coloured on blue had a contrast of 1.4 to 3.5.
- **One place per setting:** Preferences holds only what has no menu (theme, language, font, large files); automatic reload
  is in the Settings menu only. **Indentation and line endings** have a window of their own like Preferences (user's request;
  they were a submenu, which mixed settings with the commands converting the text), with a sample drawn by the editor
  itself. The status bar's menu stays as the quick way to the same settings. Nothing in the window changes a file: the
  line endings there (the system's by default) are for new documents and files without any line end; converting stays an
  explicit command in Edit (principle 1). Mac (CR) is not offered for new documents: nothing current uses it. Every window and dialog uses the app's grey background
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
  Swapping takes each pane's caret, selection and scrolling with its document (the selection made in the pane was lost).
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
  next nonblank source line. Markdown and HTML can end at different source lines on screen because they wrap and lay
  out content differently. There is no document-wide HTML height estimate or conversion between scrollbar ranges.
- **Within a block the preview moves in proportion** (user's report: a Mermaid diagram taller than the window could
  not be seen below its first screen). The editor's position is a line and how far into it the view starts; a
  position between the start of a block and the start of the next one (or the end of what is mounted, or of the
  source) is the same fraction of the way between the two blocks' tops. Before, the preview stood at the top of the
  block until the next block and then jumped past it.
- **Room below the text for the rest of the page** (`TailTextEditor.Tail`, user's proposal, of three considered): when
  the editor is at its end and the page goes on below the preview's view, the editor's scrolling range grows by
  exactly the hidden part, so it scrolls on (the text moves up into empty space) and the preview follows pixel for
  pixel to the page's end; a file shorter than the editor's view gets a scrollbar only for that. The room is the
  page's overflow with the preview at the place of the text's end (`HtmlPreview.OverflowAt`), wherever the editor is,
  and it is taken again when the editor's size changes: measured only at the end, it stayed that of the old size after
  a window was enlarged, and the scrollbar changed its length as soon as the user began to move it (user's report).
  When that part of a long page (in sections) is not mounted, it is measured at the end and kept elsewhere. It is 0
  without the preview or for another document. Rejected: AvaloniaEdit's `AllowScrollBelowDocument` while the preview is shown (a whole view of
  empty space whether needed or not, and no end for a block taller than the view at the last line); a scrollbar of
  the preview's own (a second scroll position, and the height of the whole page is not known while it is mounted in
  sections).

---

**The side panel collapses to a strip at the left edge** («, », Ctrl+Shift+B), and stays so after a restart.
**Why:** to show something on one's screen without the names of one's files.

**Search matches are marked inside grid cells** too (a grid row is one element, which the editor's own marking cannot
take apart). A CSV file's delimiters are found but not shown: they are the grid's borders. The matches of a row are
placed all at once, in the cells they overlap only (`GridTextSelection.SourceRects` takes a line's ranges). **Why:**
each match mapped every cell of its row: in a table of 3 000 columns a frame took seconds while a search was marked.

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
- Files load and decode in the background (`FileReading`), with the model of a Markdown or CSV file: a table of 40 000 rows held
  the window for 0.8 s.
- **The first file is read ahead** (`Warmup.PrepareFile`): the launched file, or the last session's active one, with the rules of its
  language, from the start of the program, beside the window being made. Read when the window was open, it waited for the picture of
  the empty window; now the first picture has the text (1.06 s to 0.82 s from the start of the process to the text of a C# file).
- **An edit costs what it changes, not what the file holds** (user's request of 2026-12-30: a light program; all measured with the real
  window and Skia, from a key to the end of the layout):
  - **Markdown** is read again from the blank line before the change to the first blank line after it where no block is open
    (`MarkdownDocument.Reparse`), and only the lines that look different are laid out again (`RedrawChanged`). A key in this
    document took 27 ms, now 9; in one ten times longer 45, now 10. The result must be the same as reading all of it: `ReparseTests` compares
    them after random changes, `EditingCostTests` compares what is shown with a full redraw.
  - **CSV**: only the changed rows are read again (`CsvDocument.Reparse`), and the paddings of a row are made when it is shown. A change of
    the number of fields, of the header or of a column's alignment still reads the whole file.
  - **A file shown again is not read again**: the models of the last four documents are kept (`ModelMemory`), the measured columns of tables
    with their tables (`TableTexts`), and the colours of the lines that were in view (`SyntaxColouring.Place`). **Why four:** a model takes
    several times the memory of its text.
  - **Colouring**: what the tokenizer's thread finds out about lines out of view does not reach the window's thread, which waited for its locks.
- **Text drawn many times is laid out once** (`ShapedLine`). A kept `FormattedText` keeps nothing: Avalonia lays it out again at each
  drawing and each question about its size. The line numbers alone took 7 ms of each frame, the rows of a table most of it.
- **The daily build** (`build-and-run.bat`) is a release build compiled ahead of time, in `bin/daily`: it starts in 1.2 s, a Debug build in
  2.2 s, for 2 s more of building after a change.
- **Rejected:** `TieredPGO=0`, other tiering settings (no difference at start); making the slanted emoji fonts after the window has opened
  (60 ms less, but the program ended in SkiaSharp once in 18 starts, probably as the render thread was using the same font).
- **The first picture of a view is the finished one** (user's report: a file without colours for a moment, "something disappears before
  something else comes, and for a second I wonder what happened"). What takes no more than a moment is waited for, with the old view in
  place; no empty or partial view is put in between:
  - **Colours** (`SyntaxColouring`): the lines in view are tokenized before they are drawn, for at most 200 ms; then they are shown plain
    and coloured later. TextMate itself did it after the first picture, in slices of 5 ms with a new layout of the view after each: a C#
    file of 1400 lines kept the window busy for 0.6 s after it was shown, its comparison for 1.9 s. Lines are drawn again only when their
    tokens differ. A document shown again in the middle starts from the remembered state of the tokenizer, and a comparison from
    the state of the editor's document before the first change (the text above is the same on both sides).
  - **Grammars** are common to all editors (`Grammars`; each side of each comparison read and prepared its own), used by one thread at a time
    (they prepare their rules and write into the states as they go), and prepared beside the window's thread while a file is read. Markdown,
    needed only for comparisons, is prepared a second after a file is opened: with the languages of its code blocks it held the window
    for over a second at the first comparison.
  - **Places**: scrolling to the remembered line and to a comparison's first change happens before the first picture, not after it.
  - **Lists** (history, Contents) keep the old entries until the new ones are read; the blame of another file is taken away at once, as it
    would stand beside the wrong lines.
  - **Nothing known is made again** (user's report): a file chosen in the Git tab keeps the comparison already on screen when it is the same one
    (with HEAD and with the index are the same while nothing of the file is staged; git is still asked beside it). Contents are
    remembered with the text's version (`KnownOutline`) and read in the background when typing pauses. **Rejected:** reading Contents
    by increments: a C# file of 1100 lines takes 4 ms, one of 1 MB 30 to 300 ms by language, beside the window's thread.
  - **A deleted file is shown as deleted at once** in the Git tab, before the Recycle Bin (beside the window's thread) and git have done their
    part; git's answer replaces it, and brings the file back when the deletion failed.
  - **After 300 ms** (`BusyAfter`) the status bar says "Loading…" and the pointer shows it. No progress bars: they are not usual in
    text editors for opening a file or a comparison, and a sign for something shorter would itself be a blink.
- `LineHeightPrimer` measures lines of non-default height (grid rows, images, styled lines) in small background
  steps so the scrollbar is right from the start and the caret does not outrun the thumb. The first visible line is
  kept in place while heights above it change. Each step ends by letting the text view drop the lines built only to be
  measured (it searches all built lines for every one: a CSV table of 12,000 rows took minutes), and no step runs
  while a scrollbar thumb is held.
- **A dragged scrollbar thumb is placed from the pointer's position** (`ScrollThumbDrag`), not by adding up
  movements as Avalonia does: with slow frames the thumb drifted away from the pointer.

---

**The Windows installer never asks for a restart.** Explorer keeps the Git menu extension (`EelDitorGitMenu.dll`)
loaded, so replacing the file waited for a restart (`restartreplace`), and in an installation without administrator
rights it failed. Each build of the extension is installed under a name with a part of its hash, beside the one in use,
and the registry names the new one; older ones are deleted as soon as they are free (at the next installation).
Uninstalling moves one still loaded to the temporary folder. **Rejected:** restarting Explorer (it closes the user's
windows). Checked with test installers of the old and the new script while another process had the file loaded.

**macOS package** (`build-macos.ps1`): an `.app` in a `.tar.gz`, built on Windows. **Why this form:** a `.dmg`, a
Developer ID signature and notarization need a Mac and an Apple account. Untested on a Mac so far.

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
| The text area's template binds its watermark to the whole `Document.Text`: each key put all of the text together (18 MB in a log of 9 MB) | Our template of `TextArea` in `Styles.axaml`, without the watermark |
| `LineNumberMargin` lays out each number twice at each drawing | `LineNumbers` takes its place in every editor |
| TextMate's `TextEditorModel` tokenizes the lines in view again at each step of scrolling | `SyntaxColouring.LeaveScrollingAlone` takes its handler off by reflection; check it when AvaloniaEdit is updated |
| Avalonia slants a font by itself from a copy of its file; doing it after the window had opened ended the program in `SkiaSharp.SKStream.Read` once in 18 starts | `SymbolText.WarmUp` makes them before the first picture |
| Table rows are repainted often (scrolling, caret, height primer) | `TableRowRun` shapes its text once and keeps it until the row is rebuilt |
| `Application.FindResource` cannot see theme dictionaries | `Themed` binds code-built controls to theme resources |
| When the text gets shorter (a wider window: table rows wrap less), the ScrollViewer moves its offset back to the end but the TextView keeps the old one, showing up to a whole empty screen past the last line; setting the ScrollViewer then does nothing | `EditorScroll.KeepOnText` sets the TextView's own offset (`ILogicalScrollable`) after layout |
| Avalonia makes an emoji font (Segoe UI Emoji) bold by itself and draws it white; and asked for normal weight it takes the nearest glyph typeface it already has, so when the first emoji of the session was bold (a bold line in raw mode, from the TextMate theme), every emoji was white until a restart (verified, Avalonia 11.3; reproduced in the app) | `SymbolText.WarmUp` loads the normal faces of the symbol fonts at start; symbols and emoji are never bold: `SymbolWeight` (the editor's last line transformer, every mode), the Markdown colorizer, grid rows, the preview |
| For a character the text font lacks Avalonia takes the first font already loaded that has it: once ␍ was drawn (Segoe UI Symbol), every ✔ ✅ was black and its line taller | `SymbolText.Fonts`: the emoji font, then Segoe UI Symbol, as fallbacks for symbols |
| While another document is shown, AvaloniaEdit moves the caret before it clears the old selection; a handler reading the selection then used the old document's offsets, threw, and left the switch half done (Ctrl+N with text selected: the old selection drawn over the new document failed every frame, the window stood still) | the status bar skips a selection beyond the document, and caret/selection handlers never throw into AvaloniaEdit (`Safely`, errors go to the log) |
| A Tab-once container (the sidebar's tabs) and a focus scope remember their last focused element in attached properties, also a row of a file that has been closed: through the row's DataContext the whole closed document stayed in memory (found with a heap dump: 120 MB for a 30 MB file) | `ForgetRemovedFocus` clears a remembered element that is no longer in the window; closing a document over 4 M characters runs one compacting collection, so the memory goes back at once |
| On a grid row, `GridTextSelection`'s press handler runs before `MarkdownView`'s and marks the press handled | it leaves a Ctrl+click on a link alone, so the link opens |
| The scrolling range of a `TextView` cannot be set: it is its private extent, to which it also cuts the offset in `ArrangeOverride` and `MakeVisible` | `TailTextEditor`'s text view implements `IScrollable.Extent` again (the other members map to the inherited explicit ones) and puts the room into the private extent, by reflection, only during those two calls; its measure compares the extent with what it computes itself |
| TextMate makes a new document's model with the grammar it has and keeps its tokens when the grammar is then set to none | the grammar is set to none before the editor (and the secondary pane) takes another document |
| A typed `FuncDataTemplate<T>` is built for no item (null) too: a virtualized list gives a container it takes back while it scrolls no item. The search results' template then threw during layout, and since an exception on the UI thread is only logged (so one bug does not take the editor down), the frame left half done drew the window as garbage (text over text) until the app went down | every item template takes null (`FuncDataTemplate<T?>`, an empty control or null) |
| On macOS and Linux .NET makes a named pipe a Unix socket at `$TMPDIR/CoreFxPipe_<name>`, at most 104 bytes on macOS (108 on Linux); macOS's TMPDIR alone has about 49. The single-instance pipe's name had the whole user name in it, and the constructor's exception on the listening thread took the program down as it opened (reported by a macOS user) | the name is a fixed 29 characters (a hash of the user and the settings folder, and the build); a pipe the system refuses is logged, and the window works on without taking files from later starts |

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
| ZenUML diagrams (`zenuml`) | deferred | a plugin of Mermaid's, not part of it; every other Mermaid type is drawn |
| Mermaid's `layout: elk` / `layout: grid` placement and `look: handDrawn` | deferred | read and ignored: our own layered layout draws every graph |
| Copying and deleting files between two compared folders | deferred | browsing only in the first version (user's decision), § 8b |
| Comparing three folders or files at once | not done | not requested |
| Half a view of space below the last line | withdrawn | the scrollbar moved while a short document did not; the last line stops at the bottom, as in Notepad++ |

---

## 14. Quality and testing

- xUnit for Core and Markdown; Avalonia headless tests for the App (`[AvaloniaFact]`), driving real key and mouse
  input where behaviour depends on it.
- Every reported bug gets a regression test that fails without the fix.
- Table and inline-style edits have randomized tests ("never breaks the table").
- `StagingScenarioTests.RandomSteps…` (enabled with `EELDITOR_EXPLORE=1`; `EELDITOR_EXPLORE_SEED`, `EELDITOR_EXPLORE_COUNT` steps)
  mixes steps in the Git tab with commands of a console on the same files, and compares the lists with git after each.
- `RandomEditingExplorer` (enabled with `EELDITOR_EXPLORE=1`) types random keys into Markdown documents and reports
  states where visible markers or broken tables appear.
- Tests must not touch the user's settings: `SettingsStore.UseDirectory(TestDirs.New())`.
- Unexpected exceptions that did not stop the program go to `%APPDATA%/Eel-ditor/errors.log`, **and a dialog shows them, with details to copy
  and send to the developer** (user's decision, over a message in the status bar), and the address of the issues on GitHub: version, system, the last command, the stack; the home
  folder is written `~`. **Why:** a paste that failed did nothing and said nothing. Nothing is sent by the program itself. The same error
  is shown at most three times and not within 5 s of closing the dialog (an error in drawing comes with every frame), then in the status bar only.
- An operation is started with `SomethingAsync().Watch()`, never `_ = SomethingAsync()`, which keeps its error to itself.
