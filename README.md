# Eel-ditor

[Release notes](docs/RELEASE_NOTES.md)

Eel-ditor is a dark-themed, plain **text editor** that can wrap **Markdown** and **CSV** content well, and works with **git**, leaving no traces in the **diff**.

## Eel

An eel is a dark and ugly fish that can wrap its long body well, and always slips through unnoticed.

## Design principles

The reasons behind these principles and the decisions made along the way are in [docs/DESIGN.md](docs/DESIGN.md).

1. Be a simple, plain text editor using monospace fonts and ASCII-art for tables.
2. Allow wrapping long lines and table content to fit the window width.
3. Support semantic operations on lists and tables.
4. Do not pollute the diff (no table reformatting etc.).
5. Allow keeping dozens of files open, and navigating them effectively through a side panel instead of tabs.
6. Offer diff commands (line-based and word-based).
7. Offer git status, commands and history.
8. Be fast to open and fast to operate.
9. Use keyboard shortcuts as in Notepad++ and Visual Studio.

## Other useful features

- Export to HTML and PDF
- Preview of HTML and Markdown beside the text, drawn by Eel-ditor itself (no browser engine)
- Latin ↔ Cyrillic conversion (Russian, Ukrainian, Serbian, Interslavic, Polish)
- Extended Markdown features (highlight, subscript, superscript, todo lists)
- Pasting from Word keeps lists, tables, headings and styles as Markdown
- Any Unicode character from a window of categories (Edit → Insert special character)
- CSV and TSV files as tables: aligned columns or a grid with word wrap, cell editing, row and column commands; only the changed fields are written, and irregular rows are found and repaired
- Contents tab: the headings of a Markdown document, the types and functions of source files, the objects of SQL scripts, the elements of HTML and XML
- Git tab and repository log: clone or create a repository, stage whole files or parts of them, commit (also amend), push, pull (with stash, rebase or merge), branches (merge, rebase, rename), tags, remotes, stashes, submodules; the log has a branch graph, filters, file history, commit commands (checkout, reset, revert, cherry-pick) and blame
- Subversion working copies in the same tab: commit the ticked files, update, history, blame, conflicts, checkout (needs the `svn` program)
- Comparisons of the file with the disk, HEAD, the index, another file or a commit, or of any two files, line by line and word by word, with similar lines paired; merge of changes made on disk into a file with unsaved edits
- Comparison of two folders with their subfolders: a tree of the files that differ, without those ignored by git
- Visual Studio solutions and projects (.sln, .slnx, .csproj …) browsed in a window of their own, and so is a folder
- Hex view and editing of binary files (up to 256 MB)
- Unsaved work comes back after a restart or a crash, as in Notepad++; confidential documents hide their text after a minute without input
- Secondary read-only pane with a second view of any open file; back and forward between the documents shown
- Images shown in place of their Markdown text; more of GitHub's Markdown (math, `<details>`, `<kbd>`, character references)
- Interface in Polish, English and Interslavic (Latin and Cyrillic)

## Line-break conventions

Eel works well with long lines, and has the word-by-word diff to compare them. This is a pure way to write paragraphs of natural text without thinking when to break, or how to reflow when some lines get longer or shorter after edits. However, other modes are also possible. Eel can work with breaks after 80/100/120 columns or breaking after each sentence. You choose on the toolbar how new text is broken; existing text is left as it is, and Edit → Line breaks at edit converts it when you ask. And whenever you want to enforce the currently chosen convention, select the text and press Alt+Q.

Editing tables in the line wrapping mode may be a bit problematic. Thus, you need to first double click a cell to enter edit mode.

## Running

Install it with `EelDitor-<version>-setup.exe` (see [Installer](#installer)), or run the self-contained executable directly; it needs no installation and no .NET runtime:

```
publish\win-x64\EelDitor.exe [files...]
```

From the sources (needs the .NET SDK):

```
dotnet run --project src/EelDitor.App -- [files...]
```

The program runs in a single window: a further start (e.g. double-clicking a file in Explorer) passes the files to the open window. `--new-window` opens a separate window. A folder given on the command line, or dropped on the window, opens in a window of its own with its tree of files.

`--wait` makes Eel-ditor usable as the editor of programs that wait for it, such as git's commit messages:

```
git config --global core.editor "'C:/Program Files/Eel-ditor/EelDitor.exe' --wait"
```

The file opens in a window of its own, which closes when the file is closed (Ctrl+W); the program then goes on. Unsaved changes are asked about.

Use `EelDitor.exe "--git=C:\path\to\repo"` (or `eel-ditor --git=/path/to/repo` on Linux) to open a window of its own with the Git tab of a working tree. This opens no files. The repository picker also lists repositories containing open files.

Use `EelDitor.exe "--solution=C:\path\to\All.sln"` to browse a Visual Studio solution or project (.sln, .slnx, .csproj, .vcxproj …) in a window of its own, with the solution's tree in place of the open files. Nothing is built. This window takes no files from other starts.

Use `EelDitor.exe --compare <left> <right>` to compare two folders with their subfolders, or two files, in a window of its own. Add `--ask` to see the dates and choose the options first.

## Installer

```
.\build-installer.ps1
```

Builds a self-contained `publish\win-x64\EelDitor.exe`, the Explorer menu extension, and an Inno Setup 6 installer in `artifacts\installer\`. It needs the .NET SDK, Inno Setup 6, and the Visual Studio x64 C++ build tools with a Windows SDK. With Explorer integration installed, right-click a folder and choose **Open in Eel-ditor**; for a Git working-tree root the command is **Open in Eel-ditor (Git)**. On Windows 11, look under **Show more options**.

Signing is optional. When `signtool.exe` (Windows SDK) and a code-signing certificate in the current user's store are found, the program, the uninstaller and the setup program are signed (Authenticode, SHA-256, timestamped); otherwise the script says why and builds unsigned files. `-Sign` makes signing required (for releases), `-NoSign` never signs, `-CertThumbprint` chooses a certificate when there are several and `-SignTool` gives the path to `signtool.exe`. The program icon (an eel) is generated by `tools/make_icon.py`.

## macOS

```powershell
.\build-macos.ps1                     # or: .\build-macos.ps1 -Runtime osx-x64
```

Builds `artifacts\macos\EelDitor-<version>-osx-arm64.tar.gz` (on Windows or anywhere with PowerShell 7 and the .NET SDK): a self-contained `Eel-ditor.app`. It is not signed with a Developer ID: see `installer/macos/README.txt`.

## Linux

```
.\build-linux.ps1                     # or: .\build-linux.ps1 -Runtime linux-arm64
```

Builds `artifacts\linux\EelDitor-<version>-linux-x64.tar.gz` (on Windows or anywhere with PowerShell 7 and the .NET SDK): a self-contained single-file `eel-ditor` (no .NET runtime needed), an icon, a menu entry and `install.sh`. On Linux, unpack it and run `./eel-ditor`, or `./install.sh` to install it for the current user (no root: `~/.local/share/eel-ditor`, the command `eel-ditor` in `~/.local/bin`, a menu entry); `./install.sh --uninstall` removes it. It needs X11 (or XWayland), fontconfig and libicu.

The installer also adds **Open in Eel-ditor (Git)** to GNOME Files (Nautilus) for Git working-tree roots when the distribution's `nautilus-python` extension loader is installed. Restart Nautilus after installation.

## License

Copyright (C) Michał Czardybon. Eel-ditor is licensed under the GNU General Public License, version 3 only. See [LICENSE](LICENSE).

## Tests

```
dotnet test
```

## Structure

| Project | Contents |
|---|---|
| `src/EelDitor.Core` | encodings, EOL, atomic save, file watching, search, diff, git, paragraph breaking, transliteration |
| `src/EelDitor.Markdown` | Markdown parser, table alignment, table operations (no UI dependencies) |
| `src/EelDitor.App` | Avalonia application: window, menus, file panel, Markdown rendering in the editor, diff |
| `tests/*` | xUnit tests, including headless editor tests |

UI texts are in `src/EelDitor.App/Lang/<code>.json`: Polish (`pl`), English (`en`) and Interslavic (`isv`, notes in `isv-notes.md`) and Interslavic in Cyrillic (`isv-Cyrl`, generated from `isv.json` by `tools/make_isv_cyrl.py`), Neolatino (`neolatino`, notes in `neolatino-notes.md`) and Folkspraak (`folkspraak`, notes in `folkspraak-notes.md`). A new language is a new file plus an entry in `Loc.Languages`; a test makes sure the keys and `{0}` placeholders match the Polish file. Missing keys take the English text, then the Polish one.

Errors that did not stop the program are written to `%APPDATA%/Eel-ditor/errors.log`.
