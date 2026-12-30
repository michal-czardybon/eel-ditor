using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using EelDitor.App.Services;
using EelDitor.Core.Files;

namespace EelDitor.App.Views;

/// <summary>A node of the solution tree, with whether its file is open (and active) in the editor.</summary>
public sealed class SolutionItem(SolutionNode node, IReadOnlyList<SolutionItem> children) : INotifyPropertyChanged
{
    public SolutionNode Node { get; } = node;
    public string Name => Node.Name;
    public IReadOnlyList<SolutionItem> Children { get; } = children;

    /// <summary>The folder within the project, shown after the name in a filtered list.</summary>
    public string? Location { get; init; }

    public bool IsFile => Node.Kind == SolutionNodeKind.File;

    private bool _isOpen, _isActive;

    public bool IsOpen { get => _isOpen; set => Set(ref _isOpen, value, nameof(IsOpen)); }
    public bool IsActive { get => _isActive; set => Set(ref _isActive, value, nameof(IsActive)); }

    private void Set(ref bool field, bool value, string name)
    {
        if (field == value) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static SolutionItem From(SolutionNode node) => new(node, node.Children.Select(From).ToList());

    public IEnumerable<SolutionItem> All() => Children.SelectMany(c => c.All()).Prepend(this);
}

/// <summary>
/// The sidebar of a window opened on a Visual Studio solution or project, in place of the open files: its projects,
/// folders and files as Solution Explorer shows them. A click opens a file (a project: its project file); open
/// files are in bold, the active one coloured. A filter lists the files whose names contain the text.
/// </summary>
public sealed class SolutionPanel : DockPanel
{
    private readonly TextBox _filter = new() { Watermark = MainWindow.FilterHint, FontSize = 12 };
    private readonly TreeView _tree = new() { Background = Brushes.Transparent };
    private readonly TextBlock _message = new() { FontSize = 12, Margin = new Thickness(8, 6), TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private SolutionItem? _root;
    private List<SolutionItem> _files = [];
    private HashSet<string> _open = new(FolderFiles.PathComparer);
    private string? _active;

    /// <summary>A file (or a project's file) to open.</summary>
    public event Action<string>? OpenRequested;

    public SolutionPanel()
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(_tree, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        _tree.ItemTemplate = new FuncTreeDataTemplate<SolutionItem>((item, _) => Row(item), item => item.Children);
        var top = new Border { Padding = new Thickness(6), Child = _filter };
        SetDock(top, Dock.Top);
        SetDock(_message, Dock.Top);
        Children.Add(top);
        Children.Add(_message);
        Children.Add(_tree);
        _filter.TextChanged += (_, _) => ApplyFilter();
        // The root starts unfolded. Its row is made when the tree is first seen: in a git window, which starts on the Git tab,
        // long after the files were read.
        _tree.ContainerPrepared += (_, e) =>
        {
            if (e.Container is TreeViewItem row && _root is not null && ReferenceEquals(_tree.Items[e.Index], _root)) row.IsExpanded = true;
        };
        _tree.AddHandler(TappedEvent, (_, e) =>
        {
            if (e.Source is Visual v && ItemAt(v) is { } item) Open(item);
        });
        _tree.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _tree.SelectedItem is SolutionItem item) { Open(item); e.Handled = true; }
        };
        _filter.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && _filter.Text?.Length > 0 && _tree.ItemsSource is IEnumerable<SolutionItem> shown && shown.FirstOrDefault() is { } first)
            {
                Open(first);
                e.Handled = true;
            }
        };
    }

    private static SolutionItem? ItemAt(Visual v)
    {
        for (var c = v; c is not null; c = c.GetVisualParent())
        {
            if (c is TreeViewItem { DataContext: SolutionItem item }) return item;
            if (c is TreeView) break;
        }
        return null;
    }

    private void Open(SolutionItem item)
    {
        if (item.Node.Kind is SolutionNodeKind.File or SolutionNodeKind.Project && item.Node.Path is { } path && File.Exists(path))
            OpenRequested?.Invoke(path);
    }

    internal void RequestOpen(SolutionItem item) => Open(item);

    internal TreeView Tree => _tree;
    internal TextBox Filter => _filter;
    internal SolutionItem? Root => _root;

    public void ShowLoading(string name)
    {
        _message.Text = Loc.T("Solution.Loading", name);
        _message.IsVisible = true;
    }

    /// <summary>A line above the tree: why there is none, or that not all files are in it.</summary>
    public void ShowMessage(string message)
    {
        _message.Text = message;
        _message.IsVisible = true;
    }

    public void Show(SolutionNode root)
    {
        _message.IsVisible = false;
        _root = SolutionItem.From(root);
        _files = _root.All().Where(i => i.IsFile).ToList();
        foreach (var item in _root.All()) Mark(item);
        ApplyFilter();
    }

    /// <summary>Marks the open files, the active one too.</summary>
    public void SetOpenFiles(IEnumerable<string> open, string? active)
    {
        _open = new HashSet<string>(open, FolderFiles.PathComparer);
        _active = active;
        if (_root is null) return;
        foreach (var item in _root.All()) Mark(item);
    }

    private void Mark(SolutionItem item)
    {
        if (item.Node.Path is not { } path || item.Node.Kind is SolutionNodeKind.Solution) return;
        item.IsOpen = _open.Contains(path);
        item.IsActive = FolderFiles.PathComparer.Equals(path, _active);
    }

    private void ApplyFilter()
    {
        if (_root is null) return;
        string text = _filter.Text?.Trim() ?? "";
        if (text.Length == 0)
        {
            _tree.ItemsSource = new[] { _root };
            return;
        }
        string? baseDir = _root.Node.Path is { } p ? _root.Node.Kind == SolutionNodeKind.Folder ? p : System.IO.Path.GetDirectoryName(p) : null;
        _tree.ItemsSource = _files.Where(f => f.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(f =>
            {
                var item = new SolutionItem(f.Node, []) { Location = baseDir is not null ? System.IO.Path.GetRelativePath(baseDir, System.IO.Path.GetDirectoryName(f.Node.Path!)!) : null };
                item.IsOpen = f.IsOpen;
                item.IsActive = f.IsActive;
                return item;
            }).ToList();
    }

    private static Control Row(SolutionItem item)
    {
        var (glyph, brush) = item.Node.Kind switch
        {
            SolutionNodeKind.Solution => ("◆", "IconVioletBrush"),
            SolutionNodeKind.Project => ("▣", "IconBlueBrush"),
            SolutionNodeKind.SolutionFolder or SolutionNodeKind.Folder => ("▤", "IconAmberBrush"),
            _ => ("·", "DimTextBrush"),
        };
        var icon = new TextBlock { Text = glyph, Width = 16, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center }
            .Res(TextBlock.ForegroundProperty, brush);
        var name = new TextBlock { Text = item.Name, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        // The open files in bold, as the active file in the open files list; the active one also coloured.
        void Update()
        {
            name.FontWeight = item.IsOpen ? FontWeight.SemiBold : FontWeight.Normal;
            name.Classes.Set("active", item.IsActive);
        }
        Update();
        item.PropertyChanged += (_, _) => Update();
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Background = Brushes.Transparent, Children = { icon, name } };
        // On the selected row the text takes the theme's plain colour (see TextBlock.active in MainWindow.axaml).
        IDisposable? selection = null;
        row.AttachedToVisualTree += (_, _) =>
            selection = row.FindAncestorOfType<TreeViewItem>()?.GetObservable(TreeViewItem.IsSelectedProperty).Subscribe(new Avalonia.Reactive.AnonymousObserver<bool>(on => row.Classes.Set("selectedRow", on)));
        row.DetachedFromVisualTree += (_, _) => selection?.Dispose();
        if (item.Location is { Length: > 0 } location && location != ".")
            row.Children.Add(new TextBlock { Text = location, FontSize = 11, VerticalAlignment = VerticalAlignment.Center }.Res(TextBlock.ForegroundProperty, "DimTextBrush"));
        if (item.Node.Path is { } path) ToolTip.SetTip(row, path);
        return row;
    }
}
