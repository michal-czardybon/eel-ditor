using Avalonia.VisualTree;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.TextMate;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Files;
using EelDitor.Core.Text;
using EelDitor.App.Syntax;
using EelDitor.Markdown;
using TextMateSharp.Grammars;

namespace EelDitor.App.Views;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    internal AppSettings Settings => _settings;
    private readonly OpenFilesModel _files = new();
    private readonly KeyMap _keyMap = new();
    private readonly Dictionary<string, AppCommand> _commands = new();
    private readonly FileMonitor _monitor = new();
    private readonly EelRegistryOptions _textMateRegistry;
    private readonly SyntaxColouring _textMate;

    /// <summary>The syntax colours of the editor (tests).</summary>
    internal SyntaxColouring Colouring => _textMate;
    private readonly TextDocument _emptyDocument = new() { UndoStack = { SizeLimit = 0 } };
    private MarkdownView? _markdown;

    internal MarkdownView? MarkdownViewForTests => _markdown;
    private EditorDocument? _active;
    private bool _closingConfirmed;

    static MainWindow() => ScrollThumbDrag.Register();

    public MainWindow() : this(new AppSettings(), []) { }

    public MainWindow(AppSettings settings, string[] args)
    {
        _settings = settings;
        _waitMode = SingleInstance.IsWaitStart(args);
        _newWindow = args.Contains(SingleInstance.NewWindowSwitch) || _waitMode;
        _gitWindow = SingleInstance.IsGitStart(args);
        _compareStart = CompareStart.Of(args);
        _remembersNothing = _gitWindow || _compareStart is not null || Directory.Exists(RequestedSolution(args));
        EelDitor.App.Editor.WidgetGenerator.Scale = settings.ImageScale;
        InitializeComponent();
        StartupTrace.Mark("  xaml loaded");
        DataContext = _files;
        _files.SortByName = settings.SortGroupsByName;

        Width = settings.WindowWidth;
        Height = settings.WindowHeight;
        if (settings.WindowX is { } wx && settings.WindowY is { } wy)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint((int)wx, (int)wy);
        }
        if (settings.WindowMaximized) WindowState = WindowState.Maximized;
        MainGrid.ColumnDefinitions[0].Width = new GridLength(Math.Clamp(settings.SidebarWidth, 120, 800));
        SetupSidebarButtons();

        _textMateRegistry = Warmup.TextMateRegistry();
        LongLineCut.Attach(Editor);
        _textMate = new SyntaxColouring(Editor, _textMateRegistry);
        StartupTrace.Mark("  textmate");

        ConfigureEditor();
        StartupTrace.Mark("  editor");
        InitNavigation();
        InitConfidential();
        BuildCommands();
        StartupTrace.Mark("  commands");
        BuildMenu();
        if (Shortcuts.IsMac) UseMacMenu();
        StartupTrace.Mark("  menu");
        BuildToolbar();
        StartupTrace.Mark("  toolbar");
        SetupSidebar();
        if (RequestedSolution(args) is { } solution) SetupSolutionMode(solution);
        if (_gitWindow && (_launchedGitRoot = RequestedGitRoot(args)) is { } repository) ShowFilesTree(repository);
        if (_compareStart is { Folders: true }) SetupFolderComparison();
        SetupExtraWindow();
        SetupPreview();
        SetupEditorContextMenu();
        SetupConflicts();
        EelDitor.App.Editor.HiddenSelection.Refuse(Editor);
        SetupCellEditorDismiss();
        if (!_waitMode) SetupBackups(); // closing asks instead: the waiting program reads the file, not a backup
        ApplyThemeToEditor();

        FilesTree.SelectionChanged += OnTreeSelectionChanged;
        // ✕ on a hovered row closes that file (asking about unsaved changes as usual), without activating it first.
        FilesTree.AddHandler(Button.ClickEvent, (_, e) =>
        {
            if (e.Source is Button { Classes: var c, DataContext: EditorDocument doc } && c.Contains("rowClose"))
            {
                e.Handled = true;
                CloseByUser(doc);
            }
        });
        // A click on the document already chosen (no selection change) shows it too when it is hidden.
        FilesTree.AddHandler(TappedEvent, (_, e) =>
        {
            if (e.Source is Avalonia.StyledElement { DataContext: EditorDocument { ConfidentialHidden: true } doc } && ReferenceEquals(doc, _active))
                RevealConfidential(doc);
            // The file marked while an old version of it is shown: a click goes back to the file.
            else if (_active?.Version is not null && e.Source is Visual { DataContext: EditorDocument { IsClosed: false } file } row
                     && ReferenceEquals(file, FilesTree.SelectedItem) && row.FindAncestorOfType<Button>(includeSelf: true) is null)
                Activate(file);
        });
        FilesTree.ContainerPrepared += OnTreeContainerPrepared;
        _files.GroupsRebuilt += (_, _) => SyncTreeSelection();
        _files.GroupsRebuilt += (_, _) => Dispatcher.UIThread.Post(ForgetRemovedFocus, DispatcherPriority.Background);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnWindowKeyUp, RoutingStrategies.Tunnel);
        // handledEventsToo: the editor's own text drag & drop sees the files first and may mark the event handled.
        AddHandler(DragDrop.DragOverEvent, OnDragOver, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnDrop, handledEventsToo: true);
        // Before the editor: text moved within formatted Markdown keeps its markers (see OnTextDrop).
        AddHandler(DragDrop.DropEvent, OnTextDrop, RoutingStrategies.Tunnel);
        _monitor.Changed += path => Dispatcher.UIThread.Post(() => OnFileChangedOnDisk(path));
        Deactivated += (_, _) => _altNotForMenu = true;
        Activated += (_, _) =>
        {
            PollFilesOnDisk();
            RefreshFilesTree();
            if (_headComparison is { } comparison) RefreshHeadDiffAsync(comparison.Root).Watch();
        };
        ActualThemeVariantChanged += (_, _) => ApplyThemeToEditor();
        StatusEol.Click += (_, _) => ShowEolMenu(StatusEol);
        StatusEncoding.Click += (_, _) => ShowEncodingMenu(StatusEncoding);
        StatusIndent.Click += (_, _) => ShowIndentMenu(StatusIndent);
        StatusMdView.Click += (_, _) => { ToggleMarkdownRaw(); Editor.Focus(); };
        StatusType.Click += (_, _) =>
        {
            if (_active is null) return;
            var menu = new ContextMenu();
            var source = BuildDisplayAsMenu(_active);
            var items = source.Items.Cast<object>().ToList();
            source.Items.Clear(); // an item can have only one parent menu
            foreach (var item in items) menu.Items.Add(item);
            menu.Open(StatusType);
        };
        ToolTip.SetTip(StatusType, Loc.T("Panel.DisplayAs"));
        ToolTip.SetTip(StatusMdView, Loc.T("Menu.Md.Raw") + " (Ctrl+Shift+M)");

        Opened += async (_, _) =>
        {
            StartupTrace.Mark("window opened");
            NativeSplash.Close();
            EnsureOnScreen();
            BringToFront();
            // The files the user is opening come first; the session's other files are read while they are edited.
            if (!_remembersNothing) await RestoreSessionAsync(() => OpenLaunchTargetsAsync(args), LaunchFiles(args));
            else if (_compareStart is null) await OpenLaunchTargetsAsync(args);
            if (_waitMode) StartWaiting(args);
            if (_launchedGitRoot is null && _solutionPath is null && _compareStart is null && _files.Documents.Count == 0) NewDocument();
            if (_files.Documents.Count == 0) Editor.IsReadOnly = true;
            if (_launchedGitRoot is null) Editor.Focus();
            _sessionRestored = true;
            UpdateNavigationButtons();
            StartupTrace.Mark("session restored");
            FileReading.ForgetAhead();
            if (GreetsNewUsers) WelcomeOnce();
            ScheduleSessionSave();
            if (_compareStart is { } compared) BeginComparisonAsync(compared).Watch();
        };
        _files.GroupsRebuilt += (_, _) => { ScheduleSessionSave(); UpdateGitPanel(); UpdateNavigationButtons(); };
    }

    /// <summary>
    /// Started by another process (dotnet run, an IDE, a script), Windows may open the window behind the others
    /// and only flash the taskbar button; see <see cref="NativeWindow.ForceForeground"/>.
    /// </summary>
    /// <summary>Files passed by a second start of the program (see <see cref="SingleInstance"/>).</summary>
    internal async Task OpenFromOtherInstanceAsync(IReadOnlyList<string> targets)
    {
        BringToFront();
        await OpenLaunchTargetsAsync(targets);
        // The sending process may still hold the foreground for a moment; ask again once it has exited.
        await Task.Delay(250);
        BringToFront();
    }

    /// <summary>The full paths of the files given on the command line (Explorer's "Open with").</summary>
    private static HashSet<string> LaunchFiles(IReadOnlyList<string> targets)
    {
        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var arg in targets.Where(arg => !arg.StartsWith('-')))
        {
            try { paths.Add(Path.GetFullPath(arg)); }
            catch (Exception) { }
        }
        return paths;
    }

    private async Task OpenLaunchTargetsAsync(IReadOnlyList<string> targets)
    {
        foreach (var target in targets.Where(arg => !arg.StartsWith('-')))
        {
            // A folder (beside files, or from Finder) gets a window of its own, as a dropped one does.
            if (Directory.Exists(target)) StartSolutionWindow(Path.GetFullPath(target));
            else await OpenFileByUserAsync(target);
        }
        if (RequestedGitRoot(targets) is { } root)
        {
            _launchedGitRoot = _selectedGitRoot = root;
            ShowSideTab(GitTab);
            UpdateGitPanel();
        }
    }

    private static int LongestLine(TextDocument doc)
    {
        int max = 0;
        foreach (var line in doc.Lines) if (line.Length > max) max = line.Length;
        return max;
    }

    /// <summary>
    /// Converts the whole file to a line-break convention ("Current file: … ▾"), one undo step. Breaking at a width or
    /// at sentences splits every long prose line (longer than the width, or than 120 characters for sentences); one
    /// line per paragraph joins the lines of each paragraph. Only line breaks change, never a word, which the word
    /// diff offered afterwards shows. When there is nothing to convert, nothing changes and no notice is shown.
    /// </summary>
    private void WrapLongLines(EditorDocument d, EelDitor.Core.Text.WrapMode mode)
    {
        var doc = d.Document;
        string text = doc.Text;
        string wrapped;
        int joined = 0;
        if (mode == EelDitor.Core.Text.WrapMode.OneLine)
            (wrapped, joined) = EelDitor.Core.Text.ParagraphWrap.JoinParagraphs(text, d.IsMarkdown);
        else
            wrapped = EelDitor.Core.Text.ParagraphWrap.SplitLongLines(text, mode, d.IsMarkdown, d.Eol.ToNewLine(), mode.Width() ?? 120);
        if (wrapped == text)
        {
            SetStatusMessage(Loc.T("Info.NothingToConvert"));
            return;
        }
        int changed = EelDitor.Core.Diff.LineDiff.Compute(text, wrapped).Blocks.Sum(b => b.OldCount);
        doc.Replace(0, doc.TextLength, wrapped);
        d.ReflowNotice = mode == EelDitor.Core.Text.WrapMode.OneLine
            ? Loc.T("Info.Joined", changed, joined)
            : Loc.T("Info.Reflowed", changed, LongestLine(doc));
        d.ReflowVersion = doc.Version;
        UpdateInfoBar();
        UpdateStatus();
    }

    /// <summary>A prose document: Markdown or plain text (never source code).</summary>
    private static bool IsProseDocument(EditorDocument d) =>
        d.IsMarkdown || d.SyntaxOverride == EditorDocument.PlainTextSyntax
        || d.SyntaxOverride is null && (d.FilePath is null || string.Equals(Path.GetExtension(d.FilePath), ".txt", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Line breaking while typing. In width modes, overflow joins an existing continuation when it fits.
    /// Ctrl+Z undoes the automatic break and join together.
    /// </summary>
    private void BreakLineAfterTyping(string? typed)
    {
        var mode = _settings.ParagraphWrap;
        if (mode == EelDitor.Core.Text.WrapMode.OneLine || string.IsNullOrEmpty(typed) || typed.Contains('\n')
            || _active is not { } d || Editor.IsReadOnly || !IsProseDocument(d) || Editor.TextArea.Selection is AvaloniaEdit.Editing.RectangleSelection)
            return;
        var doc = Editor.Document;
        var line = doc.GetLineByOffset(Editor.CaretOffset);
        if (line.Length > 4000) return;
        if (d.IsMarkdown && _markdown?.RenderFor(line).Kind is { } kind && kind != EelDitor.Markdown.MdLineKind.Normal) return;
        string text = doc.GetText(line);
        if (!EelDitor.Core.Text.ParagraphWrap.IsProse(text, d.IsMarkdown)) return;
        if (d.IsMarkdown && EelDitor.Core.Text.ParagraphWrap.InFrontMatter(
                i => i < doc.LineCount ? doc.GetText(doc.GetLineByNumber(i + 1)) : null, line.LineNumber - 1))
            return;
        var cut = EelDitor.Core.Text.ParagraphWrap.BreakAfterTyping(text, Editor.CaretOffset - line.Offset, typed.Length, mode, d.IsMarkdown);
        if (cut is not { } c) return;

        using var update = doc.RunUpdate();
        if (mode.Width() is int width && line.NextLine is { } next
            && (!d.IsMarkdown || _markdown?.RenderFor(next).Kind is null or EelDitor.Markdown.MdLineKind.Normal)
            && ParagraphWrap.ContinuationJoinPrefixLength(text, c.Start + c.Length, c.Prefix, doc.GetText(next), width, d.IsMarkdown)
                is int prefixLength)
        {
            int caret = Editor.CaretOffset;
            doc.Replace(line.EndOffset, line.DelimiterLength + prefixLength, " ");
            Editor.CaretOffset = caret;
        }
        doc.Replace(line.Offset + c.Start, c.Length, d.Eol.ToNewLine() + c.Prefix);
    }

    /// <summary>Edit → Paragraph breaking → Reflow: the paragraph(s) at the caret or in the selection, in the current mode.</summary>
    private void ReflowParagraphs()
    {
        if (_active is not { } d || Editor.IsReadOnly) return;
        var doc = Editor.Document;
        var lines = Enumerable.Range(1, doc.LineCount).Select(n => doc.GetText(doc.GetLineByNumber(n))).ToList();
        int first = doc.GetLineByOffset(Editor.SelectionLength > 0 ? Editor.SelectionStart : Editor.CaretOffset).LineNumber - 1;
        int last = doc.GetLineByOffset(Editor.SelectionLength > 0 ? Editor.SelectionStart + Editor.SelectionLength : Editor.CaretOffset).LineNumber - 1;
        var paragraphs = new List<(int Start, int End)>();
        for (int i = first; i <= last; i++)
            if (EelDitor.Core.Text.ParagraphWrap.FindParagraph(lines, i, d.IsMarkdown) is { } p && (paragraphs.Count == 0 || paragraphs[^1] != p))
            {
                paragraphs.Add(p);
                i = p.End;
            }
        if (paragraphs.Count == 0) { SetStatusMessage(Loc.T("Wrap.NoParagraph")); return; }
        string nl = d.Eol.ToNewLine();
        using (doc.RunUpdate())
        {
            // From the bottom up, so earlier line numbers stay valid.
            foreach (var (start, end) in Enumerable.Reverse(paragraphs))
            {
                var startLine = doc.GetLineByNumber(start + 1);
                var endLine = doc.GetLineByNumber(end + 1);
                string replacement = string.Join(nl, EelDitor.Core.Text.ParagraphWrap.Reflow(lines, start, end, _settings.ParagraphWrap, d.IsMarkdown));
                if (doc.GetText(startLine.Offset, endLine.EndOffset - startLine.Offset) != replacement)
                    doc.Replace(startLine.Offset, endLine.EndOffset - startLine.Offset, replacement);
            }
        }
    }

    private void SetParagraphWrap(EelDitor.Core.Text.WrapMode mode)
    {
        _settings.ParagraphWrap = mode;
        UpdateStatus();
        RefreshCommandStates();
    }

    /// <summary>A saved position on a monitor that is no longer connected: center on the primary screen.</summary>
    private void EnsureOnScreen()
    {
        if (WindowState != WindowState.Normal || Screens.All.Count == 0) return;
        var center = new PixelPoint(Position.X + (int)(Width / 2), Position.Y + 20);
        if (Screens.All.Any(s => s.WorkingArea.Contains(center))) return;
        var area = (Screens.Primary ?? Screens.All[0]).WorkingArea;
        Position = new PixelPoint(area.X + Math.Max(0, (area.Width - (int)Width) / 2), area.Y + Math.Max(0, (area.Height - (int)Height) / 2));
    }

    /// <summary>The bar above the text: file name, its folder, and ✕ to close it.</summary>
    private void UpdateDocumentHeader()
    {
        DocHeader.ShowDocument(_active);
        UpdateNavigationButtons();
        // While comparing, the comparison has its own ✕ (Close diff); a second ✕ here would close the file instead.
        DocHeader.CloseButton.IsVisible = _diffView is null;
    }

    /// <summary>Line numbers a bit smaller than the text, as in most editors.</summary>
    internal static void ApplyLineNumberFont(AvaloniaEdit.TextEditor editor)
    {
        foreach (var m in editor.TextArea.LeftMargins.OfType<AvaloniaEdit.Editing.LineNumberMargin>())
        {
            m.SetValue(Avalonia.Controls.Documents.TextElement.FontSizeProperty, Math.Max(7, Math.Round(editor.FontSize * 0.8)));
            m.InvalidateMeasure();
        }
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        base.Activate();
        if (TryGetPlatformHandle()?.Handle is { } hwnd) NativeWindow.ForceForeground(hwnd);
    }

    private void ConfigureEditor()
    {
        Editor.Document = _emptyDocument;
        EditorScroll.KeepOnText(Editor);
        LineNumbers.Use(Editor);
        SymbolWeight.Install(Editor.TextArea.TextView);
        Editor.FontFamily = new FontFamily(_settings.FontFamily);
        SymbolWidths.Use(Editor.FontFamily);
        SymbolText.WarmUp(Editor.FontFamily);
        Editor.FontSize = _settings.FontSize;
        Editor.ShowLineNumbers = _settings.ShowLineNumbers;
        Editor.WordWrap = _settings.WordWrap;
        var o = Editor.Options;
        o.EnableRectangularSelection = true;
        o.EnableTextDragDrop = true;
        o.AllowToggleOverstrikeMode = true;
        o.HighlightCurrentLine = _settings.HighlightCurrentLine;
        o.EnableHyperlinks = false;
        o.EnableEmailHyperlinks = false;
        // The last line stops at the bottom edge, as in Notepad++ by default (space below it made the scrollbar
        // look as if it scrolled while the text did not move).
        o.AllowScrollBelowDocument = false;
        // Marks for spaces, tabs and line ends are drawn outside the text layout (AvaloniaEdit's own changed line
        // heights and the width of headings).
        _whitespaceMarks = new EelDitor.App.Editor.WhitespaceMarks(Editor) { Spaces = _settings.ShowSpacesAndTabs, LineEnds = _settings.ShowEndOfLine };
        o.IndentationSize = _settings.TabSize;
        o.ConvertTabsToSpaces = _settings.UseSpaces;
        o.CutCopyWholeLine = true;
        EelDitor.App.Editor.NewLines.HandleEnter(Editor);

        var area = Editor.TextArea;
        // Status and toolbar updates must never throw into AvaloniaEdit: its caret moves in the middle of operations
        // (switching documents), and an exception there leaves the editor half updated.
        void Safely(Action update)
        {
            try { update(); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { ErrorLog.Write(ex); }
        }
        area.Caret.PositionChanged += (_, _) => Safely(() => { UpdateCaretStatus(); UpdateTableTools(); });
        area.SelectionChanged += (_, _) => Safely(() => { UpdateCaretStatus(); RefreshToolbarStates(); });
        area.TextEntered += (_, e) => { BreakLineAfterTyping(e.Text); UpdateLengthStatus(); };

        area.PropertyChanged += (_, e) =>
        {
            if (e.Property == AvaloniaEdit.Editing.TextArea.OverstrikeModeProperty) UpdateCaretStatus();
        };
        area.AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
        // Web addresses outside the Markdown view (plain text, code, raw mode): underlined, Ctrl+click opens them.
        var plainLinks = new EelDitor.App.Editor.PlainLinks(Editor, () => _markdown is null, () => Palette.Accent);
        plainLinks.LinkActivated += url => { if (_active is { } doc) OpenLinkAsync(url, doc).Watch(); };
        ApplyLineNumberFont(Editor);
        Editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == AvaloniaEdit.TextEditor.FontSizeProperty || e.Property == AvaloniaEdit.TextEditor.ShowLineNumbersProperty) ApplyLineNumberFont(Editor);
            if (e.Property == TextEditor.FontSizeProperty || e.Property == TextEditor.FontFamilyProperty
                || e.Property == TextEditor.ShowLineNumbersProperty) SyncSecondaryOptions();
            if (e.Property == TextEditor.FontSizeProperty || e.Property == TextEditor.FontFamilyProperty) _results?.SetFont(Editor.FontFamily, Editor.FontSize);
            if (e.Property == TextEditor.IsReadOnlyProperty)
            {
                Palette.ApplyEditorBackground(Editor);
                RefreshToolbarStates();
            }
        };
        DocHeader.CloseButton.Click += (_, _) => { if (_active is not null) CloseByUser(_active); };
        // Ctrl+wheel zooms the editor and both sides of a comparison.
        EditorHost.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!Shortcuts.HasCommand(e.KeyModifiers) || e.Delta.Y == 0) return;
            Zoom(e.Delta.Y > 0 ? 1 : -1);
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        Editor.TextChanged += (_, _) =>
        {
            RefreshToolbarStates();
            UpdateLengthStatus();
            DropStaleNotices();
            // The file's convention, longest line and line endings: whole-text scans, so not on every key press.
            ScheduleTextSettled();
        };
    }

    private EditorPalette Palette => ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light ? EditorPalette.Light : EditorPalette.Dark;

    private void ApplyThemeToEditor()
    {
        var p = Palette;
        Editor.Foreground = p.Foreground;
        Editor.LineNumbersForeground = p.LineNumbers;
        Editor.TextArea.TextView.CurrentLineBackground = p.CurrentLine;
        Editor.TextArea.TextView.CurrentLineBorder = new Pen(p.CurrentLine);
        Editor.TextArea.SelectionBrush = p.Selection;
        Editor.TextArea.SelectionForeground = null;
        Editor.TextArea.TextView.NonPrintableCharacterBrush = p.Whitespace;
        if (_whitespaceMarks is not null) _whitespaceMarks.Brush = p.Whitespace;
        var tmTheme = p == EditorPalette.Light ? ThemeName.LightPlus : ThemeName.DarkPlus;
        _textMate.SetTheme(_textMateRegistry.LoadTheme(tmTheme));
        ApplySecondaryPalette();
        // TextMate applies the theme's own background; keep ours so the editor matches the window chrome.
        p.ApplyEditorBackground(Editor);
        SideTabs.Background = p.ReadOnlyBackground;
        if (_preview is not null) _preview.Background = p.ReadOnlyBackground;
        if (_markdown is not null) _markdown.Palette = p;
        _diffView?.ApplyPalette(p, tmTheme);
        if (_diffView is not null) _diffLinePanel?.Show(_diffView);
        _documentMap?.ApplyPalette(p);
        SchedulePreview();
        _searchHighlighter?.SetBrush(p.SearchHighlight);
        ApplyCurrentMatchPalette();
        StyleHexView();
    }

    // ---------------------------------------------------------------- activation

    internal void Activate(EditorDocument? doc)
    {
        if (ReferenceEquals(doc, _active)) return;
        StartupTrace.Mark("  file: show");
        UpdateTabRow();
        if (!_navigating && doc is not null) _history.Visit(_active, doc);
        CloseCellEditor();
        // The comparison belongs to the document it was opened for; switching files closes it. A document set aside
        // for a comparison of no document (SetActiveDocumentAside) does not come back: another one is chosen.
        _documentBeforeDiff = null;
        if (_diffView is not null) CloseDiff();
        if (doc is not null) HideCompareNote();
        if (_active is not null)
        {
            _active.CaretOffset = Editor.CaretOffset;
            // The selection comes back too (a rectangular one as a plain range).
            _active.SelectionAnchor = Editor.SelectionLength == 0 ? null
                : Editor.CaretOffset == Editor.SelectionStart ? Editor.SelectionStart + Editor.SelectionLength : Editor.SelectionStart;
            _active.VerticalOffset = Editor.VerticalOffset;
            _active.HorizontalOffset = Editor.HorizontalOffset;
            var tv = Editor.TextArea.TextView;
            if (!_active.IsHex && tv.GetDocumentLineByVisualTop(tv.VerticalOffset) is { } topLine)
            {
                _active.TopLine = topLine.LineNumber;
                _active.TopLineOffset = tv.VerticalOffset - tv.GetVisualTopByDocumentLine(topLine.LineNumber);
            }
            RememberHexPosition(_active);
            _active.LineHeights = _active.IsHex || (_markdown is null && !Editor.WordWrap) ? null
                : LineHeightMemory.Take(Editor, HeightsDependOn(_active), _markdown?.HeightsMeasured == true, _active.LineHeights);
        }

        _markdown?.Dispose();
        _markdown = null;
        _active = doc;
        _files.Active = doc;
        ReleaseTemporaryDocuments();
        // No grammar while the editor takes the next document: TextMate makes the new document's model with the grammar
        // it has, tokenizes the lines in view at once, and keeps those tokens when the grammar is taken away after
        // (a Markdown file shown after a Python file had "for" and "and" coloured as Python's keywords).
        _textMate.SetGrammar(null);

        if (doc is null)
        {
            Editor.Document = _emptyDocument;
            Editor.IsReadOnly = true;
            UpdateHexView();
            SyncTreeSelection();
            OnActiveDocumentChangedForSearch();
            ScanConflicts();
            UpdateTableTools();
            UpdateConfidentialCover();
            RefreshCommandStates();
            UpdateTitle();
            UpdateStatus();
            UpdateInfoBar();
            FollowHistory();
            return;
        }

        Editor.IsReadOnly = doc.Version is not null;
        Editor.Document = doc.Document;
        ApplySyntax(doc);
        ApplyCyrillicView(doc);
        ApplyWordWrap();
        if (!doc.IsHex)
        {
            int caret = Math.Clamp(doc.CaretOffset, 0, doc.Document.TextLength);
            int anchor = Math.Clamp(doc.SelectionAnchor ?? caret, 0, doc.Document.TextLength);
            Editor.CaretOffset = caret;
            if (anchor != caret) Editor.TextArea.Selection = AvaloniaEdit.Editing.Selection.Create(Editor.TextArea, anchor, caret);
        }

        StartupTrace.Mark("  file: in the editor");
        SyncTreeSelection();
        UpdateTitle();
        UpdateStatus();
        UpdateInfoBar();
        RefreshCommandStates();
        OnActiveDocumentChangedForSearch();
        ScheduleSessionSave();
        UpdateGitPanel();
        ScanConflicts();
        UpdateTableTools();
        UpdateConfidentialWatch();
        UpdateConfidentialCover();
        if (!doc.IsHex && !RestoreView(doc) && !ScrollNow(doc)) RestoreScroll(doc, attempts: 4);
        if (BlameOn && !doc.IsHex) RefreshBlameAsync().Watch();
        FollowHistory();
    }

    /// <summary>The background measuring of line heights has ended (tests).</summary>
    internal bool HeightsMeasured => _markdown?.HeightsMeasured != false;

    /// <summary>How the document in the editor is drawn, as far as line heights depend on it.</summary>
    private object HeightsDependOn(EditorDocument doc) =>
        (_markdown is not null, _markdown?.FitTablesToWindow, doc.CsvDelimiter, doc.CsvHeader, doc.CyrillicView, _settings.ImageScale);

    /// <summary>
    /// A document shown again with nothing changed since: its line heights come back with it, so the scrollbar and the view
    /// are where they were at once, and nothing is measured. False: they are not known, or not for this width.
    /// </summary>
    private bool RestoreView(EditorDocument doc)
    {
        if (doc.LineHeights is not { } heights || !heights.MayHold(Editor, HeightsDependOn(doc))) return false;
        heights.Apply(Editor);
        Editor.UpdateLayout();
        if (!heights.Holds(Editor, HeightsDependOn(doc)))
        {
            heights.TakeBack(Editor);
            return false;
        }
        if (heights.Complete) _markdown?.SkipMeasuring();
        ScrollToRemembered(doc);
        Editor.UpdateLayout();
        return IsAtRemembered(doc);
    }

    private bool IsAtRemembered(EditorDocument doc)
    {
        var tv = Editor.TextArea.TextView;
        return doc.TopLine > 0 && doc.TopLine <= doc.Document.LineCount
            && Math.Abs(tv.VerticalOffset - (tv.GetVisualTopByDocumentLine(doc.TopLine) + doc.TopLineOffset)) <= 1;
    }

    /// <summary>
    /// A document shown again where it was, before it is drawn: it was seen at its start for a moment. False: not reached (or
    /// nothing is laid out yet), <see cref="RestoreScroll"/> goes on.
    /// </summary>
    private bool ScrollNow(EditorDocument doc)
    {
        if (doc.TopLine <= 0 || !Editor.IsEffectivelyVisible || Editor.Bounds.Height <= 0) return false;
        Editor.UpdateLayout();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            ScrollToRemembered(doc);
            Editor.UpdateLayout();
            if (IsAtRemembered(doc)) return true;
        }
        return false;
    }

    /// <summary>
    /// Scrolls a document shown again to the line that was first in view. The heights of lines not drawn yet are
    /// estimates, so the offset can be cut short (near the end of a long wrapped document) until the lines in view
    /// are laid out: it is set again after each layout, a few times, until the line is first in view.
    /// </summary>
    private void RestoreScroll(EditorDocument doc, int attempts)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_active, doc)) return;
            if (!ScrollToRemembered(doc) || attempts <= 1) return;
            Editor.UpdateLayout();
            if (!IsAtRemembered(doc)) RestoreScroll(doc, attempts - 1);
        }, DispatcherPriority.Background);
    }

    /// <summary>False when only the pixel offset is known.</summary>
    private bool ScrollToRemembered(EditorDocument doc)
    {
        var tv = Editor.TextArea.TextView;
        bool byLine = doc.TopLine is > 0 && doc.TopLine <= doc.Document.LineCount;
        double target = doc.VerticalOffset;
        if (byLine)
        {
            // A wrapped line not drawn yet counts as one row: the view goes to its start first, so that it is
            // measured, and to the place inside it on the next attempt.
            double lineTop = tv.GetVisualTopByDocumentLine(doc.TopLine);
            double lineHeight = doc.TopLine < doc.Document.LineCount ? tv.GetVisualTopByDocumentLine(doc.TopLine + 1) - lineTop : double.MaxValue;
            target = lineTop + (doc.TopLineOffset < lineHeight ? doc.TopLineOffset : 0);
        }
        Editor.SetVerticalOffset(target);
        Editor.SetHorizontalOffset(doc.HorizontalOffset);
        return byLine;
    }

    private CyrillicViewGenerator? _cyrillicView;

    /// <summary>Cyrillic display of the active document: read-only while on; Markdown formatting stays.</summary>
    private void ApplyCyrillicView(EditorDocument doc)
    {
        _cyrillicView?.Dispose();
        _cyrillicView = null;
        if (doc.CyrillicView is { } id)
        {
            _cyrillicView = new CyrillicViewGenerator(id, Editor.TextArea, _markdown);
            Editor.IsReadOnly = true;
        }
        Editor.TextArea.TextView.Redraw();
    }

    private void SetCyrillicView(string? id)
    {
        if (_active is not { } doc) return;
        doc.CyrillicView = id;
        Editor.IsReadOnly = doc.Version is not null;
        _cyrillicView?.Dispose();
        _cyrillicView = null;
        _markdown?.Dispose();
        _markdown = null;
        ApplySyntax(doc);
        ApplyCyrillicView(doc);
        if (ReferenceEquals(doc, _secondaryDocument)) RefreshSecondarySyntax();
        SetStatusMessage(id is null ? "" : Loc.T("Cyrillic.ViewOn"));
        RefreshCommandStates();
    }

    /// <summary>Converts the selection (or the whole document) between Latin and Cyrillic; one undo step.</summary>
    private void ConvertAlphabet(Func<string, string> convert)
    {
        if (_active is null || Editor.IsReadOnly) return;
        var doc = Editor.Document;
        bool selection = Editor.SelectionLength > 0 && Editor.TextArea.Selection is AvaloniaEdit.Editing.SimpleSelection;
        int start = selection ? Editor.SelectionStart : 0, length = selection ? Editor.SelectionLength : doc.TextLength;
        string text = doc.GetText(start, length), converted = convert(text);
        if (converted == text) return;
        doc.Replace(start, length, converted);
        if (selection) Editor.Select(start, converted.Length);
    }

    private MarkdownView CreateMarkdownView(EditorDocument doc)
    {
        CsvOptions? csv = null;
        if (doc.IsCsv)
        {
            if (doc.CsvDelimiter == default)
                doc.CsvDelimiter = CsvDocument.DetectDelimiter(new DocumentLineSource(doc.Document), Path.GetExtension(doc.SyntaxPath));
            csv = new CsvOptions(doc.CsvDelimiter, doc.CsvHeader);
        }
        var view = new MarkdownView(Editor, doc.Document, Palette, doc.DirectoryPath, csv: csv);
        // Select column / row in a table shown as text: style commands act on those cells.
        view.TextModeCellRanges = () => _tableSelection?.Ranges ?? [];
        view.LinkActivated += url => OpenLinkAsync(url, doc).Watch();
        view.CellEditRequested += EditTableCell;
        view.GridTextTyped += TypeIntoCurrentGridCell;
        if (csv is not null) view.ModelChanged += (_, _) => OnCsvModelChanged(view);
        return view;
    }

    /// <summary>
    /// Ctrl+click on a Markdown link: web and mail addresses open in the default browser/mail program,
    /// relative or absolute paths open in the editor. Nothing else is executed.
    /// </summary>
    private Task OpenLinkAsync(string url, EditorDocument from) => OpenLinkAsync(url, from.DirectoryPath);

    internal async Task OpenLinkAsync(string url, string? directory)
    {
        url = url.Trim().Trim('<', '>');
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            if (EelDitor.Core.Text.WebAddress.ForBrowser(url) is not { } address) { SetStatusMessage(Loc.T("Link.NotFound", url)); return; }
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true }); }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { SetStatusMessage(ex.Message); }
            return;
        }
        string path = url;
        int hash = path.IndexOf('#');
        string? anchor = hash >= 0 && hash + 1 < path.Length ? path[(hash + 1)..] : null;
        if (hash >= 0) path = path[..hash];
        if (path.Length == 0)
        {
            // A heading of this file (a table of contents).
            if (anchor is not null && _active is { } here) GoToHeading(here, anchor);
            return;
        }
        var resolved = EelDitor.App.Editor.ImageCache.Resolve(directory, path);
        // A link's address is hidden in the formatted text: before Windows connects to another computer (and offers it
        // the user's sign-in, already by looking whether the file is there), the user is asked.
        if (resolved is not null && EelDitor.App.Editor.ImageCache.ElsewhereOnTheNetwork(resolved, directory)
            && await Dialogs.Ask(this, AppInfo.Name, Loc.T("Link.OtherComputer", resolved), Loc.T("Button.Continue"), Loc.T("Button.Cancel")) != 0)
            return;
        if (resolved is { } full && File.Exists(full))
        {
            var (from, isNew) = (_active, _files.FindByPath(full) is null);
            var opened = await OpenFileByUserAsync(full);
            if (opened is not null && from is not null && isNew) PlaceTabAfter(from, opened);
            if (opened is not null && anchor is not null) GoToHeading(opened, anchor);
        }
        else SetStatusMessage(Loc.T("Link.NotFound", url));
    }

    /// <summary>
    /// Moves the caret to the heading a link's anchor names (GitHub's slug, <see cref="HeadingAnchors"/>), in a Markdown
    /// document shown in the editor; an anchor without a heading is said in the status bar.
    /// </summary>
    private void GoToHeading(EditorDocument doc, string anchor)
    {
        if (!doc.IsMarkdown || !ReferenceEquals(doc, _active) || _diffView is not null) return;
        var source = new DocumentLineSource(doc.Document);
        var model = _markdown?.Model ?? MarkdownDocument.Parse(source);
        if (HeadingAnchors.LineOf(source, model, anchor) is not int line)
        {
            SetStatusMessage(Loc.T("Link.HeadingNotFound", "#" + anchor));
            return;
        }
        GoToSourceLine(line);
    }

    private void ApplySyntax(EditorDocument doc)
    {
        SyncViewMode(doc);
        UpdateHexView();
        if (doc.IsHex)
        {
            _textMate.SetGrammar(null);
            doc.SyntaxName = "Hex";
            return;
        }
        // Large files open without highlighting; choosing "Display as" explicitly turns it on anyway.
        if (doc.IsMarkdown && (!doc.IsLarge || doc.SyntaxOverride == EditorDocument.MarkdownSyntax))
        {
            _textMate.SetGrammar(null);
            if (!_settings.MarkdownRaw) _markdown = CreateMarkdownView(doc);
            if (_cyrillicView is not null) ApplyCyrillicView(doc); // it keeps the Markdown view it formats with
            doc.SyntaxName = "Markdown";
            return;
        }
        // CSV: a table (aligned columns, a grid with word wrap, the cell editor); raw mode shows the text as it is.
        if (doc.IsCsv && (!doc.IsLarge || doc.SyntaxOverride == EditorDocument.CsvSyntax))
        {
            _textMate.SetGrammar(null);
            if (!_settings.MarkdownRaw) _markdown = CreateMarkdownView(doc);
            if (doc.CsvDelimiter == default)
                doc.CsvDelimiter = CsvDocument.DetectDelimiter(new DocumentLineSource(doc.Document), Path.GetExtension(doc.SyntaxPath));
            doc.SyntaxName = doc.CsvDelimiter switch { '\t' => "CSV (Tab)", var d => $"CSV ({d})" };
            return;
        }
        if (Uncoloured(doc)
            || doc.SyntaxOverride is null && string.IsNullOrEmpty(doc.SyntaxName) && doc.SyntaxPath is null)
        {
            _textMate.SetGrammar(null);
            if (string.IsNullOrEmpty(doc.SyntaxName) || doc.SyntaxOverride == EditorDocument.PlainTextSyntax) doc.SyntaxName = Loc.T("Syntax.PlainText");
            return;
        }
        _textMate.SetGrammar(GrammarScope(doc, out var syntaxName));
        doc.SyntaxName = syntaxName;
    }

    private string? GrammarScope(EditorDocument doc) => GrammarScope(doc, out _);

    /// <summary>
    /// Shown without syntax colouring: plain text chosen, or, unless a syntax is chosen with "Display as", a large file
    /// or one with a line too long to colour (<see cref="LongLines"/>).
    /// </summary>
    private static bool Uncoloured(EditorDocument doc) =>
        doc.SyntaxOverride == EditorDocument.PlainTextSyntax
        || doc.SyntaxOverride is null && (doc.IsLarge || LongLines.TooLongToColour(doc.Document));

    private string? GrammarScope(EditorDocument doc, out string syntaxName)
    {
        syntaxName = Loc.T("Syntax.PlainText");
        if (Uncoloured(doc)) return null;
        var lang = doc.SyntaxOverride is { } overrideId
            ? _textMateRegistry.GetAvailableLanguages().FirstOrDefault(l => l.Id == overrideId)
            // A file without an extension is plain text: looked up by "", it got a grammar that coloured words
            // such as "in" and "is" as keywords.
            : doc.SyntaxPath is not { } path || Path.GetExtension(path).Length == 0 ? null
            : _textMateRegistry.GetLanguageByExtension(Path.GetExtension(path));
        if (lang is null) return null;
        syntaxName = lang.Aliases?.FirstOrDefault() ?? lang.Id;
        return _textMateRegistry.GetScopeByLanguageId(lang.Id);
    }

    /// <summary>"Display as" for a document: a TextMate language id, plain text, Markdown, or null (by extension).</summary>
    internal void SetSyntax(EditorDocument doc, string? syntax)
    {
        // Between bytes and text the file is read again (unsaved changes are asked about).
        if ((syntax == EditorDocument.HexSyntax || syntax is null && doc.LooksBinary) != doc.IsHex)
        {
            SwitchViewAsync(doc, syntax).Watch();
            return;
        }
        Activate(doc);
        CloseCellEditor();
        doc.SyntaxOverride = syntax;
        RefreshView(doc);
    }

    /// <summary>Applies a document's changed view (syntax, hex or text) everywhere.</summary>
    private void RefreshView(EditorDocument doc)
    {
        doc.SyntaxName = "";
        _markdown?.Dispose();
        _markdown = null;
        ApplySyntax(doc);
        ApplyWordWrap();
        if (ReferenceEquals(doc, _secondaryDocument)) RefreshSecondarySyntax();
        SchedulePreview();
        UpdateStatus();
        UpdateInfoBar();
        UpdateTableTools();
        RefreshCommandStates();
        ScheduleSessionSave();
    }

    // ---------------------------------------------------------------- open files panel

    private bool _syncingTree;

    private void OnTreeSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingTree) return;
        if (FilesTree.SelectedItem is not EditorDocument doc) return;
        Activate(doc);
        // Chosen in Open files: a hidden confidential document is shown (as by its cover's link).
        RevealConfidential(doc);
    }

    private void OnTreeContainerPrepared(object? sender, Avalonia.Controls.ContainerPreparedEventArgs e)
    {
        // Nested items get their containers from the parent TreeViewItem, which raises its own event.
        if (e.Container is TreeViewItem nested)
        {
            nested.ContainerPrepared -= OnTreeContainerPrepared;
            nested.ContainerPrepared += OnTreeContainerPrepared;
        }
        if (e.Container is TreeViewItem item && item.DataContext is FileGroup group)
        {
            item.IsExpanded = group.IsExpanded;
            item.PropertyChanged += (_, pe) =>
            {
                if (pe.Property == TreeViewItem.IsExpandedProperty) _files.SetGroupExpanded(group, item.IsExpanded);
            };
        }
        if (e.Container is TreeViewItem fileItem && fileItem.DataContext is EditorDocument)
        {
            fileItem.ContextMenu = BuildFileContextMenu(() => fileItem.DataContext as EditorDocument);
            // The menu targets this row directly. Opening it must leave the main editor on its current file.
            fileItem.AddHandler(PointerPressedEvent, (_, pe) =>
            {
                if (pe.GetCurrentPoint(fileItem).Properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed)
                    pe.Handled = true;
            }, RoutingStrategies.Tunnel);
            fileItem.AddHandler(PointerReleasedEvent, (_, pe) =>
            {
                if (pe.InitialPressMouseButton == MouseButton.Middle && fileItem.DataContext is EditorDocument d)
                    CloseByUser(d);
            }, RoutingStrategies.Tunnel);
        }
        else if (e.Container is TreeViewItem groupItem && groupItem.DataContext is FileGroup)
        {
            groupItem.ContextMenu = BuildGroupContextMenu(groupItem);
        }
    }

    /// <summary>
    /// Avalonia's attached properties in which a control remembers an element that had the focus: a focus scope's last
    /// focused element and a Tab-once container's (the sidebar's tabs) last active one.
    /// </summary>
    private static readonly AvaloniaProperty[] RememberedFocusProperties =
        AvaloniaPropertyRegistry.Instance.GetRegisteredAttached(typeof(TabControl))
            .Where(p => p.Name is "FocusedElement" or "TabOnceActiveElement" && typeof(IInputElement).IsAssignableFrom(p.PropertyType))
            .ToArray();

    /// <summary>
    /// The sidebar remembers the element that last had the focus in it, also when it was the row of a file that is now
    /// closed and gone from the tree: through the row's data the closed document — the whole text, 120 MB for a 30 MB
    /// file — stayed in memory until something else in the sidebar got the focus (found with a heap dump). A remembered
    /// element that is no longer in the window is forgotten.
    /// </summary>
    private void ForgetRemovedFocus()
    {
        foreach (var holder in new Control[] { SideTabs, FilesTree, FilesTab })
            foreach (var property in RememberedFocusProperties)
                if (holder.GetValue(property) is Visual v && Avalonia.VisualTree.VisualExtensions.GetVisualRoot(v) is null)
                    holder.ClearValue(property);
    }

    private void SyncTreeSelection()
    {
        _syncingTree = true;
        // A temporary one is not listed; for an old version the file it is a version of is marked, when it is open.
        var shown = _active?.Version is { } old ? _files.FindByPath(old.FullPath) : _active;
        try { FilesTree.SelectedItem = shown is { Temporary: false } listed ? listed : null; }
        finally { _syncingTree = false; }
    }

    // ---------------------------------------------------------------- keyboard

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftAlt or Key.RightAlt) _altNotForMenu = e.KeyModifiers.HasFlag(KeyModifiers.Control); // AltGr
        if (e.Handled) return;
        if (_cellEditorHost is { } cellHost && e.Source is Visual source
            && cellHost.IsVisualAncestorOf(source) && e.Key is Key.Enter or Key.Escape)
            return;
        // Ctrl+Tab also on macOS, where Cmd+Tab is the system's.
        if (e.Key == Key.Tab && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            ShowSwitcher(backwards: e.KeyModifiers.HasFlag(KeyModifiers.Shift));
            e.Handled = true;
            return;
        }
        if (_switcher?.IsOpen == true && _switcher.HandleKey(e)) { e.Handled = true; return; }
        // Enter, Esc and Alt+letter belong to the find bar while it has the focus.
        if (_findBar is { IsVisible: true } && _findBar.IsFocusWithin && _findBar.HandleKey(e)) { e.Handled = true; return; }

        // Text boxes (filter, dialogs) keep their own editing keys.
        bool functionKey = e.Key is >= Key.F1 and <= Key.F24;
        if (e.Source is TextBox && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && !functionKey) return;
        if (e.Source is TextBox && e.Key is Key.A or Key.C or Key.V or Key.X or Key.Z or Key.Y or Key.Left or Key.Right or Key.Home or Key.End or Key.Back or Key.Delete) return;

        // While comparing, the commands that would act on the hidden main editor cannot run (AllowedWhileComparing):
        // their keys go to the focused diff editor.
        // In a text box (the find bar, the filter, a dialog) the commands that edit or move in the document's text do
        // not run: their keys belong to the box or do nothing (user's report: Ctrl+D in the find box duplicated a
        // line of the document behind it).
        if (_keyMap.Handle(e, e.Source is TextBox ? c => !ActsOnTheEditorsText(c.Id) : null))
        {
            e.Handled = true;
            if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) _altShortcutUsed = true;
        }
    }

    /// <summary>
    /// An Alt+key shortcut was handled while Alt is down. Releasing Alt then must not open the menu bar: Avalonia
    /// does that when Alt is pressed alone, and the handled key never reached it.
    /// </summary>
    private bool _altShortcutUsed;

    /// <summary>
    /// The next Alt release must not open the menu bar, which would take the keyboard from the text. Either the window
    /// lost the focus since Alt was last pressed in it: the release belongs to a switch between windows (Alt+Tab away
    /// pressed Alt here, Alt+Tab back releases it here; user's report: after a paste, Up went into the menu). Or Alt
    /// was pressed with Ctrl, which is what Windows makes of AltGr: released without a letter in fast typing, it moved
    /// the user to the File menu (user's report: the caret vanished).
    /// </summary>
    private bool _altNotForMenu;

    /// <summary>
    /// The commands that can run while the main editor is out of reach (<c>MainEditorOutOfReach</c>: a comparison over
    /// it, the keyboard in the secondary pane); the others edit or move in its text, which the user is not at. Those
    /// listed know the comparison (undo, the clipboard, the find bar act on its editor) or the pane (copy and select
    /// all act on it; cut, paste, undo refuse there and say why).
    /// </summary>
    /// <summary>
    /// The commands that edit or move in an editor's text: those that cannot run while comparing, the clipboard and
    /// undo (a text box has its own), and copying a side of a comparison to the other.
    /// </summary>
    private static bool ActsOnTheEditorsText(string id) =>
        !AllowedWhileComparing(id) || id.StartsWith("edit.", StringComparison.Ordinal) || id.StartsWith("diff.copy", StringComparison.Ordinal);

    private static bool AllowedWhileComparing(string id) =>
        id is "edit.undo" or "edit.redo" or "edit.copy" or "edit.cut" or "edit.paste" or "edit.pastePlain" or "edit.selectAll" ||
        !(id.StartsWith("edit.", StringComparison.Ordinal)
          || id.StartsWith("md.", StringComparison.Ordinal)
          || id.StartsWith("csv.", StringComparison.Ordinal)
          || id.StartsWith("wrap.", StringComparison.Ordinal)
          || id.StartsWith("conflict.", StringComparison.Ordinal)
          || (id.StartsWith("search.", StringComparison.Ordinal) && id is not ("search.find" or "search.replace" or "search.next" or "search.prev"
              or "search.nextSelected" or "search.prevSelected" or "search.findInFiles" or "search.replaceInFiles" or "search.nextResult" or "search.prevResult")));

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftCtrl or Key.RightCtrl && _switcher?.IsOpen == true) _switcher.Commit();
        if (e.Key is Key.LeftAlt or Key.RightAlt && _altNotForMenu)
        {
            // Not handled here: Avalonia must see the release to forget its Alt, or the next Alt pressed alone would
            // be ignored. The menu bar it opens is closed at once, and the focus goes back.
            _altNotForMenu = false;
            var restore = FocusManager?.GetFocusedElement();
            Dispatcher.UIThread.Post(() =>
            {
                if (!MainMenu.IsOpen) return;
                MainMenu.Close();
                restore?.Focus();
            });
        }
        if (e.Key is Key.LeftAlt or Key.RightAlt && _altShortcutUsed)
        {
            _altShortcutUsed = false;
            e.Handled = true;
        }
    }

    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (_markdown is null || e.Handled) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool plain = (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None;
        if (e.KeyModifiers == KeyModifiers.Shift && e.Key is Key.Left or Key.Right or Key.Up or Key.Down
            && _markdown.GridSelection.ExtendWithArrow(e.Key))
        {
            e.Handled = true;
            return;
        }
        // On a table drawn as a grid: the arrows go from cell to cell, Enter edits the current cell, Backspace clears
        // it and edits it.
        if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Enter or Key.Back
            && HandleGridKey(e.Key))
        {
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.Tab when plain:
                if (MarkdownCommands.HandleTab(Editor, _markdown, shift)) e.Handled = true;
                break;
            case Key.Left when plain:
            case Key.Right when plain:
                if (MarkdownCommands.HandleHorizontalMove(Editor, _markdown, e.Key == Key.Right, shift)) e.Handled = true;
                break;
            case Key.Back when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift:
            case Key.Delete when e.KeyModifiers == KeyModifiers.None:
                if ((e.Key == Key.Delete && ClearSelectedCells())
                    || MarkdownCommands.HandleDelete(Editor, _markdown, e.Key == Key.Back)) e.Handled = true;
                break;
            // Ctrl+Backspace / Ctrl+Delete: the shown word (AvaloniaEdit took a hidden "**" for a word).
            case Key.Back when e.KeyModifiers == Shortcuts.Word:
            case Key.Delete when e.KeyModifiers == Shortcuts.Word:
                if (MarkdownCommands.HandleDeleteWord(Editor, _markdown, e.Key == Key.Back)) e.Handled = true;
                break;
            case Key.Enter when plain:
                // In a list: the next item (renumbered), or Shift+Enter for a line inside the item.
                if (MarkdownCommands.HandleListEnter(Editor, _markdown, shift)) { e.Handled = true; Editor.TextArea.Caret.BringCaretToView(); }
                break;
        }
    }

    // ---------------------------------------------------------------- status bar

    private void UpdateTitle()
    {
        string name = _active is null ? "" : (_active.FilePath ?? _active.FileName);
        // A window for a folder, a solution or a repository names it instead of the file (which the header above the text
        // names): the windows of the program are told apart.
        Title = CompareTitle is { } compared ? compared
            : WindowTarget is { } target ? TargetTitle(target)
            : _active is null ? AppInfo.Name : $"{AppInfo.Name} — {(_active.IsDirty ? "● " : "")}{name}";
        UpdateDocumentHeader();
    }

    private void UpdateStatus()
    {
        if (_active is { IsHex: true })
        {
            UpdateHexStatus();
            UpdateParagraphTools();
            StatusLongest.IsVisible = StatusLongestSep.IsVisible = false;
            return;
        }
        StatusTextFile.IsVisible = true;
        UpdateCaretStatus();
        UpdateLengthStatus();
        UpdateCsvStatus();
        if (_active is null)
        {
            StatusType.Content = "";
            StatusEol.Content = StatusEncoding.Content = StatusIndent.Content = "";
            StatusType.Content = "";
            return;
        }
        StatusType.Content = _active.SyntaxName;
        StatusMdView.IsVisible = StatusMdSep.IsVisible = _active is { IsMarkdown: true, IsLarge: false } or { IsCsv: true, IsLarge: false };
        if (!_active.IsCsv) StatusMdView.Content = Loc.T(_settings.MarkdownRaw ? "Status.MdPlain" : "Status.MdFormatted");
        StatusEol.Content = _active.EolMixed ? $"{Loc.T("Status.Mixed")} ({_active.Eol.ShortName()})" : _active.Eol.DisplayName();
        StatusEncoding.Content = _active.Encoding.DisplayName + (_active.IsLossyDecode ? " ⚠" : "");
        UpdateParagraphTools();
        StatusIndent.Content = Editor.Options.ConvertTabsToSpaces
            ? Loc.T("Status.Spaces", Editor.Options.IndentationSize)
            : Loc.T("Status.Tabs", Editor.Options.IndentationSize);
    }

    private void UpdateLengthStatus()
    {
        if (_active is { IsHex: true })
        {
            UpdateHexStatus();
            UpdateTitle();
            return;
        }
        var d = Editor.Document;
        StatusLength.Text = Loc.T("Status.Length", d.TextLength.ToString("N0"), d.LineCount.ToString("N0"));
        if (_active is not null) UpdateTitle();
    }

    private void UpdateCaretStatus()
    {
        if (_active is { IsHex: true })
        {
            UpdateHexStatus();
            return;
        }
        var area = Editor.TextArea;
        var caret = area.Caret;
        int selChars = 0, selLines = 0;
        // While another document is being shown, AvaloniaEdit moves the caret before it clears the old selection: its
        // offsets still belong to the old document. Reading them threw inside AvaloniaEdit's document switch, which was
        // left half done (the old selection drawn over the new document failed every frame: the window stood still).
        if (!area.Selection.IsEmpty && area.Selection.SurroundingSegment.EndOffset <= Editor.Document.TextLength)
        {
            selChars = area.Selection.Segments.Sum(s => s.Length);
            var seg = area.Selection.SurroundingSegment;
            selLines = Editor.Document.GetLineByOffset(seg.EndOffset).LineNumber - Editor.Document.GetLineByOffset(seg.Offset).LineNumber + 1;
        }
        StatusPosition.Text = Loc.T("Status.Position", caret.Line, caret.Column, selChars, selLines);
        StatusInsert.Text = area.OverstrikeMode ? "OVR" : "INS";
        // A heading's level is not visible in the formatted view (its "##" is hidden): it is shown here.
        int level = Editor.Document == _emptyDocument ? 0 : HeadingLevelAtCaret;
        StatusHeading.IsVisible = StatusHeadingSep.IsVisible = level > 0;
        if (level > 0) StatusHeading.Text = Loc.T("Menu.Md.H" + Math.Min(level, 6));
    }

    /// <summary>
    /// An unexpected error: a dialog with details to send (<see cref="ErrorDialog"/>), else the status bar. Not at once: the
    /// error may come in the middle of drawing or of a pointer event.
    /// </summary>
    internal void ReportError(Exception ex) => Dispatcher.UIThread.Post(() =>
    {
        if (!ErrorDialog.Show(this, ex)) SetStatusMessage(Loc.T("Error.Unexpected", ex.GetType().Name, ex.Message, ErrorLog.FilePath));
    });

    private void SetStatusMessage(string text)
    {
        StatusMessage.Text = text;
        _statusTimer?.Dispose();
        _statusTimer = DispatcherTimer.RunOnce(() => StatusMessage.Text = "", TimeSpan.FromSeconds(6));
    }

    private IDisposable? _statusTimer;

    /// <summary>What takes longer than this is said to be going on; shorter, a sign would only blink.</summary>
    internal static readonly TimeSpan BusyAfter = TimeSpan.FromMilliseconds(300);

    private int _busy;

    /// <summary>
    /// While something asked for is being read (from the disk, git, a server) and the old view stays: after a moment the status
    /// bar and the pointer say so, until the result is disposed.
    /// </summary>
    internal IDisposable Busy() => new BusySign(this);

    private sealed class BusySign : IDisposable
    {
        private readonly MainWindow _window;
        private readonly IDisposable _timer;
        private bool _shown;

        public BusySign(MainWindow window)
        {
            _window = window;
            _timer = DispatcherTimer.RunOnce(() => { _shown = true; window.ShowBusy(+1); }, BusyAfter);
        }

        public void Dispose()
        {
            _timer.Dispose();
            if (_shown) _window.ShowBusy(-1);
            _shown = false;
        }
    }

    private void ShowBusy(int change)
    {
        _busy += change;
        StatusBusy.IsVisible = _busy > 0;
        Cursor = _busy > 0 ? new Cursor(StandardCursorType.AppStarting) : null;
    }

    // ---------------------------------------------------------------- info bar

    private void UpdateInfoBar()
    {
        InfoBarButtons.Children.Clear();
        var d = _active;
        if (d is null) { InfoBar.IsVisible = false; return; }

        void Button(string label, Action action, string? tip = null)
        {
            var b = new Button { Content = label, Padding = new Thickness(10, 2), FontSize = 12 };
            b.Click += (_, _) => action();
            if (tip is not null) ToolTip.SetTip(b, tip);
            InfoBarButtons.Children.Add(b);
        }

        if (d.Version is { } old)
        {
            var commit = old.Commit;
            InfoBarText.Text = Loc.T("Info.OldVersion", commit.ShortHash, commit.Date.LocalDateTime.ToString("yyyy-MM-dd HH:mm"), commit.Subject);
            Button(Loc.T("Git.LogShowChanges"), () => ShowVersionChangesAsync(d, old).Watch());
            if (_files.FindByPath(old.FullPath) is not null || File.Exists(old.FullPath))
                Button(Loc.T("Git.LogCompareWorking"), () => CompareVersionWithCurrentAsync(old).Watch());
            Button(Loc.T("Button.Close"), () => CloseByUser(d));
        }
        else if (d.DiskState == DiskState.ChangedOnDisk)
        {
            // Whether a merge is simple or ends in conflicts is said before the button is pressed.
            bool mergeable = CanMerge(d);
            int? conflicts = mergeable ? PreviewMerge(d) : null;
            InfoBarText.Text = conflicts switch
            {
                0 => Loc.T("Info.ChangedMergeClean"),
                > 0 => "⚠ " + Loc.T("Info.ChangedMergeConflicts", conflicts),
                // Without automatic reloading a file with no edits gets this bar too: it must not claim unsaved changes.
                _ => Loc.T(d.IsDirty ? "Info.ChangedOnDisk" : "Info.ChangedOnDiskUnmodified"),
            };
            Button(Loc.T("Info.Reload"), () => ReloadAsync(d, null).Watch());
            if (mergeable)
                Button(conflicts > 0 ? "⚠ " + Loc.T("Info.MergeConflicts") : Loc.T("Info.Merge"), () => MergeWithDiskAsync(d).Watch(), Loc.T("Info.MergeTip"));
            // In the comparison with the disk already: the button would only open it again.
            if (!_diskComparison) Button(Loc.T("Info.Compare"), () => CompareWithDiskAsync(d).Watch());
            Button(Loc.T("Info.DiscardDisk"), () => DiscardDiskChangesAsync(d).Watch());
        }
        else if (d.DiskState == DiskState.Deleted)
        {
            InfoBarText.Text = Loc.T("Info.Deleted");
            Button(Loc.T("Info.KeepMine"), () => { d.DiskState = DiskState.Normal; d.MetadataDirty = true; UpdateInfoBar(); });
            Button(Loc.T("Menu.File.Close"), () => CloseDocumentAsync(d, force: true).Watch());
        }
        else if (d.IsHex)
        {
            // The remaining notices are about text (decoding, line endings, CSV rows): bytes have none of that.
            InfoBar.IsVisible = false;
            return;
        }
        else if (d.LooksBinary)
        {
            InfoBarText.Text = Loc.T("Info.Binary");
            Button(Loc.T("Info.ShowHex"), () => SwitchViewAsync(d, EditorDocument.HexSyntax).Watch());
            Button(Loc.T("Info.Dismiss"), () => { d.LooksBinary = false; UpdateInfoBar(); });
        }
        else if (d.IsLossyDecode)
        {
            InfoBarText.Text = Loc.T("Info.Lossy", d.Encoding.DisplayName);
            Button(Loc.T("Info.ReopenAs"), () => ShowEncodingMenu(InfoBarButtons.Children[0] as Control ?? InfoBar, reopen: true));
            Button(Loc.T("Info.Dismiss"), () => { d.IsLossyDecode = false; UpdateInfoBar(); });
        }
        else if (d.EolMixed && !d.EolMixedAccepted)
        {
            InfoBarText.Text = Loc.T("Info.MixedEol", d.Eol.ShortName());
            Button(Loc.T("Info.Unify", d.Eol.ShortName()), () => ConvertEol(d.Eol));
            Button(Loc.T("Info.Leave"), () => { d.EolMixedAccepted = true; UpdateInfoBar(); UpdateStatus(); });
        }
        else if (d.ReflowNotice is { } notice)
        {
            InfoBarText.Text = notice;
            if (d.FilePath is not null)
                Button(Loc.T("Info.ShowWordDiff"), () => { d.ReflowNotice = null; _settings.DiffWordMode = true; UpdateInfoBar(); CompareWithDiskAsync(d).Watch(); });
            Button(Loc.T("Info.Ok"), () => { d.ReflowNotice = null; UpdateInfoBar(); });
        }
        else if (!d.CsvNoticeDismissed && _markdown is { Csv: not null } csvView && CsvNotice(csvView) is { } csv)
        {
            InfoBarText.Text = csv.Text;
            if (csv.OpenQuoteLine is int quoteLine)
                Button(Loc.T("Csv.GoToLine"), () => GoToCsvLine(quoteLine, null));
            else
            {
                Button(Loc.T("Csv.NextRow"), NextIrregularCsvRow);
                if (csv.Repairable) Button(Loc.T("Csv.Repair"), RepairCsv, Loc.T("Csv.RepairTip"));
            }
            Button(Loc.T("Info.Leave"), () => { d.CsvNoticeDismissed = true; UpdateInfoBar(); });
        }
        else
        {
            InfoBar.IsVisible = false;
            return;
        }
        InfoBar.IsVisible = true;
    }

    // ---------------------------------------------------------------- drag & drop

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetFiles() is { Length: > 0 }) e.DragEffects = DragDropEffects.Copy;
    }

    /// <summary>
    /// Text dragged within the formatted Markdown document is moved (copied with Ctrl) as Cut and Paste move it,
    /// not as AvaloniaEdit's raw move, which left a lone hidden "**" showing on both sides. The drop tells the drag
    /// source "copied", so the source does not delete the selection again. A drag from elsewhere (its text is not
    /// the editor's selection) is left to the editor.
    /// </summary>
    private void OnTextDrop(object? sender, DragEventArgs e)
    {
        if (_markdown is not { } view || _diffView is not null || Editor.IsReadOnly || Editor.SelectionLength == 0
            || Editor.TextArea.Selection is AvaloniaEdit.Editing.RectangleSelection || e.DataTransfer.TryGetText() is not { } dragged
            || TextUtilities.NormalizeNewLines(dragged, "\n") != TextUtilities.NormalizeNewLines(Editor.SelectedText, "\n")
            || Editor.GetPositionFromPoint(e.GetPosition(Editor)) is not { } position) return;
        var doc = Editor.Document;
        // A table drawn as a grid is edited through its cells.
        if (view.TablesAsGrid && (view.Model.TableAtLine(position.Line - 1) is not null
            || view.Model.TableAtLine(doc.GetLineByOffset(Editor.SelectionStart).LineNumber - 1) is not null)) return;
        e.Handled = true;
        e.DragEffects = DragDropEffects.Copy;
        MarkdownCommands.MoveSelection(Editor, view, doc.GetOffset(position.Location), copy: e.KeyModifiers.HasFlag(Shortcuts.Word));
        Editor.Focus();
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetFiles() is not { } items) return;
        e.Handled = true;
        var dropped = items.Select(i => i.TryGetLocalPath()).OfType<string>().ToList();
        var paths = dropped.Where(File.Exists).ToList();
        foreach (var path in DropImages(paths, e.GetPosition(Editor))) await OpenFileByUserAsync(path);
        OpenDroppedFolders(dropped);
    }

    /// <summary>A dropped folder: a window of its own with its tree, not its files in this one (user's decision).</summary>
    internal static void OpenDroppedFolders(IEnumerable<string> dropped)
    {
        foreach (var folder in dropped.Where(Directory.Exists)) StartSolutionWindow(folder);
    }

    /// <summary>
    /// Images dropped onto the text are inserted where they were dropped: ![name](path) in Markdown, &lt;img&gt; in
    /// HTML, the path in other text and source code (not in a CSV table). Returns the files to open: the others, or
    /// all when the drop is not on an editable text. (IsPointerOver is not set while dragging from Explorer, so the
    /// drop point decides; with it an image dropped onto a Markdown document was opened as a binary file.)
    /// </summary>
    internal List<string> DropImages(List<string> paths, Point at)
    {
        if (_diffView is not null || _active is not { IsCsv: false } doc || Editor.IsReadOnly || !Editor.IsEffectivelyVisible
            || !new Rect(Editor.Bounds.Size).Contains(at)
            || paths.Where(MarkdownCommands.IsImageFile).ToList() is not { Count: > 0 } images) return paths;
        var kind = doc.IsMarkdown ? MarkdownCommands.ImageReference.Markdown
            : MarkdownCommands.IsHtmlFile(doc.SyntaxPath) ? MarkdownCommands.ImageReference.Html
            : MarkdownCommands.ImageReference.Path;
        int offset = Editor.GetPositionFromPoint(at) is { } pos ? Editor.Document.GetOffset(pos.Location) : Editor.CaretOffset;
        MarkdownCommands.InsertImages(Editor, doc.DirectoryPath, images, offset, kind);
        Editor.Focus();
        return paths.Except(images).ToList();
    }

    /// <summary>Markdown → Insert image: picks image files and inserts them at the caret.</summary>
    private async Task InsertImageAsync()
    {
        if (_active is not { IsMarkdown: true } md || Editor.IsReadOnly) return;
        var start = md.DirectoryPath is { Length: > 0 } dir ? await StorageProvider.TryGetFolderFromPathAsync(dir) : null;
        var result = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Loc.T("Menu.Md.Image"),
            AllowMultiple = true,
            SuggestedStartLocation = start,
            FileTypeFilter =
            [
                new FilePickerFileType(Loc.T("Image.Files")) { Patterns = EelDitor.App.Editor.MarkdownCommands.ImageExtensions.Select(x => "*" + x).ToArray() },
                FilePickerFileTypes.All,
            ],
        });
        var images = result.Select(f => f.TryGetLocalPath()).OfType<string>().ToList();
        MarkdownCommands.InsertImages(Editor, md.DirectoryPath, images, Editor.CaretOffset);
        Editor.Focus();
    }

    // ---------------------------------------------------------------- closing

    /// <summary>
    /// Closing the window does not ask about unsaved documents (as in Notepad++): they are backed up and come back,
    /// still unsaved, at the next start. It happens at once, without a dialog, so a Windows restart or log-off (and
    /// an installer closing the program) is never held up. Only a document whose backup could not be written is
    /// asked about. Closing one file (Ctrl+W, ✕) still asks.
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (_closingConfirmed) { base.OnClosing(e); return; }
        // A window that remembers nothing asks (no later start would show its backups where the user looks for them); not
        // when the system goes down, which does not wait for an answer.
        bool asks = _backups is null || (_remembersNothing && e.CloseReason != WindowCloseReason.OSShutdown);
        var unprotected = asks ? _files.Documents.Where(d => d.NeedsBackup).ToList() : _backups!.WriteAllNow(_files.Documents.ToList());
        if (unprotected.Count > 0)
        {
            e.Cancel = true;
            CloseAskingAsync(unprotected).Watch();
            return;
        }
        FinishClosing();
        base.OnClosing(e);
    }

    private async Task CloseAskingAsync(List<EditorDocument> unprotected)
    {
        foreach (var d in unprotected)
        {
            Activate(d);
            if (!await ConfirmCloseAsync(d)) return;
            _backups?.Forget(d); // saved or discarded: an older backup must not bring it back
        }
        FinishClosing();
        Close();
    }

    private void FinishClosing()
    {
        SaveSession();
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            // Also the position: a window snapped to one half of the screen comes back there.
            _settings.WindowWidth = Width;
            _settings.WindowHeight = Height;
            _settings.WindowX = Position.X;
            _settings.WindowY = Position.Y;
        }
        _settings.SidebarCollapsed = SidebarCollapsed;
        _settings.SidebarWidth = SidebarCollapsed ? _sidebarWidthBeforeHide : MainGrid.ColumnDefinitions[0].ActualWidth;
        SavePreviewSplit();
        SettingsStore.Save(_settings);
        _monitor.Dispose();
        _backups?.Dispose();
        _closingConfirmed = true;
    }
}
