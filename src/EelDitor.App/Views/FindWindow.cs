using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using EelDitor.App.Services;
using EelDitor.Core.Search;

namespace EelDitor.App.Views;

/// <summary>
/// In the order shown: a solution's files and its current project's (only in the window of one), a folder, and what the find
/// bar can do too.
/// </summary>
public enum FilesScope { Solution, Project, Folder, OpenDocuments, CurrentDocument }

public enum FindAction { FindAll, ReplaceAll, Cancel }

/// <summary>
/// "Find and replace in files" (Visual Studio style): one form, a "Look in" choice (current document, all open
/// documents, a folder, or the solution or project of the window), results in the bottom panel. Quick find in the current document is the <see cref="FindBar"/>.
/// </summary>
public sealed class FindWindow : Window
{
    private readonly AppSettings _settings;
    private readonly AutoCompleteBox _find = new() { FilterMode = AutoCompleteFilterMode.StartsWith, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly AutoCompleteBox _replace = new() { FilterMode = AutoCompleteFilterMode.StartsWith, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly FilesScope[] _scopes;
    private readonly RadioRow _scope;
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
    private readonly List<Control> _folderOnly = [], _filesOnly = [];

    /// <param name="own">The choices of a solution's or project's window, before those of every window.</param>
    public FindWindow(AppSettings settings, params FilesScope[] own)
    {
        _scopes = [.. own, FilesScope.Folder, FilesScope.OpenDocuments, FilesScope.CurrentDocument];
        _scope = new([.. _scopes.Select(s => s switch
        {
            FilesScope.Solution => "Find.Scope.Solution",
            FilesScope.Project => "Find.Scope.Project",
            FilesScope.Folder => "Find.Scope.Folder",
            FilesScope.OpenDocuments => "Find.Scope.Open",
            _ => "Find.Scope.Document",
        })]);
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
        _scope.Selected = 0;
        _scope.SelectedChanged += UpdateFolderControls;
        _mode.Selected = 0;
        _browse.Click += (_, _) => BrowseAsync().Watch();

        // Labels in one column, fields stretch; nothing has a fixed width that could clip translated text.
        var form = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto,Auto,Auto,Auto,Auto") };
        int row = 0;
        void Field(string label, Control control, List<Control>? only = null, Control? target = null, char letter = '\0')
        {
            // A field's label takes the keyboard to it (Alt+letter); choices have letters of their own.
            Control l = target is null
                ? new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) }
                : new Label { Content = label, Target = target, Padding = default, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            Grid.SetRow(l, row);
            Grid.SetRow(control, row);
            Grid.SetColumn(control, 1);
            control.Margin = new Thickness(0, 3);
            form.Children.Add(l);
            form.Children.Add(control);
            if (target is not null) Letter(letter, l, () => target.Focus());
            if (only is not null) { only.Add(l); only.Add(control); }
            row++;
        }
        Field(Loc.T("Find.LookIn"), _scope); // first: it decides what the rest of the window is about
        Field(Loc.T("Find.FindWhat"), _find, target: _find, letter: 'N');
        Field(Loc.T("Find.ReplaceWith"), _replace, target: _replace, letter: 'P');
        var dirRow = new DockPanel();
        DockPanel.SetDock(_browse, Avalonia.Controls.Dock.Right);
        dirRow.Children.Add(_browse);
        dirRow.Children.Add(_directory);
        FindBar.TabInOrder(dirRow, _directory, _browse);
        Field(Loc.T("Find.Directory"), dirRow, only: _folderOnly, target: _directory, letter: 'D');
        Field(Loc.T("Find.Filters"), _include, only: _filesOnly, target: _include, letter: 'I');
        Field(Loc.T("Find.Exclude"), _exclude, only: _filesOnly, target: _exclude, letter: 'U');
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
        ToolTip.SetTip(_confidential, Loc.T("Find.InConfidentialTip"));
        ToolTip.SetTip(_binary, Loc.T("Find.InBinaryTip"));
        ToolTip.SetTip(Choice(FilesScope.Folder), Loc.T("Find.Scope.FolderTip"));
        Field("", checks);
        _folderOnly.Add(_recursive);
        _folderOnly.Add(_hidden);

        // The letters go by the English labels and are the same in every language: Alt+A, C, W, E are those of Visual Studio.
        // Alt+R (Replace there and in the find bar) does nothing here, so that it never does something else.
        Letter('C', _matchCase, () => Flip(_matchCase));
        Letter('W', _wholeWord, () => Flip(_wholeWord));
        Letter('S', _recursive, () => Flip(_recursive));
        Letter('H', _hidden, () => Flip(_hidden));
        Letter('Y', _binary, () => Flip(_binary));
        Letter('M', _mode[0], () => _mode.Selected = 0);
        Letter('X', _mode[1], () => _mode.Selected = _mode.Selected == 1 ? 0 : 1);
        Letter('E', _mode[2], () => _mode.Selected = _mode.Selected == 2 ? 0 : 2);
        foreach (var scope in _scopes)
            Letter(scope switch
            {
                FilesScope.Solution => 'V', FilesScope.Project => 'J', FilesScope.Folder => 'O', FilesScope.OpenDocuments => 'L', _ => 'T',
            }, Choice(scope), () => Scope = scope);
        Letter('B', _browse, () => BrowseAsync().Watch());
        SetValue(AccessKeys.NoneProperty, true); // no others

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right };
        void B(string key, FindAction action, bool accent = false, char? letter = null, string? gesture = null)
        {
            var b = new Button { Content = Loc.T(key), Padding = new Thickness(12, 4) };
            if (accent) b.Classes.Add("accent");
            b.Click += (_, _) => Raise(action);
            if (letter is { } l) Letter(l, b, () => Raise(action), gesture);
            buttons.Children.Add(b);
        }
        B("Find.FindAll", FindAction.FindAll, accent: true, letter: 'F', gesture: "Enter, Alt+Enter");
        B("Find.ReplaceAll", FindAction.ReplaceAll, letter: 'A');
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
        get => _scopes[_scope.Selected];
        set { if (Array.IndexOf(_scopes, value) is >= 0 and var i) _scope.Selected = i; }
    }

    internal IReadOnlyList<FilesScope> Scopes => _scopes;

    private RadioButton Choice(FilesScope scope) => _scope[Array.IndexOf(_scopes, scope)];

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
        foreach (var c in _filesOnly) c.IsEnabled = folder || Scope is FilesScope.Solution or FilesScope.Project;
        // The current document is searched as it is: the user is looking at it.
        _confidential.IsEnabled = _binary.IsEnabled = Scope != FilesScope.CurrentDocument;
    }

    private readonly Dictionary<Key, (Control Control, Action Run)> _letters = [];

    /// <summary>Alt + the letter runs this; underlined if the label has it, and always in the tooltip.</summary>
    private void Letter(char letter, Control control, Action run, string? gesture = null)
    {
        _letters.Add(Key.A + (letter - 'A'), (control, run));
        control.SetValue(AccessKeys.FixedProperty, letter);
        string text = ToolTip.GetTip(control) as string ?? ((control as ContentControl)?.Content as string ?? "").TrimEnd(':', '…');
        ToolTip.SetTip(control, $"{text} ({(gesture is null ? "" : gesture + ", ")}Alt+{letter})");
    }

    private static void Flip(CheckBox box) => box.IsChecked = box.IsChecked != true;

    private async Task BrowseAsync()
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = false });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is { } p) _directory.Text = p;
    }

    private bool HandleAltKey(KeyEventArgs e)
    {
        if (!KeyMap.IsAltShortcut(e)) return false;
        if (e.Key == Key.Enter) { Raise(FindAction.FindAll); return true; } // as in the find bar
        if (!_letters.TryGetValue(e.Key, out var letter)) return false;
        if (letter.Control.IsEffectivelyEnabled) letter.Run();
        return true;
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
            b.IsCheckedChanged += (_, _) =>
            {
                if (b.IsChecked != true) return;
                // Said, not left to the group: it works only in a window that is shown, and for a moment two are checked.
                foreach (var other in _buttons) if (other != b) other.IsChecked = false;
                SelectedChanged?.Invoke();
            };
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

    public RadioButton this[int index] => _buttons[index];

    public int Selected
    {
        get => Math.Max(0, Array.FindIndex(_buttons, b => b.IsChecked == true));
        set => _buttons[value].IsChecked = true;
    }
}
