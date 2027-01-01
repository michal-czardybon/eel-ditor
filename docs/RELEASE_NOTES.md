# Release notes

## 1.6.3

- **NEW:** Compare → **Compare folders…**: two folders with their subfolders, in a window of their own. A tree shows which files differ, are on one side only or are identical; the chosen file is compared beside it, and F7 goes on to the next file. Files ignored by git and binary files can be skipped. The dialog shows which folder is newer and can swap the two.
- **NEW:** Compare → **Compare files…**: any two files, both editable. Binary files are compared too: identical, or from which byte they differ.
- **NEW:** In Windows Explorer, select two folders or two files and choose "Compare in Eel-ditor"; for one folder, "Compare in Eel-ditor with…". On the command line: `--compare`.
- **NEW:** Compare → **Ignore spaces and tabs**.
- **CHANGED:** In "Diff vs another file…" the other file can be edited and saved too; it was read-only.
- **FIXED:** Ctrl+S in a comparison of two files saved the file on the right also when the left one was being edited.
- **FIXED:** A new or a deleted file with blank lines counted as two changes in a comparison.

## 1.6.2

- **NEW:** Ctrl+Shift+F in the window of a solution can search the entire solution or the current project.
- **NEW:** The tree of a solution, folder or repository follows the files on the disk: new, renamed and deleted ones are seen when you come back to the window. It was read only at the start.
- **NEW:** The status bar of a CSV file shows its number of columns and rows.
- **CHANGED:** In a solution, a file from outside its project stands where Visual Studio shows it, with an arrow; there are no more folders named "..\\..".
- **CHANGED:** Ctrl+B (Ctrl+I…) with nothing to style, then text, then Ctrl+B again works as in a word processor: the style goes on over spaces until it is switched off.
- **IMPROVED:** The program starts faster, and the first file is there with the window, no longer a moment after it.
- **IMPROVED:** Typing in long Markdown documents and in big files takes much less work: only what the change concerns is read and drawn again.
- **IMPROVED:** Going back to a file that is already open shows it at once, large tables too.
- **IMPROVED:** Large Markdown tables and CSV files open faster, and the window stands still much shorter while they do.
- **IMPROVED:** Scrolling is lighter, by the wheel, the scrollbar and the arrows.
- **FIXED:** Files missing from the tree of a solution: those in folders named "packages" or "bin" below the project's own, in projects the solution does not have, from shared projects and Directory.Build.props, and those named with properties such as $(SolutionDir). C++ projects are shown by their filters.
- **FIXED:** A file that another program is writing (a log) or holds for a moment (a virus scanner) could not be opened.
- **FIXED:** The status bar said "Markdown: formatted" for a CSV file. It says "CSV: table" or "CSV: plain text" now.
- **FIXED:** Tab in the find bar went from "Find" to "Replace all" instead of to the text to replace with.
- **FIXED:** The first data row of a CSV file could not be deleted, and "Move line down" on the last row left an empty row in the table.
- **FIXED:** After "Show all characters" was used once, emoji and symbols (✔ ✅) were black instead of coloured until the program was started again.
- **FIXED:** After staging one change of a file, the next one was sometimes not chosen, and the button to stage it was off.

## 1.6.1

- **NEW:** The interface in Neolatino, the common language of the Romance family (Settings → Preferences).
- **NEW:** The interface in Folkspraak, a common language of the Germanic family.
- **CHANGED:** The eel on the button of Eel mode has the longer part with the head and the shorter tail, as on the program's icon.

## 1.6.0

- **NEW:** The font size of the history of a file: Ctrl+wheel, Ctrl+plus/minus/0 while the keyboard is in it, or A− and A+. It is common to the history and the Git log.
- **NEW:** Both font sizes, of the text and of the Git/SVN log, are in Preferences.
- **NEW:** Settings → **Indentation and line endings…**: the Tab key, the width of a tab and the line endings of new documents in one window, with a sample that follows the choices. The line endings of new documents could not be chosen before.
- **NEW:** Ctrl+E exports to PDF.
- **NEW:** "Show changes" above an old version of a file: what its commit changed in it.
- **CHANGED:** Converting indentation to tabs or spaces takes the whole document when nothing is selected; it was only the line with the cursor. How many spaces make a tab is now found in the file, whatever the width of a tab is set to, and asked for when the file is indented unevenly.
- **CHANGED:** The git and SVN commands of the File menu are a section of their own.
- **CHANGED:** The button "File history" stays pressed while the history is shown, and turns it off too; so do its menu command and shortcut.
- **CHANGED:** The command that a double click runs is bold in context menus.
- **CHANGED:** "Compare with working copy" is now "Compare working copy", as it shows what the working copy changed since that version. "File log…" in the history of a file is now "Full log…".
- **CHANGED:** The eel on the button of Eel mode keeps its thickness longer and narrows only at the end of its tail, as on the program's icon.
- **FIXED:** Files, and comparisons above all, were shown without syntax colours for a moment. The lines in view are now coloured before they are shown, and comparisons open faster.
- **FIXED:** A click in the Git tab on the file whose comparison was already on screen made the same comparison again.
- **FIXED:** A file deleted in the Git tab stayed in the list until the Recycle Bin and git were done, and the window stood still meanwhile.
- **FIXED:** The Contents of a file that has not changed is not read again each time the file is shown.
- **FIXED:** Views that were seen for a moment on the way to another: the start of a file before the place you left it at, the first lines of a comparison before its first change, the file before its comparison, an empty history or Contents, the blame of the file shown before. When reading takes longer, the status bar says so.
- **FIXED:** The comment commands use the signs of the language chosen in "Display as"; they knew only the file's extension. JSON files get `//`, not `#`.
- **FIXED:** Removing spaces at line ends took very long in files of many thousand such lines.
- **FIXED:** Marks of spaces and tabs were missing in the lower half of the window and everywhere further down a file.
- **FIXED:** Enter in a document of one line inserted the system's line ending, also when another one was chosen in the status bar.
- **FIXED:** The commands of a file's history looked ready to use before any commit was chosen, and did nothing.

## 1.5.0

- **NEW:** Subversion (SVN) in the same tab as git, now named **Git/SVN**: changed and new files in one list, where ticked files go into the commit; update, history, blame, comparison with BASE, conflicts, and **Checkout from SVN** in the File menu. Needs the `svn` program (in TortoiseSVN's installer: "command line client tools"). Switch, merge and branches open TortoiseSVN's windows when it is installed.
- **NEW:** The **Contents** tab also lists the types and functions of C, C++, C#, Java, JavaScript, TypeScript, Python and Rust files, the tables, views and procedures an SQL script creates, and the elements of HTML and XML files (4 levels).
- **NEW:** The unstaged files in the Git tab can be narrowed to the changed or the new ones, with the number of each. "Stage all" then takes only the files listed.
- **NEW:** The log of one file or folder, and Blame, in the menus of the files and folders in the Git tab and in Open files.
- **NEW:** An unexpected error shows a window with details to copy and the address on GitHub to report it. Many such errors were silent: the command just did nothing.
- **NEW:** The size of each open file, and the lines added and removed in each file of the Git/SVN tab. Each can be turned off in the View menu.
- **CHANGED:** The branch and the number of changed files are in the tooltip of a folder in Open files, not beside its name.
- **CHANGED:** Document tabs stay in their places, as in a browser: drag one with the mouse to move it. A new tab is the last, one opened from a link stands next to the document with the link. When they do not all fit, the arrows at the end of the row or the mouse wheel scroll them, and the last one in sight is cut off where the room ends. Back and Forward follow the order in which you viewed the documents, whatever the order of the tabs.
- **CHANGED:** A line between the two rows of options in the Git/SVN tab: how the files are listed, and which.
- **CHANGED:** The menu and the tooltip of "Show all characters" name Ctrl+Shift+CapsLock; Ctrl+Shift+8 works too.
- **CHANGED:** Line endings in the Edit menu and the status bar are named "Windows (CR LF)", "Unix (LF)", "Mac (CR)", with the document's own marked. Choosing another still converts the whole document.
- **CHANGED:** The badge of a folder's or solution's window also says whether it is in a git or an SVN repository, e.g. "Folder mode (SVN)".
- **CHANGED:** Closing the document shown goes to the tab on its left (from the first tab: on its right). It was the document used last, which could be anywhere among the tabs.
- **CHANGED:** Document tabs: a line separates the tabs from the document below; only the current tab is joined to it.
- **CHANGED:** "Clone repository" and "Create git repository" stand out in the list of repositories.
- **CHANGED:** An old version of a file opens as a read-only view named after the file and the commit, not as a new unsaved document in Open files. It goes away when another file is shown.
- **CHANGED:** The history of a file has the same table as the Git log: a header, lines added and removed, branches and tags, and the same commands, also in a context menu. "File log…" opens the log at the chosen commit. The SVN log looks the same too.
- **CHANGED:** The word diff's toolbar icon shows a removed and an added word and is amber, so it differs from the icons of the two comparisons.
- **FIXED:** A table from Word with a bold first row and an empty cell in it (such as the corner) could not be pasted: nothing happened.
- **FIXED:** Pasting a table with merged cells moved the cells after them to the wrong columns.
- **FIXED:** A cell with several lines, copied from Excel or Word, was split into several rows when pasted into a CSV file.
- **FIXED:** A link pasted from Word whose address has brackets was not a link.
- **FIXED:** Code and quotes inside a table cell or a list item pasted from Word showed their Markdown signs.
- **FIXED:** A right click on a file in the Git tab while the window did not have the focus showed the menu and closed it at once.
- **FIXED:** The file history at the bottom stayed the history of the first file when another one was shown. It now follows the file.
- **FIXED:** Bold, headings and moving table rows changed the text in the read-only Cyrillic view.
- **FIXED:** The toolbar said only "Line breaks:" in every window; the label is again "Line breaks at edit:" and gets shorter only where the toolbar has no room.

## 1.4.0

- **CHANGED:** Document tabs: every open file has its tab, and the tabs come back in the same order after a restart. Closing the last tab closes the last open file; before, a file without a tab could take its place.
- **NEW:** Stage a part of a file: click the file in the Git tab and press **Stage change** above the comparison (Ctrl+Shift+Enter). Select lines to stage only them; in the word view a single change of a paragraph can be staged. In the staged list the same button unstages. A file staged in part is marked "in part".
- **NEW:** **Clone repository** in the File menu and at the end of the list of repositories in the Git tab, with a choice of the branch, the new directory's name and whether to download the submodules (on by default).
- **NEW:** Rebase the current branch onto another one, and rename a branch ("…" menu in the Git tab).
- **NEW:** The first Push of a branch lets you choose among several remotes, and recognizes a branch of the same name that is already on the server.
- **NEW:** Push a tag: when it is created, or later from the menu of its commit in the repository log.
- **NEW:** A cherry-pick or revert that stops at a conflict can be continued, skipped or aborted in the Git tab.
- **NEW:** **Create git repository** in the File menu and in the list of repositories. The first Push asks for the server's address; the addresses can be changed in "…" → Remotes.
- **NEW:** The window of a folder shows the folder's git repository in the Git tab before any file is open.
- **FIXED:** A comparison whose first change was on the first line opened at the second change; the word view always did.

## 1.3.1

- **FIXED:** Installing a new version on Windows asked for a restart of the computer, because Explorer keeps the "Git" command of its folder menu loaded. The new version of that command is now installed beside the one in use, and uninstalling needs no restart either.

## 1.3.0

- **FIXED:** AltGr pressed and released without a letter (easy in fast typing of ą, ę, ł) moved you to the File menu: the cursor vanished and the next keys were lost. AltGr no longer opens the menu; the left Alt still does.
- **FIXED:** After switching to another program and back with Alt+Tab (to copy something, for example), the menu bar took the keyboard: the arrow keys went into the menu instead of moving the cursor in the text.
- **NEW:** Typing in a selected table cell can replace its text, as in a spreadsheet: turn it on in the settings (it is off by default; suggested by a macOS user).
- **FIXED:** On macOS the program's menu is named "Eel-ditor", not "Avalonia Application", and has About and Settings of Eel-ditor instead of "About Avalonia" (thanks to marekasf).
- **FIXED:** On macOS Cmd+F (and other shortcuts) did nothing until the menu with the command had been opened, so the text typed next went into the document. In the find box and other text boxes, Cmd+X, Cmd+C, Cmd+V and Cmd+Z act on the box, not on the document.
- **CHANGED:** The match you are at stands out: it has an amber box, the other matches stay blue.
- **NEW:** An arrow beside Back and Forward lists the ten documents shown last; while search results are open, the document you started the search in comes first.
- **CHANGED:** The search results use the editor's font and size (Ctrl+wheel over either changes both), and the default size is 14 instead of 13; a size already saved in your settings stays.
- **CHANGED:** Escape in the search results (or a file's history) closes the panel and goes back to the text; **Clear all** removes the results of all searches at once.
- **CHANGED:** "Find and replace in files": where to look comes first, the choices are radio buttons, the options fit in two rows, and the outcome has its own box under the buttons.
- **CHANGED:** "Look in: Selection" in the find bar is off when nothing is selected.
- **FIXED:** The arrows and the ✕ in the document's header stand in one line and have one size, and so does the fold arrow of the find bar, folded or not.
- **FIXED:** When the text typed in the find bar is not found, the match of the text typed before no longer stays marked.
- **FIXED:** Typing ą in the find bar (AltGr+A) ran Replace all, and ć, ę, ź switched its options instead of being typed. Alt+A in the bar opened with Ctrl+F deleted every match: now it shows the replacement field first.
- **FIXED:** AltGr with a key that types nothing (Backspace or an arrow pressed right after ą) ran Ctrl+Alt shortcuts: in a table it deleted the row or added a column.
- **NEW:** The Alt shortcuts of the find bar work in "Find and replace in files" too: Alt+A replaces all, Alt+Enter finds all, Alt+C, W, E and X switch the options.
- **NEW:** Underlined letters in the menus and dialogs: hold Alt to see them, Alt+letter opens a menu or presses a button, and in an open menu the letter alone runs the command. In "Find and replace in files" they are the same in every language (Alt+A Replace all, Alt+F Find all, Alt+N what to find…); the tooltips name them.
- **CHANGED:** "Find and replace in files" has the folder as the first place to look, the current document as the last.
- **FIXED:** "Find all" in the current or all open documents did not say in the "Find and replace in files" window how much it found.
- **FIXED:** Names of recent files in the menu lost their underscore (my_file.txt was shown as myfile.txt).
- **NEW:** **Find a command** (Ctrl+Space; Cmd+Shift+P on macOS): type a part of a command's name and press Enter. **Clear formatting** is now Ctrl+Shift+Space.
- **NEW:** The **Contents** tab of the side panel lists the headings of a Markdown document; a click goes to the heading.
- **NEW:** Tabs of the documents shown lately, above the text: turn them on in the settings (off by default). The newest is always last; a click on a tab is the same as pressing Back or Forward several times. Close a file with the ✕ on its tab, a middle click, or the tab's context menu. The button in the document's header shows and hides the tabs.
- **NEW:** A toolbar button changes the direction of the split (side by side or one above the other) when the secondary pane or the HTML preview is open.
- **CHANGED:** Going back to an open document is immediate: its line heights are remembered, so the scrollbar no longer moves while they are measured again.
- **CHANGED:** Back and Forward keep each document once, and opening another file no longer clears Forward.
- **NEW:** File → **Open folder…** shows a folder's tree in a window of its own; a file opens when you click it. This window remembers nothing: it starts empty and asks about unsaved text when closed.
- **CHANGED:** A folder dropped on the window, or given on the command line, opens in a window of its own; its files are no longer all opened in the main window.
- **CHANGED:** "Git" in Explorer's menu of a folder (`--git=`) always opens a window of its own.
- **NEW:** Windows beside the main one are easy to tell: the title names their folder or solution, and a coloured label by the window's buttons says "Folder mode", "Git mode" or "Solution mode".
- **NEW:** A welcome screen with a short introduction, shown once; later in Help → **Quick introduction**.
- **CHANGED:** Ctrl+P prints. "Go to open file" is Ctrl+Shift+O.
- **CHANGED:** In a narrow window "Line breaks at edit" becomes a small button with a menu, so the table's buttons fit in half a screen.
- **CHANGED:** The name of the selected file and the icons of options that are on are easier to read, most of all in the light theme.
- **NEW:** The **Navigate** menu: back and forward, open file, next and previous document, go to line, bookmarks (they were in View and Search).
- **FIXED:** Ctrl+Shift+8 (show all characters) did not work; the program listened to Ctrl+Shift+CapsLock, which works too.
- **FIXED:** The list of shortcuts (F1) showed Back, Forward, Alt+Q and the keys for merge conflicts under Help.
- **CHANGED:** Toolbar buttons that cannot be used have no grey box.
- **CHANGED:** In the View menu, "Open files list" is now **Side panel** (that is what it hides) and "Files list" is **Open files**.
- **NEW:** Up and Down in the find bar bring back what you searched for (or replaced with) before.
- **NEW:** Replace all in files and in all open documents first shows every match with what it becomes; uncheck those (or whole files) you want to keep.
- **NEW:** The find bar says when the search went past the end and on from the beginning (or the other way).
- **NEW:** Find in files can search binary files (**Search binary files**); a result selects its bytes in the hex view.
- **CHANGED:** Confidential documents are left out when many files are searched, unless you check **Search confidential documents**.
- **CHANGED:** A search of many files stops at 10 000 matches and says so.
- **CHANGED:** Search results lead to their text after you edit the file, not to its old line.
- **CHANGED:** Ctrl+F with text selected while "Regular expression" is on searches for that text as it is; "Find in files" opened from the find bar takes its options too; Ctrl+Shift+H starts in the "Replace with" field.
- **FIXED:** Replace all changed the whole document instead of the selection when replace was opened (Ctrl+H) from the find bar after going to a match in the selection.
- **FIXED:** Replace all from the "Find and replace in files" window changed a document shown in Cyrillic, which is read-only.
- **FIXED:** After Replace all the cursor stays at its text.
- **FIXED:** The find bar: the number of matches follows the text as you edit it; typing searches from where you put the cursor; F3 after Ctrl+F3 goes on with the same word; Ctrl+H at a match keeps the regular expression that found it; matches of `^` and `$`, and of `\n` in files with Windows line endings, can be replaced one by one.
- **FIXED:** A regular expression that takes too long no longer freezes the window again and again, and in a folder it no longer ends the search of the other files.
- **FIXED:** Find in files finds text in files another program is writing (logs) and in files shown as bytes; `*.*` among several filters means all files; excluded names can be separated by commas, as the filters can. It says how many files were skipped.
- **FIXED:** Replace in files says when the folder does not exist, and Stop stops it while it looks for matches.
- **FIXED:** Search results in new, unsaved documents are listed under each document's name (they were all under "EelDitor.App.Documents.EditorDocument").

## 1.2.0

- **FIXED:** Large CSV files open faster (a file of 200 000 rows by about a third) and take less memory.
- **NEW:** On macOS the shortcuts use Cmd instead of Ctrl (words: Option), the menu is in the bar at the top of the screen, and files opened from Finder (Open With, a double click, a drop on the Dock icon) open in Eel-ditor.
- **CHANGED:** On macOS and Linux a deleted file goes to the Trash, as on Windows to the Recycle Bin (it was deleted for good). Marking a document confidential there says that its backups are not encrypted (only on Windows).
- **FIXED:** On macOS the app went down as it opened when the user name was long (reported by a macOS user).
- **FIXED:** On macOS Option with a letter (ż, ć in the Polish layout) ran a shortcut instead of typing the letter.
- **FIXED:** While a table cell is edited, Cut works from the menu and the toolbar, Undo and Redo act on the cell and keep it open (Undo closed the cell and undid the whole edit), and scrolling no longer ends the edit (typing brings the cell back into view); opening the special characters keeps the cell open and types into it.
- **FIXED:** Shortcuts such as Ctrl+D, Ctrl+L or Alt+Up pressed in the find box (or another text box) changed the document behind it, and the line commands (duplicate, delete, move lines, comment, upper/lower case) changed a read-only document.
- **FIXED:** Building on macOS or Linux left out the translations and the syntax colours; running from source works with a newer .NET than 10.
- **FIXED:** Saving again while a large file was still being written (Ctrl+S pressed twice) could ask whether to overwrite a change "made by another program", or fail to save; the second save now waits for the first.
- **FIXED:** "Match whole word only" never found a text ending (or starting) with punctuation next to a word: "inc=" in "inc=5", "(b)" in "a(b)c".
- **FIXED:** In a very wide table (thousands of columns) shown as a grid, each redraw took seconds while a search was marked.
- **FIXED:** Going through the results of Find all or Find in files (F4, or scrolling the list) with thousands of hits could break the drawing of the whole window (text over text in the editor and in the results), and the app could then go down.
- **FIXED:** The HTML preview of a diagram (or picture) taller than the window could not be scrolled to its end. The preview now moves through a tall block as the editor moves through its source lines, and when the editor reaches its end it can scroll on (exactly as far as the rest of the page needs) until the end of the page is in view, also in a short file, and that range follows the window's size at once.
- **NEW:** Files opened from the Git tab (to see their changes, or with **Preview file**) are only for a look: they are not added to Open files and close when you show another file. Edit one, or choose **Open file** in its menu, to keep it.
- **NEW:** The Git tab lists the changed files by folder (a tree; a click on a folder folds it), by name or by date, and looks as the Open files tab does.
- **CHANGED:** The folders of the Open files and Git trees fold with the same arrow.
- **NEW:** A right click on a folder in the Git tab stages (or unstages) the whole folder; it opened an empty menu, seen as a thin black line.
- **NEW:** The two lists of the Git tab share their height by a splitter between them, which is remembered.
- **CHANGED:** The side panel's tabs look like tabs (the chosen one joined to the panel below it), and the ways of listing files are radio buttons (one chosen at a time) in the first row of the Open files and Git tabs, no longer buttons.
- **FIXED:** Files with very long lines froze the window, from seconds to minutes: comparing a one-line JSON file of a few megabytes, opening a line of 600 000 letters with word wrap, typing in a line of a million characters. Only the first 10 000 characters of a line are drawn now, followed by a mark that says how many more there are (the text stays whole: it is copied, searched and saved as it is). A line over 3 000 characters is not coloured, and a file with a line over 10 000 characters is shown without syntax colouring (Display as turns it on).
- **FIXED:** More files that froze the window, found by a new test that opens hostile files: a Markdown line of emphasis markers that close nothing (seconds per key press), a long link or paragraph in the HTML preview (minutes; it shows the first 10 000 characters too, and at most 200 columns of a table), a CSV file of 50 000 columns (minutes to open). A CSV file with a row of more than 1 000 fields is now shown as text, and the info bar says why.
- **FIXED:** A right click on a file in the Git tab showed its changes, and its menu closed at once.
- **FIXED:** After a Python file, words such as "for" and "and" in a Markdown file were coloured as Python keywords.

## 1.1.2

- **NEW:** A first package for macOS (Apple silicon and Intel), not yet tested on a Mac and not signed: macOS asks you to allow it the first time (see `README.txt` in the package).
- **NEW:** The side panel (open files, Git, map) collapses to a strip at the left edge with the « button, to show your screen without your file names; » brings it back.
- **CHANGED:** CSV files: words of up to 15 characters (was 12) are kept whole, and lines in a cell break after a comma or semicolon rather than inside a word.
- **FIXED:** Search matches were not marked in tables drawn as grids.

## 1.1.1

- **FIXED:** Scrolling a large CSV table is much faster, and the scrollbar reaches its real length in seconds instead of minutes.
- **FIXED:** A dragged scrollbar thumb stays under the mouse pointer.
- **FIXED:** The scrollbar of the open files no longer grows over their close buttons.

## 1.1.0

- **NEW:** Mermaid diagrams render in the HTML preview and in HTML and PDF exports. Eel-ditor draws them locally without scripts and keeps the source editable. Flowcharts, sequence diagrams, mind maps, timelines, kanban boards and the other supported types are shown in [the Mermaid examples](mermaid-examples.md). Diagrams follow the dark theme, and unsupported statements are listed underneath with their line numbers. ZenUML blocks display as code.
- **NEW:** Mermaid Gantt charts support sections, milestones, task states (`done`, `active`, `crit`), dependencies (`after` and `until`), excluded dates and weekends, and a line for today's date.
- **NEW:** Use Eel-ditor as Git's commit message editor with `--wait`. It opens the file in a dedicated window, prompts about unsaved changes and returns control to Git when the window closes. Your normal editor session keeps its open files. Run `git config --global core.editor "'C:/Program Files/Eel-ditor/EelDitor.exe' --wait"` with the path to your copy of Eel-ditor.
- **FIXED:** A folder given on the command line (`EelDitor.exe C:\projekt`) was reported as a file that was not found; it opens its files now, as a folder dropped on the window does.
- **NEW:** Links to headings work: a table of contents (`[Install](#install)`) moves the caret to its heading, in the file or in a linked one (`notes.md#install`), and exported pages give headings the same anchors as GitHub (`zażółć-gęślą`, `-1` for a repeated one). An anchor without a heading is said in the status bar.
- **FIXED:** Text pasted from a web page got a backslash before every underscore (`load\_from\_sqlite`); an underscore inside a word is left as it is.
- **FIXED:** When a list was renumbered past 9 (or 99), the item's text moved right but its nested items stayed, so they were no longer nested on GitHub; they move with it now.
- **FIXED:** Trim trailing whitespace removed a Markdown line break written with three or more spaces; it keeps two of them now.
- **FIXED:** YAML front matter was exported (and previewed) as two lines across the page with its data as a paragraph between them; it is written as it is, as the editor shows it.
- **FIXED:** In the export and the preview, the second paragraph of a list item was joined to the item's first line.
- **FIXED:** An image whose path holds a space (`![photo](my photo.png)`, as Typora and Obsidian write it) was looked for under the name before the space and not shown; a link's title (`[a](notes.md "Notes")`) was taken for part of its address.
- **FIXED:** A pipe written `\|` in code in a table cell was shown with its backslash; it is shown as `|`, as on GitHub.
- **FIXED:** A window started with `--new-window` took some of the files opened later by double-clicking them in Explorer, instead of the main window.

## 1.0.1

- **FIXED:** Git commands took a file's name for a pattern: Discard changes on `notes[1].md` also threw away the changes of `notes1.md`, and staging, unstaging, untracking and the file's history took in both files. Names with `[`, `]`, `*` or `?` now name only their own file.
- **FIXED:** One line per paragraph and Reflow joined consecutive footnote definitions (`[^1]: …` / `[^2]: …`) and link definitions into one line, which broke them; they stay on their own lines now.
- **FIXED:** A table without outer pipes (`a | b` / `--|--`) was joined into one line by One line per paragraph, and a long row was split by the conversion to a width or to sentences.
- **FIXED:** Find previous with an expression that matches an empty text (`^`) stayed at the same place, and Find next with `$` stayed at the end of the text instead of starting over.
- **FIXED:** Heading commands took the `#` of a `#hashtag` for a heading marker (Normal text deleted it), and gave a heading indented by a space a second marker.
- **FIXED:** Text pasted from a web page or a Word document that held `&copy;` showed ©, and `$a$` showed as math.
- **FIXED:** A file changed again while the editor was reading its previous change kept the older content until the window was activated again.
- **FIXED:** A file whose folder did not exist when it was opened (restored from a backup, its folder created again later) was never watched for changes; its folder is watched once it is back.
- **FIXED:** An image dropped into a Markdown file whose name holds `#` or `%` got a path that named another file (on GitHub, in exported HTML and in the editor's preview).
- **FIXED:** In the word view of a comparison, text typed after lines removed from the end of a file without a final line break went to the start of the file's last line.
- **FIXED:** HTML copied by a program that marks it as having no context (`StartHTML:-1`) was pasted with the clipboard's header ("Version:0.9 StartHTML:-1 …") as text.
- **FIXED:** The open-files panel and the document header wrote a folder next to the home folder whose name starts the same (`C:\Users\anna2` beside `C:\Users\anna`) as `~2`.

## 1.0.0

- **FIXED:** A second window started with `--new-window` opened the main window's files again and overwrote its list of open files, so the next start brought back whichever window had written last. It now shows only its own files and leaves the list alone, until it is the only window open.
- **FIXED:** With a solution window (or a second window) open, a setting changed in one window (the theme, the recent files, the find history) was undone when the other window saved its settings. Each window now writes only what it changed.
- **FIXED:** A file deleted and written back with the same content (a branch switched away and back, a program that saves by deleting and creating) kept the "changed on disk" bar.

- **FIXED:** A git repository's own configuration could still make Eel-ditor run a program: a filter whose name contains "=", or one whose command only starts with "git-lfs". Neither is run now; the standard Git LFS filters work as before.
- **FIXED:** Searching backward (Shift+F3) or inside a selection treated the caret or the selection's edges as the end of the text: Whole word found "foo" inside "foobar" or "xfoo", and `^`, `$` and lookarounds matched there. Replace All in a selection changed such matches too.
- **FIXED:** With a block (Alt) selection as the find bar's scope, Find and Replace All also covered the text left and right of the block; they stay inside the block now.
- **FIXED:** A backup of unsaved work that could not be read for a moment at start (held by a backup program, or being written by its window) was set aside for good and never restored; it is kept and tried again at the next start. Backups of a newer version are kept too.
- **FIXED:** On Linux, Save As with only the case of the name changed ("notes.txt" → "Notes.txt", another file there) was not taken for a new name, and the recent files kept only one of the two.
- **FIXED:** A start of Eel-ditor that hung before handing over its files (or one slower than 3 s) made every later file opened from Explorer come up in a window of its own.
- **FIXED:** Replace in files stopped at the first file where the regular expression timed out, and said only "Timeout": the files changed before it were not reported. That file is counted as failed now and the rest are replaced.
- **FIXED:** Closing the window while a backup was being written in the background could report a document as not backed up and ask about it; unfinished temporary backup files left by a crash are cleaned up.

- **FIXED:** With automatic reloading turned off, a file changed by another program no longer said that the editor had unsaved changes when it had none.
- **CHANGED:** The "changed on disk" bar: "Keep mine" is now "Reject the changes on disk" and asks first, saying that the next save overwrites the other program's changes. "Compare" is no longer offered while that comparison is already open.
- **NEW:** A comparison marks its changes on the scrollbars (added green, removed red, changed amber), so where they are in the file is seen without the Map.
- **NEW:** Insert special character finds characters by their English Unicode names: "plus minus" gives ±, "arrow right" →, "degree" ° (English only, as the window says).
- **CHANGED:** A file opened from Explorer is shown at once, before the other files of the last session are read; they come while it can already be edited. The whole session is also read several times faster.
- **CHANGED:** A Visual Studio project's files outside its folder keep their subfolders under one node ("..\Common" with its folders below), instead of a flat row of "..\Common\Text\Lines"-like entries.
- **CHANGED:** A comparison of a file that is not open (a file of a commit in the git log, a file deleted from the work tree) no longer lies over the document shown before: no document is active while it is shown, and that document comes back when the comparison is closed (Ctrl+W also closes it).
- **FIXED:** Opening a file of a folder that came with a git repository (from an archive, a download) could run a program named in that repository's configuration (core.fsmonitor, filters, diff drivers): Eel-ditor runs git status and diff by itself. Such programs are not run now; the user's own git configuration applies as before.
- **FIXED:** A git repository's own configuration could still make Eel-ditor run a program (gpg.program with log.showSignature, when the git log was shown) or connect to another computer and offer it the Windows credentials (an include, core.excludesFile, a worktree's gitdir on \\server\share). Signing programs of a repository are git's defaults now, and git is not run in a repository whose settings name another computer.
- **FIXED:** Opening a Visual Studio solution or project naming a project or file on another computer (`\\server\share\…`) connected to it at once; such paths are left out.
- **CHANGED:** DLLs are no longer looked for in the current folder (a precaution against DLLs put next to a document).
- **FIXED:** Table cells copied from a Markdown file could carry links that start programs (`ms-msdt:`, `search-ms:` …) and images from the network into Word or a mail program; the exported page and the copy keep only web, mail and local links, and local images.
- **FIXED:** A web address in a link is handed to the browser escaped (quotes, spaces), and a mail link no longer asks the mail program to attach a file.
- **FIXED:** A git.exe (or explorer.exe, powershell.exe) put in the folder a document was opened from could be started in place of the real program.
- **FIXED:** A folder link (junction) to a folder above made opening a Visual Studio project or a search in files run without end; a link to another folder took its files in, and "Replace in files" changed them. Links in a folder are not followed now.
- **FIXED:** On a computer shared by several users, another user could receive the paths of the files opened with Eel-ditor (through the channel a second start hands its files over with).
- **FIXED:** A Ctrl+click on a Markdown link to another computer (`\\server\share\…`) connected to it at once; Eel-ditor asks first now.
- **FIXED:** A Markdown file could make Eel-ditor connect to another computer and offer it the Windows credentials: an image written as `\\server\share\x.png` or `file://server/…` was loaded as soon as the file was shown. Images on other computers are not loaded now (those on the document's own share are).
- **FIXED:** An exported HTML or PDF page kept `javascript:` links and images on other computers from the Markdown; they are left out now.
- **FIXED:** An image file stating an enormous size (a few kilobytes saying 100 000 × 100 000 pixels) closed the program; such images are not decoded.
- **FIXED:** Lines and paragraphs of thousands of pieces made the editor or the preview stand still for minutes: a line of emoji (6 minutes, now 2 s), a table cell of thousands of `<br>`, a line of thousands of styles, links, images or footnotes, a long task list in the preview. A line of more than 1000 pieces of markup is shown as written.
- **FIXED:** Comparing two very different files was slow and froze the window: 13 s for two files of 40 000 lines, now a fraction of a second. Merging with many conflicts and the word comparison of a much rewritten block were slow the same way.
- **FIXED:** Deeply nested text closed the program without saving a backup of unsaved work: a formula of some thousands of `{`, a Markdown line of thousands of `>` or `- ` in the preview, a paste of HTML nested thousands deep.
- **FIXED:** A long Markdown line with many unclosed `[` made each key press take seconds.
- **FIXED:** In regular expressions, `$` did not match at the ends of lines of a Windows (CRLF) file, and `.` took the line break's "\r": `;$` found nothing, and replacing `$` or `^(.*)` split the line breaks. Lines end at "\r\n", "\n" or "\r" now.
- **FIXED:** Saving a file with two names (a hard link) changed it under the saved name only; a file opened through a symbolic link was replaced by a plain file. Both keep their links now.
- **FIXED:** A regular expression that took too long in "Replace all" or "Find all" showed the "unexpected error" window; the bar or the Find window says it took too long now.
- **FIXED:** After a save that failed (a locked file), the same text written to the file by another program was announced as a change on disk.
- **FIXED:** Saving a file that another program had just changed, before Eel-ditor noticed the change, wrote over it without a word; it asks first now, and Cancel shows the "changed on disk" bar (reload, compare, merge).
- **FIXED:** Text typed while a file was being saved was marked saved though it was not in the file; closing the file then lost it without a question.
- **FIXED:** Text typed while a file was being reloaded (a large one, changed by another program) was replaced; it is kept now, and the bar offers to reload or compare.
- **FIXED:** A file opened twice while it was still being read (two clicks, or during the start) became two documents of one file.
- **FIXED:** While a comparison of another file was shown (a file of a commit from the git log), Edit commands, Alt+Q, the status bar's line endings and encoding, and Find's "Replace all" in the current document changed the hidden document under it.
- **FIXED:** A search started while another was still running could mix their results or show an error.
- **FIXED:** Two files of a commit clicked quickly in the git log could end with the first one shown.
- **FIXED:** A search result of a file closed since brought back the closed document, whose edits were then not saved, backed up or listed; the file is opened again now. The same for a file's history and for a comparison asked for just before its file was closed.
- **FIXED:** Closing the other file of "Compare with an open file" left the comparison editing a closed document.
- **FIXED:** "Save as" onto a file open in another document made two documents of one file; it is refused now, as renaming is.
- **FIXED:** A comparison of a confidential document stayed readable when the document was hidden (after a minute without input or when a call started).
- **FIXED:** With the keyboard in the read-only secondary pane, Ctrl+C copied from the main editor and Ctrl+A selected there, and editing keys (duplicate or delete a line, comment, Ctrl+Z) changed the main document out of sight. Copy and select all now act on the pane; the rest are not available there.
- **FIXED:** A search result of the shown document, clicked while a comparison was open, was selected under the comparison and nothing seemed to happen; the comparison ends now and the result is shown.
- **FIXED:** During "Compare sides" of a git conflict, the conflict bar's buttons and F8 still resolved conflicts in the document hidden under the comparison.
- **FIXED:** Swapping the main and secondary panes lost the selection made in the secondary pane.
- **FIXED:** A table cell being edited when its file was reloaded (changed by another program) could write into another row of the reloaded text.
- **FIXED:** Tab or an arrow at a cell's edge, followed at once by switching documents, opened a cell editor over the other document's text.
- **FIXED:** A column or row selected in a table shown as text stayed selected after the file was reloaded, at places of the old text.
- **FIXED:** A paste from Word into a Markdown document could land in another document when the documents were switched while Word was handing the text over.
- **FIXED:** Saving over a read-only file said so in Polish whatever the language of the program.
- **FIXED:** "Loading…" disappeared while a second large file was still being read; Ctrl+Shift+E was listed for the files panel too, though it shows the hex view.

## 0.8.0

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
