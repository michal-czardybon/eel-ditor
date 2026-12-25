using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using EelDitor.App.Services;
using EelDitor.Core.Search;

namespace EelDitor.App.Views;

public enum FilesScope { CurrentDocument, OpenDocuments, Folder }

public enum FindAction { FindAll, ReplaceAll, Cancel }

/// <summary>
/// "Find and replace in files" (Visual Studio style): one form, a "Look in" choice (current document, all open
/// documents or a folder), results in the bottom panel. Quick find in the current document is the <see cref="FindBar"/>.
/// </summary>
public sealed class FindWindow : Window
{
    private readonly AppSettings _settings;
    private readonly AutoCompleteBox _find = new() { FilterMode = AutoCompleteFilterMode.StartsWith, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly AutoCompleteBox _replace = new() { FilterMode = AutoCompleteFilterMode.StartsWith, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly RadioRow _scope = new("Find.Scope.Document", "Find.Scope.Open", "Find.Scope.Folder");
    private readonly TextBox _directory = new();
    private readonly Button _browse = new() { Content = Loc.T("Find.Browse"), Margin = new Thickness(6, 0, 0, 0) };
    private readonly TextBox _include = new();
    private readonly TextBox _exclude = new();
    private readonly RadioRow _mode = new("Find.ModeNormal", "Find.ModeExtended", "Find.ModeRegex");
    private readonly CheckBox _matchCase = new() { Content = Loc.T("Find.MatchCase") };
    private readonly CheckBox _wholeWord = new() { Content = Loc.T("Find.WholeWord") };
    private readonly CheckBox _recursive = new() { Content = Loc.T("Find.Subfolders"), IsChecked = true };
    private readonly CheckBox _hidden = new() { Content = Loc.T("Find.Hidden") };
    private readonly CheckBox _confidential = new() { Content = Loc.T("Find.InConfidential") };
    private readonly CheckBox _binary = new() { Content = Loc.T("Find.InBinary") };
    private readonly SelectableTextBlock _message = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(8, 5) };
    private readonly List<Control> _folderOnly = [];

    public FindWindow(AppSettings settings)
    {
        _settings = settings;
        Title = Loc.T("Find.InFilesTitle");
        this.Res(BackgroundProperty, "ChromeBrush"); // the window grey, not the theme's near-black
        MinWidth = 560;
        Width = 700;
        SizeToContent = SizeToContent.Height;
        CanResize = true;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _find.ItemsSource = settings.FindHistory;
        _replace.ItemsSource = settings.ReplaceHistory;
        _directory.Text = settings.FindInFilesDirectory;
        _include.Text = settings.FindInFilesFilter;
        _exclude.Text = settings.FindInFilesExclude;
        _scope.Selected = 2;
        _scope.SelectedChanged += UpdateFolderControls;
        _mode.Selected = 0;
        _browse.Click += async (_, _) =>
        {
            var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
            if (picked.FirstOrDefault()?.TryGetLocalPath() is { } p) _directory.Text = p;
        };

        // Labels in one column, fields stretch; nothing has a fixed width that could clip translated text.
        var form = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto") };
        int row = 0;
        void Field(string label, Control control, bool folderOnly = false)
        {
            var l = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            Grid.SetRow(l, row);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            control.Margin = new Thickness(0, 3);
            form.Children.Add(l);
            form.Children.Add(control);
            if (folderOnly) { _folderOnly.Add(l); _folderOnly.Add(control); }
            row++;
        }
        Field(Loc.T("Find.LookIn"), _scope); // first: it decides what the rest of the window is about
        Field(Loc.T("Find.FindWhat"), _find);
        Field(Loc.T("Find.ReplaceWith"), _replace);
        var dirRow = new DockPanel();
        DockPanel.SetDock(_browse, Avalonia.Controls.Dock.Right);
        dirRow.Children.Add(_browse);
        dirRow.Children.Add(_directory);
        Field(Loc.T("Find.Directory"), dirRow, folderOnly: true);
        Field(Loc.T("Find.Filters"), _include, folderOnly: true);
        Field(Loc.T("Find.Exclude"), _exclude, folderOnly: true);
        Field(Loc.T("Find.Mode"), _mode);
        // Two rows of three: how to match, what of the folder, which files besides.
        var checks = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto") };
        CheckBox[] boxes = [_matchCase, _wholeWord, _recursive, _hidden, _confidential, _binary];
        for (int i = 0; i < boxes.Length; i++)
        {
            boxes[i].Margin = new Thickness(0, 0, 20, 0);
            Grid.SetColumn(boxes[i], i / 2);
            Grid.SetRow(boxes[i], i % 2);
            checks.Children.Add(boxes[i]);
        }
        ToolTip.SetTip(_matchCase, Loc.T("Find.MatchCase") + " (Alt+C)");
        ToolTip.SetTip(_wholeWord, Loc.T("Find.WholeWord") + " (Alt+W)");
        _mode.SetTip(1, Loc.T("Find.ModeExtended") + " (Alt+X)");
        _mode.SetTip(2, Loc.T("Find.ModeRegex") + " (Alt+E)");
        ToolTip.SetTip(_confidential, Loc.T("Find.InConfidentialTip"));
        ToolTip.SetTip(_binary, Loc.T("Find.InBinaryTip"));
        Field("", checks);
        _folderOnly.Add(_recursive);
        _folderOnly.Add(_hidden);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        void B(string key, FindAction action, bool accent = false, string? gesture = null)
        {
            var b = new Button { Content = Loc.T(key), Padding = new Thickness(12, 4) };
            if (accent) b.Classes.Add("accent");
            b.Click += (_, _) => Raise(action);
            if (gesture is not null) ToolTip.SetTip(b, $"{Loc.T(key)} ({gesture})");
            buttons.Children.Add(b);
        }
        B("Find.FindAll", FindAction.FindAll, accent: true, gesture: "Enter, Alt+Enter");
        B("Find.ReplaceAll", FindAction.ReplaceAll, gesture: "Alt+A");
        B("Find.Cancel", FindAction.Cancel);
        var close = new Button { Content = Loc.T("Button.Close"), Padding = new Thickness(12, 4) };
        close.Click += (_, _) => Hide();
        buttons.Children.Add(close);

        buttons.Margin = new Thickness(0, 12, 0, 0);

        // What the search said, in a box of its own under the buttons (beside them it was squeezed into a narrow column).
        // Always there and of one height, so the window does not jump when a message comes; the text can be copied.
        var console = new Border
        {
            Margin = new Thickness(0, 12, 0, 0), Height = 60, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3),
            Child = new ScrollViewer { Content = _message },
        }.Res(Border.BackgroundProperty, "PanelBrush").Res(Border.BorderBrushProperty, "BorderSubtleBrush");

        Content = new StackPanel { Margin = new Thickness(Edge), Children = { form, buttons, console } };
        // As wide as the choices need in the language used: no row of them is cut.
        Opened += (_, _) =>
        {
            double labels = form.ColumnDefinitions[0].ActualWidth;
            double widest = 0;
            foreach (var panel in new Control[] { _scope, _mode, checks })
            {
                panel.Measure(Size.Infinity);
                widest = Math.Max(widest, panel.DesiredSize.Width);
                panel.InvalidateMeasure();
            }
            MinWidth = Math.Max(MinWidth, Math.Ceiling(labels + widest) + 2 * Edge);
            if (Width < MinWidth) Width = MinWidth;
        };
        AddHandler(KeyDownEvent, (_, e) => { if (HandleAltKey(e)) e.Handled = true; }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { Hide(); e.Handled = true; }
            else if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None) { Raise(FindAction.FindAll); e.Handled = true; }
        };
        // The window's own ✕ only hides it (keeps the fields); closing the main window really closes it.
        Closing += (_, e) =>
        {
            if (e.CloseReason != WindowCloseReason.WindowClosing) return;
            e.Cancel = true;
            Hide();
        };
        UpdateFolderControls();
    }

    private const double Edge = 14;

    public event Action<FindAction>? ActionRequested;

    public string FindText { get => _find.Text ?? ""; set => _find.Text = value; }

    public string ReplaceText => _replace.Text ?? "";

    public FilesScope Scope
    {
        get => (FilesScope)_scope.Selected;
        set => _scope.Selected = (int)value;
    }

    public string Directory { get => _directory.Text ?? ""; set => _directory.Text = value; }

    public SearchOptions Options => new(
        FindText,
        _matchCase.IsChecked == true,
        _wholeWord.IsChecked == true,
        _mode.Selected switch { 1 => SearchMode.Extended, 2 => SearchMode.Regex, _ => SearchMode.Normal });

    public FileSearchOptions FileOptions => new(Directory, _include.Text ?? "*.*", _exclude.Text ?? "", _recursive.IsChecked == true, _hidden.IsChecked == true, InBinary);

    internal bool InConfidential { get => _confidential.IsChecked == true; set => _confidential.IsChecked = value; }

    internal bool InBinary { get => _binary.IsChecked == true; set => _binary.IsChecked = value; }

    /// <summary>Takes over a search from the find bar: its text with its options (an expression was searched as plain text).</summary>
    internal void Take(SearchOptions options)
    {
        FindText = options.Pattern;
        _matchCase.IsChecked = options.MatchCase;
        _wholeWord.IsChecked = options.WholeWord;
        _mode.Selected = options.Mode switch { SearchMode.Extended => 1, SearchMode.Regex => 2, _ => 0 };
    }

    public void ShowMessage(string text) => _message.Text = text;

    /// <summary>The cursor in "Find what", or in "Replace with" once there is something to find (Ctrl+Shift+H).</summary>
    public void FocusFind(bool replace = false)
    {
        var box = replace && FindText.Length > 0 ? _replace : _find;
        box.Focus();
        if (box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } tb) tb.SelectAll();
    }

    /// <summary>Remembers the current patterns in the history lists and settings.</summary>
    public void Remember()
    {
        Push(_settings.FindHistory, FindText);
        Push(_settings.ReplaceHistory, ReplaceText);
        _settings.FindInFilesDirectory = Directory;
        _settings.FindInFilesFilter = _include.Text ?? "*.*";
        _settings.FindInFilesExclude = _exclude.Text ?? "";
        RefreshHistory();
    }

    /// <summary>The lists as they are now: the find bar adds to them too.</summary>
    internal void RefreshHistory()
    {
        _find.ItemsSource = null;
        _find.ItemsSource = _settings.FindHistory;
        _replace.ItemsSource = null;
        _replace.ItemsSource = _settings.ReplaceHistory;
    }

    internal static void Push(List<string> list, string value)
    {
        if (string.IsNullOrEmpty(value)) return;
        list.Remove(value);
        list.Insert(0, value);
        if (list.Count > AppSettings.MaxHistory) list.RemoveRange(AppSettings.MaxHistory, list.Count - AppSettings.MaxHistory);
    }

    private void UpdateFolderControls()
    {
        bool folder = Scope == FilesScope.Folder;
        foreach (var c in _folderOnly) c.IsEnabled = folder;
        // The current document is searched as it is: the user is looking at it.
        _confidential.IsEnabled = _binary.IsEnabled = Scope != FilesScope.CurrentDocument;
    }

    /// <summary>The Alt keys of the find bar do the same here.</summary>
    private bool HandleAltKey(KeyEventArgs e)
    {
        if (!KeyMap.IsAltShortcut(e)) return false;
        switch (e.Key)
        {
            case Key.C: _matchCase.IsChecked = _matchCase.IsChecked != true; return true;
            case Key.W: _wholeWord.IsChecked = _wholeWord.IsChecked != true; return true;
            case Key.X: _mode.Selected = _mode.Selected == 1 ? 0 : 1; return true;
            case Key.E: _mode.Selected = _mode.Selected == 2 ? 0 : 2; return true;
            case Key.A: Raise(FindAction.ReplaceAll); return true;
            case Key.Enter: Raise(FindAction.FindAll); return true;
        }
        return false;
    }

    private void Raise(FindAction action)
    {
        if (action is not FindAction.Cancel && string.IsNullOrEmpty(FindText)) { FocusFind(); return; }
        Remember();
        ActionRequested?.Invoke(action);
    }
}

/// <summary>A few choices side by side, all in sight (a drop-down list hid them); the arrow keys go between them.</summary>
internal sealed class RadioRow : StackPanel
{
    private readonly RadioButton[] _buttons;

    public RadioRow(params string[] keys)
    {
        Orientation = Orientation.Horizontal;
        Spacing = 18;
        _buttons = [.. keys.Select(k => new RadioButton { Content = Loc.T(k) })];
        foreach (var b in _buttons)
        {
            b.IsCheckedChanged += (_, _) => { if (b.IsChecked == true) SelectedChanged?.Invoke(); };
            Children.Add(b);
        }
        AddHandler(KeyDownEvent, (_, e) =>
        {
            int step = e.Key switch { Key.Left or Key.Up => -1, Key.Right or Key.Down => 1, _ => 0 };
            if (step == 0 || e.KeyModifiers != KeyModifiers.None) return;
            Selected = Math.Clamp(Selected + step, 0, _buttons.Length - 1);
            _buttons[Selected].Focus(NavigationMethod.Directional);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    public event Action? SelectedChanged;

    public void SetTip(int index, string text) => ToolTip.SetTip(_buttons[index], text);

    public int Selected
    {
        get => Math.Max(0, Array.FindIndex(_buttons, b => b.IsChecked == true));
        set
        {
            _buttons[value].IsChecked = true;
            // Said, not left to the group: it works only in a window that is shown.
            for (int i = 0; i < _buttons.Length; i++) if (i != value) _buttons[i].IsChecked = false;
        }
    }
}
