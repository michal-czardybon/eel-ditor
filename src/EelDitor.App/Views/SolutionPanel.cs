using System.Collections.ObjectModel;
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
public sealed class SolutionItem(SolutionNode node) : INotifyPropertyChanged
{
    public SolutionNode Node { get; private set; } = node;
    public string Name => Node.Name;
    public ObservableCollection<SolutionItem> Children { get; } = [];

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

    public static SolutionItem From(SolutionNode node)
    {
        var item = new SolutionItem(node);
        foreach (var child in node.Children) item.Children.Add(From(child));
        return item;
    }

    /// <summary>Makes this the item of a newer reading. What is still there stays the same item, so folders stay unfolded. Whether anything changed.</summary>
    public bool Update(SolutionNode node)
    {
        Node = node;
        bool changed = false;
        static (SolutionNodeKind, string, string?) Key(SolutionNode n) => (n.Kind, n.Name, n.Path);
        var wanted = node.Children.Select(Key).ToHashSet();
        for (int i = Children.Count - 1; i >= 0; i--)
            if (!wanted.Contains(Key(Children[i].Node))) { Children.RemoveAt(i); changed = true; }
        for (int i = 0; i < node.Children.Count; i++)
        {
            var child = node.Children[i];
            // Both are in the same order, so what is not here is new.
            if (i < Children.Count && Key(Children[i].Node) == Key(child)) changed |= Children[i].Update(child);
            else { Children.Insert(i, From(child)); changed = true; }
        }
        while (Children.Count > node.Children.Count) { Children.RemoveAt(Children.Count - 1); changed = true; }
        return changed;
    }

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
    private HashSet<string> _paths = new(FolderFiles.PathComparer);
    private HashSet<string> _open = new(FolderFiles.PathComparer);
    private string? _active;

    /// <summary>A file (or a project's file) to open.</summary>
    public event Action<string>? OpenRequested;

    /// <summary>A folder to compare with another one.</summary>
    public event Action<string>? CompareRequested;

    /// <summary>The folder on the disk of a folder in the tree; null for what is none (a file, a folder of a solution).</summary>
    internal string? FolderOf(SolutionItem item)
    {
        string? Find(SolutionItem at, string? folder)
        {
            folder = at.Node.Kind switch
            {
                SolutionNodeKind.Project => System.IO.Path.GetDirectoryName(at.Node.Path),
                SolutionNodeKind.Folder => at.Node.Path ?? (folder is null ? null : System.IO.Path.Combine(folder, at.Name)),
                _ => null,
            };
            if (ReferenceEquals(at, item)) return at.Node.Kind == SolutionNodeKind.Folder && Directory.Exists(folder) ? folder : null;
            return at.Children.Select(c => Find(c, folder)).FirstOrDefault(f => f is not null);
        }
        return _root is null ? null : Find(_root, null);
    }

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
        _tree.ContextRequested += (_, e) =>
        {
            if (e.Source is not Visual v || ItemAt(v) is not { } item || FolderOf(item) is not { } folder) return;
            var compare = new MenuItem { Header = Loc.T("Panel.CompareFolder") };
            compare.Click += (_, _) => CompareRequested?.Invoke(folder);
            new ContextMenu { Items = { compare } }.Open(_tree);
            e.Handled = true;
        };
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

    /// <summary>The project the active file is in, else the one chosen in the tree; or null.</summary>
    internal SolutionNode? CurrentProject()
    {
        if (_root is null) return null;
        if (_root.Node.Kind == SolutionNodeKind.Project) return _root.Node; // the window of one project
        var projects = _root.All().Where(i => i.Node.Kind == SolutionNodeKind.Project).ToList();
        bool Has(SolutionItem project, Func<SolutionItem, bool> item) => project.All().Any(item);
        var chosen = _tree.SelectedItem as SolutionItem;
        var ofActive = _active is null ? [] : projects.Where(p => Has(p, i => FolderFiles.PathComparer.Equals(i.Node.Path, _active))).ToList();
        // A file linked into several projects: the one it is chosen in.
        return (ofActive.FirstOrDefault(p => chosen is not null && Has(p, i => ReferenceEquals(i, chosen))) ?? ofActive.FirstOrDefault()
            ?? projects.FirstOrDefault(p => chosen is not null && Has(p, i => ReferenceEquals(i.Node, chosen.Node))))?.Node;
    }

    internal void RequestOpen(SolutionItem item) => Open(item);

    internal TreeView Tree => _tree;
    internal TextBox Filter => _filter;
    internal SolutionItem? Root => _root;

    public void ShowLoading(string name)
    {
        if (_root is not null) return; // read again: the tree stays as it is meanwhile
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
        if (_root is not null && _root.Node.Kind == root.Kind && _root.Node.Path == root.Path)
        {
            if (!_root.Update(root)) return;
        }
        else _root = SolutionItem.From(root);
        _files = _root.All().Where(i => i.IsFile).ToList();
        _paths = _root.All().Select(i => i.Node.Path).OfType<string>().ToHashSet(FolderFiles.PathComparer);
        foreach (var item in _root.All()) Mark(item);
        ApplyFilter();
    }

    /// <summary>Whether the tree has this file or project.</summary>
    internal bool Has(string path) => _paths.Contains(path);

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
            if (_tree.ItemsSource is not SolutionItem[] shown || !ReferenceEquals(shown[0], _root)) _tree.ItemsSource = new[] { _root };
            return;
        }
        // Where in the tree, not where on the disk: a linked file's way there is "..\..".
        var places = new Dictionary<SolutionItem, string>();
        void Place(SolutionItem parent, string place)
        {
            foreach (var child in parent.Children)
                if (child.IsFile) places[child] = place;
                else Place(child, place.Length == 0 ? child.Name : place + System.IO.Path.DirectorySeparatorChar + child.Name);
        }
        Place(_root, "");
        _tree.ItemsSource = _files.Where(f => f.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
            .Select(f =>
            {
                var item = new SolutionItem(f.Node) { Location = places.GetValueOrDefault(f) };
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
            _ => (item.Node.Linked ? "↗" : "·", "DimTextBrush"), // as Visual Studio's arrow on a linked file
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
        if (item.Location is { Length: > 0 } location)
            row.Children.Add(new TextBlock { Text = location, FontSize = 11, VerticalAlignment = VerticalAlignment.Center }.Res(TextBlock.ForegroundProperty, "DimTextBrush"));
        if (item.Node.Path is { } path) ToolTip.SetTip(row, path);
        return row;
    }
}
