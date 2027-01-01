using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using EelDitor.App.Services;
using EelDitor.Core.Files;

namespace EelDitor.App.Views;

/// <summary>A folder or a file of the tree of compared folders.</summary>
public sealed class CompareItem(string name, string path, ComparedFile? file) : INotifyPropertyChanged
{
    public string Name { get; } = name;

    /// <summary>Relative to the compared folders.</summary>
    public string Path { get; } = path;

    public ComparedFile? File { get; } = file;

    public List<CompareItem> Children { get; } = [];

    private bool _expanded;

    public bool Expanded
    {
        get => _expanded;
        set
        {
            if (_expanded == value) return;
            _expanded = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Expanded)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The files below, as the tree shows them from the top.</summary>
    public IEnumerable<CompareItem> Files() => File is not null ? [this] : Children.SelectMany(c => c.Files());
}

/// <summary>
/// The sidebar of a window that compares two folders: one tree of the files of both, each with a sign of its state, and a
/// button for each state that shows or hides its files (the identical ones are hidden at first).
/// </summary>
public sealed class ComparePanel : DockPanel
{
    /// <summary>With more files than this the tree starts folded: making thousands of rows holds the window up.</summary>
    private const int MaxUnfolded = 400;

    private static readonly (ComparedState State, string Sign, string Key)[] States =
    [
        (ComparedState.Different, "≠", "Compare.Different"), (ComparedState.OnlyLeft, "←", "Compare.OnlyLeft"), (ComparedState.OnlyRight, "→", "Compare.OnlyRight"),
        (ComparedState.FormatOnly, "≈", "Compare.FormatOnly"), (ComparedState.Same, "=", "Compare.Same"), (ComparedState.Unreadable, "!", "Compare.Unreadable"),
    ];

    private readonly TextBlock _leftName = PathLine(), _rightName = PathLine();
    private readonly TextBlock _message = new() { FontSize = 12, Margin = new Thickness(8, 6), TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _filter = new() { Watermark = MainWindow.FilterHint, FontSize = 12 };
    private readonly TreeView _tree = new() { Background = Brushes.Transparent };
    private readonly Dictionary<ComparedState, ToggleButton> _toggles = [];
    private FolderComparisonResult? _result;
    private List<CompareItem> _roots = [];
    private readonly HashSet<string> _folded = new(FolderFiles.PathComparer), _unfolded = new(FolderFiles.PathComparer);
    private string? _current;
    private bool _selecting, _startedUnfolded, _filtered;

    /// <summary>A file was chosen in the tree.</summary>
    public event Action<ComparedFile>? FileChosen;
    public event Action? SwapRequested;
    public event Action? OptionsRequested;
    public event Action? RefreshRequested;

    public ComparePanel()
    {
        Button Command(string text, string tip, Action run)
        {
            var b = new Button { Content = text };
            ToolTip.SetTip(b, Loc.T(tip));
            b.Click += (_, _) => run();
            return b;
        }
        var commands = ButtonBar.Strip(
        [
            Command(Loc.T("Compare.Swap"), "Compare.SwapTip", () => SwapRequested?.Invoke()),
            Command(Loc.T("Compare.Options"), "Compare.OptionsTip", () => OptionsRequested?.Invoke()),
            Command(Loc.T("Compare.Again"), "Compare.AgainTip", () => RefreshRequested?.Invoke()),
        ], new WrapPanel());

        var states = new WrapPanel { Margin = new Thickness(6, 4, 6, 0) };
        foreach (var (state, _, _) in States)
        {
            var toggle = _toggles[state] = new ToggleButton
            {
                IsChecked = state != ComparedState.Same, FontSize = 12, Padding = new Thickness(7, 1), MinHeight = 0, Margin = new Thickness(0, 0, 4, 2), IsVisible = false,
            };
            toggle.Click += (_, _) => Fill();
            states.Children.Add(toggle);
        }

        ScrollViewer.SetHorizontalScrollBarVisibility(_tree, ScrollBarVisibility.Disabled);
        _tree.ItemTemplate = new FuncTreeDataTemplate<CompareItem>((item, _) => Row(item), item => item.Children);
        _tree.Styles.Add(new Style(x => x.OfType<TreeViewItem>())
        {
            Setters = { new Setter(TreeViewItem.IsExpandedProperty, new Binding(nameof(CompareItem.Expanded), BindingMode.TwoWay)) },
        });
        _tree.SelectionChanged += (_, _) =>
        {
            if (!_selecting && _tree.SelectedItem is CompareItem { File: { } file }) Choose(file);
        };
        _filter.TextChanged += (_, _) => Fill();

        foreach (var top in new Control[] { _leftName, _rightName, commands, states, new Border { Padding = new Thickness(6), Child = _filter }, _message })
        {
            SetDock(top, Dock.Top);
            Children.Add(top);
        }
        Children.Add(_tree);
    }

    internal TreeView Tree => _tree;
    internal TextBox Filter => _filter;
    internal string Message => _message.IsVisible ? _message.Text ?? "" : "";
    internal FolderComparisonResult? Result => _result;
    internal ToggleButton Toggle(ComparedState state) => _toggles[state];

    /// <summary>The files in the tree now, from the top.</summary>
    internal IReadOnlyList<ComparedFile> Shown => _roots.SelectMany(r => r.Files()).Select(i => i.File!).ToList();

    /// <summary>The file chosen last, as the comparison has it now.</summary>
    internal ComparedFile? Current => _current is null ? null : _result?.Files.FirstOrDefault(f => FolderFiles.PathComparer.Equals(f.RelativePath, _current));

    public static string SignOf(ComparedState state) => States.First(s => s.State == state).Sign;

    public void ShowFolders(string left, string right)
    {
        _leftName.Text = Loc.T("Compare.Left", left);
        _rightName.Text = Loc.T("Compare.Right", right);
        ToolTip.SetTip(_leftName, left);
        ToolTip.SetTip(_rightName, right);
    }

    public void ShowMessage(string? message)
    {
        _message.Text = message;
        _message.IsVisible = message is not null;
    }

    public void Show(FolderComparisonResult result)
    {
        _result = result;
        ShowFolders(result.Left, result.Right);
        foreach (var (state, sign, key) in States)
        {
            int count = result.Files.Count(f => f.State == state);
            _toggles[state].Content = $"{sign} {count:N0}";
            // The first four are always there, also as "0": that is an answer too.
            _toggles[state].IsVisible = count > 0 || state is not (ComparedState.FormatOnly or ComparedState.Unreadable);
            ToolTip.SetTip(_toggles[state], Loc.T(key));
        }
        Fill();
    }

    /// <summary>One file as it is now (saved here), or gone.</summary>
    public void Update(string relativePath, ComparedFile? file)
    {
        if (_result is null) return;
        var files = _result.Files.Where(f => !FolderFiles.PathComparer.Equals(f.RelativePath, relativePath)).ToList();
        if (file is not null) files.Add(file);
        Show(_result with { Files = files.OrderBy(f => f.RelativePath, FolderFiles.PathComparer).ToList() });
    }

    private void Choose(ComparedFile file)
    {
        _current = file.RelativePath;
        FileChosen?.Invoke(file);
    }

    /// <summary>Goes to the next (previous) file in the tree that differs; false when there is none.</summary>
    public bool GoToFile(int direction)
    {
        var files = _roots.SelectMany(r => r.Files()).ToList();
        int at = files.FindIndex(i => FolderFiles.PathComparer.Equals(i.Path, _current));
        if (at < 0 && direction < 0) return false;
        for (int i = at + direction; i >= 0 && i < files.Count; i += direction)
            if (files[i].File is { State: not ComparedState.Same } file)
            {
                _current = file.RelativePath;
                Select();
                FileChosen?.Invoke(file);
                return true;
            }
        return false;
    }

    private bool IsShown(ComparedFile file, string filter) =>
        // The file in view stays in the tree also when it has just become identical.
        FolderFiles.PathComparer.Equals(file.RelativePath, _current)
        || _toggles[file.State].IsChecked == true && (filter.Length == 0 || file.RelativePath.Contains(filter, StringComparison.OrdinalIgnoreCase));

    private void Fill()
    {
        if (_result is null) return;
        // What the user folded or unfolded against the way the tree started (not in a filtered one, which shows all it found).
        if (!_filtered)
            foreach (var folder in _roots.SelectMany(Folders))
                if (folder.Expanded == _startedUnfolded) { _folded.Remove(folder.Path); _unfolded.Remove(folder.Path); }
                else (folder.Expanded ? _unfolded : _folded).Add(folder.Path);

        string filter = _filter.Text?.Trim() ?? "";
        var shown = _result.Files.Where(f => IsShown(f, filter)).ToList();
        bool unfold = _startedUnfolded = shown.Count <= MaxUnfolded;
        _filtered = filter.Length > 0;
        var top = new CompareItem("", "", null);
        var folders = new Dictionary<string, CompareItem>(FolderFiles.PathComparer) { [""] = top };
        CompareItem Folder(string path)
        {
            if (folders.TryGetValue(path, out var known)) return known;
            int cut = path.LastIndexOf('/');
            var parent = Folder(cut < 0 ? "" : path[..cut]);
            var item = folders[path] = new(path[(cut + 1)..], path, null);
            item.Expanded = unfold ? _filtered || !_folded.Contains(path) : _unfolded.Contains(path);
            parent.Children.Add(item);
            return item;
        }
        foreach (var file in shown)
        {
            int cut = file.RelativePath.LastIndexOf('/');
            Folder(cut < 0 ? "" : file.RelativePath[..cut]).Children.Add(new(file.RelativePath[(cut + 1)..], file.RelativePath, file));
        }
        // Folders first, as in the other trees.
        foreach (var folder in folders.Values)
        {
            var ordered = folder.Children.OrderBy(c => c.File is not null).ThenBy(c => c.Name, FolderFiles.PathComparer).ToList();
            folder.Children.Clear();
            folder.Children.AddRange(ordered);
        }
        _roots = top.Children;
        _selecting = true;
        try { _tree.ItemsSource = _roots; }
        finally { _selecting = false; }
        Select();

        string? message = _result.Files.Count == 0 ? Loc.T("Compare.NoFiles")
            : shown.Count > 0 ? null
            : _result.Files.All(f => f.State == ComparedState.Same) ? Loc.T("Compare.AllSame") : Loc.T("Compare.NoneShown");
        if (_result.UnreadableFolders is { Count: > 0 } closed)
            message = (message is null ? "" : message + "\n") + Loc.T("Compare.UnreadableFolders", closed.Count, string.Join("\n", closed.Take(5)) + (closed.Count > 5 ? "\n…" : ""));
        ShowMessage(message);
    }

    private static IEnumerable<CompareItem> Folders(CompareItem item) =>
        item.File is not null ? [] : item.Children.SelectMany(Folders).Prepend(item);

    /// <summary>Marks the current file's row, without choosing it again.</summary>
    private void Select()
    {
        if (_current is null) return;
        _selecting = true;
        try
        {
            var level = _roots;
            while (level.FirstOrDefault(i => i.File is null && _current.StartsWith(i.Path + "/", StringComparison.OrdinalIgnoreCase)) is { } folder)
            {
                folder.Expanded = true;
                level = folder.Children;
            }
            _tree.SelectedItem = level.FirstOrDefault(i => FolderFiles.PathComparer.Equals(i.Path, _current));
        }
        finally { _selecting = false; }
    }

    // The end of a path is kept: two copies differ there, and both start the same.
    private static TextBlock PathLine() => new() { FontSize = 12, Margin = new Thickness(8, 4, 8, 0), TextTrimming = TextTrimming.PrefixCharacterEllipsis };

    private static Control Row(CompareItem item)
    {
        var name = new TextBlock { Text = item.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var sign = new TextBlock { Text = item.File is { } f ? SignOf(f.State) : "▤", Width = 16, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Background = Brushes.Transparent, Children = { sign, name } };
        if (item.File is not { } file)
        {
            sign.Res(TextBlock.ForegroundProperty, "IconAmberBrush");
            return row;
        }
        // The colours of the comparison itself: what only the left has is red there, what only the right has is green.
        string? colour = file.State switch
        {
            ComparedState.Different => "gitModified",
            ComparedState.OnlyLeft => "gitDeleted",
            ComparedState.OnlyRight => "gitAdded",
            ComparedState.Unreadable => "gitConflict",
            _ => null,
        };
        foreach (var text in new[] { sign, name })
            if (colour is not null) text.Classes.Add(colour);
            else text.Res(TextBlock.ForegroundProperty, "DimTextBrush");
        ToolTip.SetTip(row, $"{file.RelativePath}\n{Loc.T(States.First(s => s.State == file.State).Key)}{(file.IsBinary ? "\n" + Loc.T("Compare.Binary") : "")}");
        // On the selected row the text takes the theme's plain colour (see TextBlock.active in MainWindow.axaml).
        IDisposable? selection = null;
        row.AttachedToVisualTree += (_, _) =>
            selection = row.FindAncestorOfType<TreeViewItem>()?.GetObservable(TreeViewItem.IsSelectedProperty).Subscribe(new Avalonia.Reactive.AnonymousObserver<bool>(on => row.Classes.Set("selectedRow", on)));
        row.DetachedFromVisualTree += (_, _) => selection?.Dispose();
        return row;
    }
}
