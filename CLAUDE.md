# Eel-ditor — notes for Claude Code

Read `docs/DESIGN.md` before designing a feature: it holds the principles and past decisions (clean git history
first, display-only rendering, no mixed modes, AltGr always types, rejected ideas). Keep it up to date: when a
decision is made or changed, add it there with the reason.

## Working rules
- The user writes in Polish; answer in Polish. Code, comments, commit messages and docs are in English.
- Do not commit unless asked. Do not push.
- All UI text goes through `Loc`; add new keys to `src/EelDitor.App/Lang/pl.json`, `en.json`, `isv.json` (use the isv-translator skill), `neolatino.json` (neolatino-translator skill) and `folkspraak.json` (folkspraak-translator skill).
- Every bug fix gets a regression test.
- Labels in `docs/RELEASE_NOTES.md`: **NEW**; **CHANGED** only for what works differently than before (it was so, now it is
  so); **IMPROVED** for the same thing done better, such as faster; **FIXED**.

## Build and test
- The user usually has the app running from `bin/daily` (`build-and-run.bat`; before 2026-12-30 from
  `bin/EelDitor.App/Debug/net10.0`; output is in `bin/` and `obj/` next to `src`, set in `Directory.Build.props`), which locks it. Never kill it; build tests
  into a separate artifacts folder:
  `dotnet test tests/EelDitor.App.Tests --artifacts-path <scratch>/testart` (same for Core and Markdown tests).
- Headless tests: `using Avalonia.Headless;` for `KeyPress`/`MouseDown`. Closing a window backs up dirty documents
  without asking, but closing one dirty file (Ctrl+W, `CloseDocumentAsync`) opens a modal save prompt that hangs the
  test. `SimulateCrashForTests()` leaves a window's backups for the next window to restore.
- Tests must use `SettingsStore.UseDirectory(TestDirs.New())`.
- Random-key explorer: `EELDITOR_EXPLORE=1` (also `NavigationExplorer`: random walks between files and comparisons;
  `MarkdownFileExplorer`: hostile Markdown texts shown, browsed and previewed, `EELDITOR_EXPLORE_COUNT` texts;
  `HostileFileExplorer`: huge and pathological files through every feature, failing on a step that keeps the window
  busy over 15 s, `EELDITOR_EXPLORE_ONLY=<part of a file name>` for one; check what it finds in the real app).
- Headless tests use a stub text shaper: timings of text layout (long lines, emoji) differ from the real app's Skia.
- Renderer exceptions only show when a frame is drawn: `AvaloniaHeadlessPlatform.ForceRenderTimerTick()`.
- Installer: `.\build-installer.ps1` (Inno Setup 6).
- Python: run as `py`.
