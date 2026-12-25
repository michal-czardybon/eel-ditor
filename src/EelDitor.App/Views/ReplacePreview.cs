using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using EelDitor.App.Services;
using EelDitor.Core.Search;

namespace EelDitor.App.Views;

/// <summary>
/// "Replace all" in files or in all open documents, before anything is changed: every match with the text it becomes, each with a check box, and
/// one for each file. Only what is checked is replaced (files on disk cannot be undone).
/// </summary>
internal sealed class ReplacePreview : Window
{
    /// <summary>A file (<see cref="Hit"/> null) or one of its matches.</summary>
    internal sealed class Row
    {
        public required string Path { get; init; }
        public SearchHit? Hit { get; init; }
        public Row? File { get; init; }
        public List<Row> Matches { get; } = [];

        /// <summary>For a file: null when some of its matches are chosen.</summary>
        public bool? Chosen { get; private set; } = true;

        public event Action? Changed;

        public void Choose(bool chosen)
        {
            Set(chosen);
            foreach (var m in Matches) m.Set(chosen);
            File?.Set(File.Matches.All(m => m.Chosen == true) ? true : File.Matches.All(m => m.Chosen == false) ? false : null);
        }

        private void Set(bool? chosen)
        {
            if (Chosen == chosen) return;
            Chosen = chosen;
            Changed?.Invoke();
        }
    }

    private readonly ListBox _list = new() { Background = Brushes.Transparent, FontSize = 12 };
    private readonly TextBlock _count = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _replace = new() { Classes = { "accent" }, Padding = new Thickness(12, 4) };

    public ReplacePreview(IReadOnlyDictionary<string, IReadOnlyList<SearchHit>> hits, bool limited, bool inFiles = true)
    {
        Title = Loc.T(inFiles ? "Find.ReplaceInFiles" : "Find.ReplaceAll");
        _replace.Content = Title;
        this.Res(BackgroundProperty, "ChromeBrush");
        (Width, Height, MinWidth, MinHeight) = (860, 560, 480, 280);
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        foreach (var (path, found) in hits.OrderBy(h => h.Key, StringComparer.OrdinalIgnoreCase))
        {
            var file = new Row { Path = path };
            file.Matches.AddRange(found.Select(h => new Row { Path = path, Hit = h, File = file }));
            Rows.Add(file);
            Rows.AddRange(file.Matches);
        }

        _list.FontFamily = new FontFamily("Consolas, Menlo, DejaVu Sans Mono, Cascadia Mono, monospace");
        // A container taken back while scrolling is given no row (null), as in the results panel.
        _list.ItemTemplate = new FuncDataTemplate<Row?>((row, _) => row is null ? new TextBlock() : Build(row), supportsRecycling: false);
        _list.ItemsSource = Rows;
        _list.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Space || _list.SelectedItem is not Row row) return;
            Choose(row, row.Chosen != true);
            e.Handled = true;
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);

        var cancel = new Button { Content = Loc.T("Button.Cancel"), Padding = new Thickness(12, 4), IsCancel = true };
        cancel.Click += (_, _) => Close();
        _replace.Click += (_, _) =>
        {
            Close(Rows.Where(r => r.Hit is null && r.Chosen != false).ToDictionary(r => r.Path,
                r => (IReadOnlySet<int>)r.Matches.Where(m => m.Chosen == true).Select(m => m.Hit!.Offset).ToHashSet()));
        };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { _replace, cancel } };
        DockPanel.SetDock(buttons, Dock.Right);
        var bottom = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { buttons, _count } };
        var note = new TextBlock
        {
            Text = string.Join(' ', new[] { inFiles ? Loc.T("Find.PreviewNote") : "", limited ? Loc.T("Find.LimitReached", FileSearch.MaxHits) : "" }).Trim(),
            IsVisible = inFiles || limited,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10),
        };
        DockPanel.SetDock(note, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        Content = new DockPanel { Margin = new Thickness(14), Children = { note, bottom, _list } };
        UpdateCount();
    }

    internal List<Row> Rows { get; } = [];

    internal void Choose(Row row, bool chosen)
    {
        row.Choose(chosen);
        UpdateCount();
    }

    private void UpdateCount()
    {
        int chosen = Rows.Count(r => r.Hit is not null && r.Chosen == true), files = Rows.Count(r => r.Hit is null && r.Chosen != false);
        _count.Text = Loc.T("Find.PreviewChosen", chosen, Rows.Count(r => r.Hit is not null), files);
        _replace.IsEnabled = chosen > 0;
    }

    private Control Build(Row row)
    {
        // Three states are only shown: a click on a file with some of its matches chosen chooses them all.
        var box = new CheckBox { IsChecked = row.Chosen, Focusable = false, MinHeight = 0, Padding = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };
        box.Click += (_, _) => Choose(row, row.Chosen != true);
        void Follow() => box.IsChecked = row.Chosen;
        box.Click += (_, _) => Follow();
        box.AttachedToVisualTree += (_, _) => { row.Changed += Follow; Follow(); };
        box.DetachedFromVisualTree += (_, _) => row.Changed -= Follow;
        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (row.Hit is not { } hit)
        {
            text.Text = $"{row.Path}  ({row.Matches.Count})";
            text.FontWeight = FontWeight.SemiBold;
            text.Res(TextBlock.ForegroundProperty, "AccentTextBrush");
        }
        else
        {
            box.Margin = new Thickness(18, 0, 0, 0);
            string line = hit.LineText;
            int s = Math.Clamp(hit.LineMatchStart, 0, line.Length), l = Math.Clamp(hit.LineMatchLength, 0, line.Length - s);
            // Long text before the match would push it out of the window.
            string before = line[..s].TrimStart();
            if (before.Length > 60) before = "…" + before[^60..];
            text.Inlines!.Add(new Run($"{hit.Line,6}  ").Res(TextElement.ForegroundProperty, "DimTextBrush"));
            text.Inlines.Add(new Run(before));
            text.Inlines.Add(new Run(line.Substring(s, l)) { TextDecorations = TextDecorations.Strikethrough }.Res(TextElement.ForegroundProperty, "DimTextBrush"));
            text.Inlines.Add(new Run((hit.Replacement ?? "").ReplaceLineEndings("↵")) { FontWeight = FontWeight.Bold }.Res(TextElement.ForegroundProperty, "AccentTextBrush"));
            text.Inlines.Add(new Run(line[(s + l)..]));
        }
        DockPanel.SetDock(box, Dock.Left);
        return new DockPanel { Children = { box, text } };
    }
}
