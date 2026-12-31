using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit;
using AvaloniaEdit.TextMate;
using EelDitor.App.Documents;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using TextMateSharp.Grammars;

namespace EelDitor.App.Views;

public partial class MainWindow
{
    private const double PaneMinimum = 200;
    private const double SplitterSize = 4;
    private Size _windowMinimumWithoutSplit;
    private EditorDocument? _secondaryDocument;
    private TextEditor? _secondaryEditor;
    private DocumentPaneHeader? _secondaryHeader;
    private MarkdownView? _secondaryMarkdown;
    private CyrillicViewGenerator? _secondaryCyrillic;
    private WhitespaceMarks? _secondaryMarks;
    private SyntaxColouring? _secondaryTextMate;

    internal TextEditor? SecondaryEditor => _secondaryEditor;
    private bool SplitVisible => PreviewVisible || _secondaryEditor is not null;

    private void SetSplitStacked(bool stacked)
    {
        if (_settings.SplitStacked == stacked) return;
        SavePreviewSplit();
        _settings.SplitStacked = stacked;
        ApplySplitLayout();
        RefreshCommandStates();
    }

    private void ApplySplitLayout()
    {
        bool stacked = _settings.SplitStacked;
        bool split = SplitVisible;
        double available = Math.Max(2 * PaneMinimum, EditorArea.Bounds.Width - SplitterSize);
        if (EditorArea.Bounds.Width <= 0)
            available = Math.Max(2 * PaneMinimum,
                Width - MainGrid.ColumnDefinitions[0].Width.Value - MainGrid.ColumnDefinitions[1].Width.Value - SplitterSize);
        double fraction = Math.Clamp(_settings.PreviewFraction
            ?? (stacked ? 0.5 : Math.Clamp(_settings.PreviewWidth, PaneMinimum, available - PaneMinimum) / available), 0.01, 0.99);
        var primary = new GridLength(1 - fraction, GridUnitType.Star);
        var secondary = new GridLength(fraction, GridUnitType.Star);

        var columns = EditorArea.ColumnDefinitions;
        bool across = split && !stacked;
        columns[0].MinWidth = columns[2].MinWidth = across ? PaneMinimum : 0;
        columns[0].Width = across ? primary : GridLength.Star;
        columns[1].Width = new GridLength(across ? SplitterSize : 0);
        columns[2].Width = across ? secondary : new GridLength(0);

        var rows = EditorArea.RowDefinitions;
        bool down = split && stacked;
        rows[0].MinHeight = rows[2].MinHeight = down ? PaneMinimum : 0;
        rows[0].Height = down ? primary : GridLength.Star;
        rows[1].Height = new GridLength(down ? SplitterSize : 0);
        rows[2].Height = down ? secondary : new GridLength(0);

        Grid.SetColumn(PreviewSplitter, stacked ? 0 : 1);
        Grid.SetColumn(PreviewHost, stacked ? 0 : 2);
        Grid.SetRow(PreviewSplitter, stacked ? 1 : 0);
        Grid.SetRow(PreviewHost, stacked ? 2 : 0);
        // The cover of a hidden confidential document in that pane goes where the pane is.
        Grid.SetColumn(PreviewConfidentialCover, stacked ? 0 : 2);
        Grid.SetRow(PreviewConfidentialCover, stacked ? 2 : 0);
        PreviewSplitter.ResizeDirection = stacked ? GridResizeDirection.Rows : GridResizeDirection.Columns;
        PreviewSplitter.IsVisible = split;
        UpdateSplitMinimum();
        UpdateConfidentialCover();
    }

    private void UpdateSplitMinimum()
    {
        var columns = MainGrid.ColumnDefinitions;
        bool stacked = _settings.SplitStacked;
        columns[2].MinWidth = SplitVisible && !stacked ? 2 * PaneMinimum + SplitterSize : 0;
        MinWidth = Math.Max(_windowMinimumWithoutSplit.Width, columns[0].Width.Value + columns[1].Width.Value + columns[2].MinWidth);
        // Add enough height for the second editor while keeping the original allowance for window chrome.
        MinHeight = SplitVisible && stacked ? _windowMinimumWithoutSplit.Height + PaneMinimum + SplitterSize : _windowMinimumWithoutSplit.Height;
        if (SplitVisible && WindowState == WindowState.Normal)
        {
            if (Width < MinWidth) Width = MinWidth;
            if (Height < MinHeight) Height = MinHeight;
        }
    }

    private void SavePreviewSplit()
    {
        if (!SplitVisible) return;
        var (first, last) = _settings.SplitStacked
            ? (EditorArea.RowDefinitions[0].Height, EditorArea.RowDefinitions[2].Height)
            : (EditorArea.ColumnDefinitions[0].Width, EditorArea.ColumnDefinitions[2].Width);
        if (first.Value + last.Value > 0) _settings.PreviewFraction = last.Value / (first.Value + last.Value);
    }

    private void ToggleSecondaryPane()
    {
        if (_secondaryEditor is not null) CloseSecondaryPane();
        else if ((_secondaryDocument ?? _active) is { } doc) OpenSecondaryPane(doc);
    }

    /// <summary>The keyboard is in the read-only secondary pane: the main editor is out of its reach (see <see cref="MainEditorOutOfReach"/>).</summary>
    private bool KeyboardInSecondaryPane => _secondaryEditor is { IsKeyboardFocusWithin: true };

    /// <summary>
    /// With the keyboard in the read-only secondary pane, Paste, Cut, Undo and Redo went to the main editor, out of
    /// sight: they are refused there, and the status bar says why.
    /// </summary>
    private bool RefuseInSecondaryPane()
    {
        if (!KeyboardInSecondaryPane) return false;
        SetStatusMessage(Loc.T("Pane.ReadOnlyTyping"));
        return true;
    }

    internal void OpenSecondaryPane(EditorDocument doc)
    {
        if (_secondaryEditor is not null && ReferenceEquals(doc, _secondaryDocument)) return;
        if (doc.IsHex) { SetStatusMessage(Loc.T("Hex.NoSecondary")); return; }
        CloseDiff();
        SetPreviewVisible(false);
        if (_secondaryEditor is null)
        {
            var editor = _secondaryEditor = new TextEditor
            {
                IsReadOnly = true,
                Padding = Editor.Padding,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Visible,
            };
            EditorScroll.KeepOnText(editor);
            LineNumbers.Use(editor);
            LongLineCut.Attach(editor);
            SymbolWeight.Install(editor.TextArea.TextView);
            _secondaryMarks = new WhitespaceMarks(editor);
            _secondaryTextMate = new SyntaxColouring(editor, _textMateRegistry);
            editor.AddHandler(PointerWheelChangedEvent, (_, e) =>
            {
                if (!Shortcuts.HasCommand(e.KeyModifiers) || e.Delta.Y == 0) return;
                Zoom(e.Delta.Y > 0 ? 1 : -1);
                e.Handled = true;
            }, RoutingStrategies.Tunnel);
            // Typing into the read-only pane did nothing, without a word why: the status bar says so.
            editor.TextArea.AddHandler(TextInputEvent, (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Text)) SetStatusMessage(Loc.T("Pane.ReadOnlyTyping"));
            }, RoutingStrategies.Tunnel);
            editor.TextArea.AddHandler(KeyDownEvent, (_, e) =>
            {
                bool ctrl = e.KeyModifiers.HasFlag(Shortcuts.Command);
                if (e.Key is Key.Back or Key.Delete or Key.Enter && !ctrl || ctrl && e.Key is Key.V or Key.X)
                    SetStatusMessage(Loc.T("Pane.ReadOnlyTyping"));
            }, RoutingStrategies.Tunnel, handledEventsToo: true);
            // Which commands can run depends on where the keyboard is (MainEditorOutOfReach).
            editor.TextArea.GotFocus += (_, _) => RefreshCommandStates();
            editor.TextArea.LostFocus += (_, _) => RefreshCommandStates();
            var header = _secondaryHeader = new DocumentPaneHeader();
            header.ShowReadOnlyIndicator();
            header.CloseButton.Click += (_, _) => CloseSecondaryPane();
            var panel = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            panel.Children.Add(header);
            panel.Children.Add(editor);
            PreviewHost.Child = panel;
        }
        BindSecondaryDocument(doc);
        ApplySecondaryPalette();
        ApplySplitLayout();
        RefreshCommandStates();
    }

    private void BindSecondaryDocument(EditorDocument doc)
    {
        DisposeSecondaryRendering();
        _secondaryDocument = doc;
        _secondaryTextMate?.SetGrammar(null); // see Activate: the next document's model must not start with this grammar
        _secondaryEditor!.Document = doc.Document;
        UpdateSecondaryTitle();
        SyncSecondaryOptions();
        RefreshSecondarySyntax();
    }

    private void UpdateSecondaryTitle()
    {
        _secondaryHeader?.ShowDocument(_secondaryDocument);
    }

    private void DisposeSecondaryRendering()
    {
        _secondaryCyrillic?.Dispose();
        _secondaryCyrillic = null;
        _secondaryMarkdown?.Dispose();
        _secondaryMarkdown = null;
    }

    private void RefreshSecondarySyntax()
    {
        if (_secondaryEditor is not { } editor || _secondaryDocument is not { } doc) return;
        DisposeSecondaryRendering();
        bool markdown = doc.IsMarkdown && (!doc.IsLarge || doc.SyntaxOverride == EditorDocument.MarkdownSyntax);
        _secondaryTextMate!.SetGrammar(markdown ? null : GrammarScope(doc));
        if (markdown && !_settings.MarkdownRaw)
            _secondaryMarkdown = new MarkdownView(editor, doc.Document, Palette, doc.DirectoryPath);
        if (doc.CyrillicView is { } id)
            _secondaryCyrillic = new CyrillicViewGenerator(id, editor.TextArea, _secondaryMarkdown);
        editor.TextArea.TextView.Redraw();
    }

    private void ApplySecondaryPalette()
    {
        if (_secondaryEditor is not { } editor) return;
        var palette = Palette;
        var theme = palette == EditorPalette.Light ? ThemeName.LightPlus : ThemeName.DarkPlus;
        _secondaryTextMate!.SetTheme(_textMateRegistry.LoadTheme(theme));
        palette.ApplyEditorBackground(editor);
        editor.Foreground = palette.Foreground;
        editor.LineNumbersForeground = palette.LineNumbers;
        editor.TextArea.SelectionBrush = palette.Selection;
        editor.TextArea.TextView.CurrentLineBackground = palette.CurrentLine;
        editor.TextArea.TextView.CurrentLineBorder = new Pen(palette.CurrentLine);
        _secondaryMarks!.Brush = palette.Whitespace;
        if (_secondaryMarkdown is not null) _secondaryMarkdown.Palette = palette;
    }

    private void SyncSecondaryOptions()
    {
        if (_secondaryEditor is not { } editor) return;
        editor.FontFamily = Editor.FontFamily;
        editor.FontSize = Editor.FontSize;
        editor.ShowLineNumbers = Editor.ShowLineNumbers;
        editor.WordWrap = _settings.WordWrap && _secondaryDocument?.IsLarge != true;
        editor.Options.IndentationSize = Editor.Options.IndentationSize;
        editor.Options.ConvertTabsToSpaces = Editor.Options.ConvertTabsToSpaces;
        editor.Options.AllowScrollBelowDocument = Editor.Options.AllowScrollBelowDocument;
        editor.Options.EnableRectangularSelection = Editor.Options.EnableRectangularSelection;
        editor.Options.CutCopyWholeLine = Editor.Options.CutCopyWholeLine;
        editor.Options.EnableHyperlinks = false;
        editor.Options.EnableEmailHyperlinks = false;
        if (_secondaryMarkdown is not null) _secondaryMarkdown.SetCurrentLineHighlight(_settings.HighlightCurrentLine);
        else editor.Options.HighlightCurrentLine = _settings.HighlightCurrentLine;
        _secondaryMarks!.Spaces = _settings.ShowSpacesAndTabs;
        _secondaryMarks.LineEnds = _settings.ShowEndOfLine;
        ApplyLineNumberFont(editor);
    }

    private void CloseSecondaryPane()
    {
        if (_secondaryEditor is null) return;
        bool restoreFocus = _secondaryEditor.IsKeyboardFocusWithin;
        SavePreviewSplit();
        DisposeSecondaryRendering();
        _secondaryTextMate?.Dispose();
        _secondaryTextMate = null;
        _secondaryMarks = null;
        _secondaryEditor.Document = new AvaloniaEdit.Document.TextDocument();
        _secondaryEditor = null;
        _secondaryHeader = null;
        PreviewHost.Child = _preview;
        ApplySplitLayout();
        RefreshCommandStates();
        if (restoreFocus) Editor.Focus();
    }

    private void SwapSplitEditors()
    {
        if (_active is not { } main || _secondaryDocument is not { } other || _secondaryEditor is not { } secondary) return;
        // The caret, the selection (its anchor) and the scrolling of each pane go with its document.
        static (int Caret, int Anchor, double X, double Y) Position(TextEditor e) =>
            (e.CaretOffset, e.SelectionLength == 0 ? e.CaretOffset
                : e.CaretOffset == e.SelectionStart ? e.SelectionStart + e.SelectionLength : e.SelectionStart,
             e.HorizontalOffset, e.VerticalOffset);
        var primaryPosition = Position(Editor);
        var secondaryPosition = Position(secondary);
        if (!ReferenceEquals(main, other))
        {
            Activate(other);
            BindSecondaryDocument(main);
        }
        void Restore(TextEditor editor, (int Caret, int Anchor, double X, double Y) position)
        {
            int length = editor.Document.TextLength;
            int caret = Math.Clamp(position.Caret, 0, length), anchor = Math.Clamp(position.Anchor, 0, length);
            editor.CaretOffset = caret;
            if (anchor != caret) editor.TextArea.Selection = AvaloniaEdit.Editing.Selection.Create(editor.TextArea, anchor, caret);
            else editor.TextArea.ClearSelection();
            editor.SetHorizontalOffset(position.X);
            editor.SetVerticalOffset(position.Y);
        }
        Editor.Focus();
        Editor.CaretOffset = Math.Clamp(secondaryPosition.Caret, 0, Editor.Document.TextLength);
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_active, other) || !ReferenceEquals(_secondaryDocument, main) || _secondaryEditor != secondary) return;
            Restore(Editor, secondaryPosition);
            Restore(secondary, primaryPosition);
        }, DispatcherPriority.Background);
    }
}
