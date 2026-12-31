using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using EelDitor.App.Services;
using EelDitor.Core.Search;

namespace EelDitor.App.Views;

public enum SearchScope { Document, Selection, OpenDocuments }

/// <summary>
/// Quick find / replace bar over the top-right corner of the editor (Visual Studio style). Searches as you type,
/// shows "n of m", options are toggles (Alt+C case, Alt+W whole word, Alt+E regex, Alt+X extended escapes).
/// Find all goes to the results panel; searching in folders is the separate "Find and replace in files" window.
/// </summary>
public sealed class FindBar : Border
{
    private readonly TextBox _find = new() { MinWidth = 220, Watermark = Loc.T("Find.Watermark") };
    private readonly TextBox _replace = new() { MinWidth = 220, Watermark = Loc.T("Find.ReplaceWatermark") };
    private readonly ToggleButton _matchCase = Toggle("Aa", "Find.MatchCase", "Alt+C");
    private readonly ToggleButton _wholeWord = Toggle("ab", "Find.WholeWord", "Alt+W", underline: true);
    private readonly ToggleButton _regex = Toggle(".*", "Find.ModeRegex", "Alt+E");
    private readonly ToggleButton _extended = Toggle("\\n", "Find.ModeExtended", "Alt+X");
    private readonly ToggleButton _showReplace = new() { Content = Glyph.Of("TreeArrowCollapsed"), Padding = default, Classes = { "findToggle" }, VerticalAlignment = VerticalAlignment.Stretch, Width = 22 };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 64, TextAlignment = TextAlignment.Center, FontSize = 12 };
    private readonly ComboBox _scope = new() { FontSize = 12, MinWidth = 190 };
    private readonly ComboBoxItem _selectionItem = new() { Content = Loc.T("Find.Scope.Selection") };
    private readonly CheckBox _confidential = new() { Content = Loc.T("Find.InConfidential"), FontSize = 12, MinHeight = 0, Margin = new Thickness(0, 4, 0, 0), IsVisible = false };
    private readonly TextBlock _notice = new() { FontSize = 12, Margin = new Thickness(0, 4, 0, 0), IsVisible = false, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly DockPanel _replaceRow = new() { LastChildFill = true };

    private readonly TextHistory _findHistory, _replaceHistory;

    /// <param name="findHistory">The texts searched for (newest first), which Up and Down bring back.</param>
    /// <param name="replaceHistory">The same for the replacement.</param>
    public FindBar(IReadOnlyList<string> findHistory, IReadOnlyList<string> replaceHistory)
    {
        _findHistory = new(_find, findHistory);
        _replaceHistory = new(_replace, replaceHistory);
        ToolTip.SetTip(_find, Loc.T("Find.HistoryTip"));
        ToolTip.SetTip(_replace, Loc.T("Find.HistoryTip"));
        Classes.Add("findBar");
        Padding = new Thickness(4);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(0, 0, 4, 4);
        this.Res(BackgroundProperty, "PanelBrush").Res(BorderBrushProperty, "BorderSubtleBrush");
        HorizontalAlignment = HorizontalAlignment.Right;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(0, 0, 24, 0);
        BoxShadow = BoxShadows.Parse("0 2 8 0 #40000000");

        ToolTip.SetTip(_showReplace, Loc.T("Find.ToggleReplace") + " (Ctrl+H)");
        _showReplace.IsCheckedChanged += (_, _) =>
        {
            _replaceRow.IsVisible = _showReplace.IsChecked == true;
            ((Avalonia.Controls.Shapes.Path)_showReplace.Content!).Res(Avalonia.Controls.Shapes.Path.DataProperty,
                _showReplace.IsChecked == true ? "TreeArrowExpanded" : "TreeArrowCollapsed"); // the arrow of the trees: one size both ways
        };

        // Row 1: find text, options, n of m, previous / next, close.
        var row1 = new DockPanel();
        Dock(row1, Button("GlyphClose", "Button.Close", "Esc", () => CloseRequested?.Invoke()), Avalonia.Controls.Dock.Right);
        Dock(row1, Button("GlyphDown", "Find.FindNext", "Enter, F3", () => NextRequested?.Invoke(true)), Avalonia.Controls.Dock.Right);
        Dock(row1, Button("GlyphUp", "Menu.Search.FindPrevious", "Shift+Enter, Shift+F3", () => NextRequested?.Invoke(false)), Avalonia.Controls.Dock.Right);
        Dock(row1, _count, Avalonia.Controls.Dock.Right);
        var toggles = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, Margin = new Thickness(2, 0) };
        toggles.Children.AddRange([_matchCase, _wholeWord, _regex, _extended]);
        Dock(row1, toggles, Avalonia.Controls.Dock.Right);
        row1.Children.Add(_find);

        // Row 2: replace text and buttons.
        var replaceOne = new Button { Content = Loc.T("Find.Replace"), FontSize = 12, Padding = new Thickness(8, 2), Margin = new Thickness(4, 0, 0, 0) };
        ToolTip.SetTip(replaceOne, Loc.T("Find.Replace") + " (Alt+R)");
        replaceOne.Click += (_, _) => ReplaceRequested?.Invoke();
        var replaceAll = new Button { Content = Loc.T("Find.ReplaceAll"), FontSize = 12, Padding = new Thickness(8, 2), Margin = new Thickness(4, 0, 0, 0) };
        ToolTip.SetTip(replaceAll, Loc.T("Find.ReplaceAll") + " (Alt+A)");
        replaceAll.Click += (_, _) => ReplaceAllRequested?.Invoke();
        Dock(_replaceRow, replaceAll, Avalonia.Controls.Dock.Right);
        Dock(_replaceRow, replaceOne, Avalonia.Controls.Dock.Right);
        _replaceRow.Children.Add(_replace);
        TabInOrder(_replaceRow, _replace, replaceOne, replaceAll);
        _replaceRow.Margin = new Thickness(0, 4, 0, 0);
        _replaceRow.IsVisible = false;

        // Row 3: scope, find all, link to the files window.
        ToolTip.SetShowOnDisabled(_selectionItem, true);
        foreach (var item in new[] { new ComboBoxItem { Content = Loc.T("Find.Scope.Document") }, _selectionItem, new ComboBoxItem { Content = Loc.T("Find.Scope.Open") } })
            _scope.Items.Add(item);
        _scope.DropDownOpened += (_, _) => RefreshScopes();
        _scope.SelectedIndex = 0;
        _scope.SelectionChanged += (_, _) => { ScopeChanged?.Invoke(); OptionsChanged?.Invoke(); };
        var findAll = new Button { Content = Loc.T("Find.FindAll"), FontSize = 12, Padding = new Thickness(8, 2) };
        ToolTip.SetTip(findAll, Loc.T("Find.FindAll") + " (Alt+Enter)");
        findAll.Click += (_, _) => FindAllRequested?.Invoke();
        var inFiles = new Button { Content = Loc.T("Menu.Search.FindInFiles"), FontSize = 12, Padding = new Thickness(8, 2), Background = Brushes.Transparent };
        ToolTip.SetTip(inFiles, "Ctrl+Shift+F");
        inFiles.Click += (_, _) => InFilesRequested?.Invoke();
        var row3 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        row3.Children.AddRange([
            new TextBlock { Text = Loc.T("Find.LookIn"), VerticalAlignment = VerticalAlignment.Center, FontSize = 12 },
            _scope, findAll, inFiles,
        ]);

        ToolTip.SetTip(_confidential, Loc.T("Find.InConfidentialTip"));
        _notice.Res(TextBlock.ForegroundProperty, "AccentTextBrush");

        var rows = new StackPanel();
        rows.Children.AddRange([row1, _notice, _replaceRow, row3, _confidential]);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(_showReplace);
        Grid.SetColumn(rows, 1);
        grid.Children.Add(rows);
        Child = grid;

        _find.TextChanged += (_, _) => OptionsChanged?.Invoke();
        foreach (var t in new[] { _matchCase, _wholeWord, _regex, _extended })
            t.IsCheckedChanged += (_, _) => OptionsChanged?.Invoke();
        _regex.IsCheckedChanged += (_, _) => { if (_regex.IsChecked == true) _extended.IsChecked = false; };
        _extended.IsCheckedChanged += (_, _) => { if (_extended.IsChecked == true) _regex.IsChecked = false; };
        AddHandler(KeyDownEvent, (_, e) => { RefreshScopes(); if (HandleKey(e)) e.Handled = true; }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    public event Action? OptionsChanged;
    /// <summary>"Look in" changed (raised before <see cref="OptionsChanged"/>).</summary>
    public event Action? ScopeChanged;
    public event Action<bool>? NextRequested;
    public event Action? ReplaceRequested;
    public event Action? ReplaceAllRequested;
    public event Action? FindAllRequested;
    public event Action? InFilesRequested;
    public event Action? CloseRequested;

    public string FindText { get => _find.Text ?? ""; set => _find.Text = value; }

    public string ReplaceText { get => _replace.Text ?? ""; set => _replace.Text = value; }

    internal bool AllowReplace
    {
        get => _showReplace.IsVisible;
        set
        {
            _showReplace.IsVisible = value;
            if (!value) ReplaceVisible = false;
        }
    }

    public bool ReplaceVisible
    {
        get => _showReplace.IsChecked == true;
        set => _showReplace.IsChecked = value;
    }

    public SearchScope Scope
    {
        get => (SearchScope)Math.Max(0, _scope.SelectedIndex);
        set => _scope.SelectedIndex = (int)value;
    }

    /// <summary>Whether there is a selection to search in (the user's own, or one remembered); asked when the choice is opened.</summary>
    internal Func<bool>? HasSelection { get; set; }

    /// <summary>"Selection" can be chosen (tests).</summary>
    internal bool OffersSelection { get { RefreshScopes(); return _selectionItem.IsEnabled; } }

    /// <summary>"Selection" is off, not gone, without one: the list keeps its order, and a tooltip says what is missing.</summary>
    private void RefreshScopes()
    {
        bool enabled = Scope == SearchScope.Selection || HasSelection?.Invoke() != false;
        if (_selectionItem.IsEnabled == enabled) return;
        _selectionItem.IsEnabled = enabled;
        ToolTip.SetTip(_selectionItem, enabled ? null : Loc.T("Find.NoSelectionTip"));
    }

    /// <summary>Confidential documents are searched with the other open ones only when the user says so.</summary>
    internal bool InConfidential { get => _confidential.IsChecked == true; set => _confidential.IsChecked = value; }

    internal bool OffersConfidential { get => _confidential.IsVisible; set => _confidential.IsVisible = value; }

    /// <summary>A line under the search text: the search went on from the other end. Null: none.</summary>
    internal string? Notice
    {
        get => _notice.IsVisible ? _notice.Text : null;
        set { _notice.Text = value; _notice.IsVisible = value is not null; }
    }

    public SearchOptions Options => new(
        FindText,
        _matchCase.IsChecked == true,
        _wholeWord.IsChecked == true,
        _regex.IsChecked == true ? SearchMode.Regex : _extended.IsChecked == true ? SearchMode.Extended : SearchMode.Normal);

    /// <summary>Shows a search started elsewhere (Ctrl+F3) as the bar's own.</summary>
    internal void Show(SearchOptions options)
    {
        FindText = options.Pattern;
        _matchCase.IsChecked = options.MatchCase;
        _wholeWord.IsChecked = options.WholeWord;
        _regex.IsChecked = options.Mode == SearchMode.Regex;
        _extended.IsChecked = options.Mode == SearchMode.Extended;
    }

    /// <summary>"3 of 17", "No results", or an error (invalid regex).</summary>
    public void SetStatus(string text, bool error = false)
    {
        _count.Text = text;
        if (error) _count.Foreground = Brushes.IndianRed;
        else _count.ClearValue(TextBlock.ForegroundProperty);
        ToolTip.SetTip(_count, text.Length > 12 ? text : null);
    }

    /// <summary>What the count says ("3 of 17", "No results"…; tests).</summary>
    internal string StatusText => _count.Text ?? "";

    public void FocusFind(bool replace = false)
    {
        var box = replace && ReplaceVisible ? _replace : _find;
        box.Focus();
        box.SelectAll();
    }

    public bool IsFocusWithin => IsKeyboardFocusWithin;

    /// <summary>Keys that belong to the bar; called before the window's own shortcuts.</summary>
    public bool HandleKey(KeyEventArgs e)
    {
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt))
        {
            if (!KeyMap.IsAltShortcut(e)) return false; // AltGr (macOS: Option) + letter types ż, ć

            switch (e.Key)
            {
                case Key.C: Flip(_matchCase); return true;
                case Key.W: Flip(_wholeWord); return true;
                case Key.E: Flip(_regex); return true;
                case Key.X: Flip(_extended); return true;
                case Key.R: ReplaceRequested?.Invoke(); return true;
                case Key.A: ReplaceAllRequested?.Invoke(); return true;
                case Key.Enter: FindAllRequested?.Invoke(); return true;
            }
            return false;
        }
        switch (e.Key)
        {
            case Key.Up or Key.Down when e.KeyModifiers == KeyModifiers.None && (_find.IsFocused || _replace.IsFocused):
                (_find.IsFocused ? _findHistory : _replaceHistory).Go(older: e.Key == Key.Up);
                return true;
            case Key.Enter when e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift:
                if (_replace.IsFocused && !shift) ReplaceRequested?.Invoke();
                else NextRequested?.Invoke(!shift);
                return true;
            case Key.Escape:
                CloseRequested?.Invoke();
                return true;
        }
        return false;
    }

    /// <summary>Up and Down in a text box, as in a console: older and newer texts, and past the newest what was being typed.</summary>
    private sealed class TextHistory(TextBox box, IReadOnlyList<string> texts)
    {
        private int _at = -1;
        private string _typed = "", _shown = "";

        public void Go(bool older)
        {
            string now = box.Text ?? "";
            if (_at < 0 || now != _shown) (_at, _typed) = (-1, now); // typed since: from the newest again
            int next = _at + (older ? 1 : -1);
            while (older && next < texts.Count && texts[next] == now) next++; // the text already there is not a step
            if (next >= texts.Count || next < -1) return;
            _at = next;
            _shown = next < 0 ? _typed : texts[next];
            box.Text = _shown;
            box.SelectAll();
        }
    }

    private static void Flip(ToggleButton t) => t.IsChecked = t.IsChecked != true;

    private static ToggleButton Toggle(string text, string tipKey, string gesture, bool underline = false)
    {
        var t = new ToggleButton
        {
            Content = new TextBlock { Text = text, FontFamily = new FontFamily("Consolas, Menlo, monospace"), TextDecorations = underline ? TextDecorations.Underline : null },
            Classes = { "findToggle" },
            Padding = new Thickness(5, 1),
            MinWidth = 26,
            Focusable = false,
        };
        ToolTip.SetTip(t, $"{Loc.T(tipKey)} ({gesture})");
        return t;
    }

    private static Button Button(string glyph, string tipKey, string gesture, Action action)
    {
        var b = new Button { Content = Glyph.Of(glyph), Padding = new Thickness(7, 1), Background = Brushes.Transparent, Focusable = false, VerticalAlignment = VerticalAlignment.Stretch };
        ToolTip.SetTip(b, $"{Loc.T(tipKey)} ({gesture})");
        b.Click += (_, _) => action();
        return b;
    }

    /// <summary>
    /// Tab goes through a row as it is seen. <b>Why:</b> what is docked to the right comes first in the row, so Tab went from "Find" to
    /// "Replace all", and a space typed there ran it with nothing to replace with.
    /// </summary>
    internal static void TabInOrder(Panel row, params Control[] order)
    {
        KeyboardNavigation.SetTabNavigation(row, KeyboardNavigationMode.Local);
        for (int i = 0; i < order.Length; i++) order[i].TabIndex = i;
    }

    private static void Dock(DockPanel panel, Control c, Dock dock)
    {
        DockPanel.SetDock(c, dock);
        panel.Children.Add(c);
    }
}
