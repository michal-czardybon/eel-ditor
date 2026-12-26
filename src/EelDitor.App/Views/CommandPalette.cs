using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using EelDitor.App.Services;

namespace EelDitor.App.Views;

/// <summary>A command as it stands in the menus: the top menu and the whole way to it ("Edit › Case").</summary>
internal sealed record MenuCommand(string Menu, string Path, AppCommand Command);

/// <summary>
/// Find a command (Ctrl+Space): every command of the menus, filtered by the words typed, with its menu and shortcut; Enter
/// runs it. Commands that cannot run now are dimmed and last, so that they can be found (and their menu learnt).
/// </summary>
internal sealed class CommandPalette
{
    internal sealed record Row(MenuCommand Item, bool Enabled, bool Checked, string Search, string SearchLabel);

    private readonly Popup _popup;
    private readonly ListBox _list = new() { MaxHeight = 420, Background = Brushes.Transparent };
    private readonly TextBox _filter = new() { Margin = new Thickness(6), FontSize = 13, Watermark = Loc.T("Palette.Filter") };
    private readonly Action<AppCommand> _run;
    private List<Row> _all = [];

    public CommandPalette(Control placementTarget, Action<AppCommand> run)
    {
        _run = run;
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _list.ItemTemplate = new FuncDataTemplate<Row?>((r, _) => r is null ? new Panel() : RowView(r));
        _list.AddHandler(InputElement.TappedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null) Commit();
        });
        _filter.TextChanged += (_, _) => ApplyFilter();
        _filter.KeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Down: Move(1); break;
                case Key.Up: Move(-1); break;
                case Key.PageDown: Move(10); break;
                case Key.PageUp: Move(-10); break;
                case Key.Enter: Commit(); break;
                case Key.Escape: _popup!.IsOpen = false; break;
                case Key.Space when Shortcuts.HasCommand(e.KeyModifiers): _popup!.IsOpen = false; break; // the shortcut again
                default: return;
            }
            e.Handled = true;
        };
        var panel = new DockPanel { Width = 620 };
        DockPanel.SetDock(_filter, Dock.Top);
        panel.Children.Add(_filter);
        panel.Children.Add(_list);
        _popup = new Popup
        {
            PlacementTarget = placementTarget,
            Placement = PlacementMode.Center,
            IsLightDismissEnabled = true,
            Child = new Border
            {
                Child = panel,
                Padding = new Thickness(4),
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                BoxShadow = BoxShadows.Parse("0 4 16 0 #60000000"),
            }.Res(Border.BorderBrushProperty, "BorderSubtleBrush").Res(Border.BackgroundProperty, "PanelBrush"),
        };
    }

    public Popup Popup => _popup;

    internal TextBox Filter => _filter;
    internal IReadOnlyList<Row> Shown => _list.ItemsSource as IReadOnlyList<Row> ?? [];

    /// <summary>What can run is asked before the box takes the keyboard: some commands depend on where it is.</summary>
    public void Show(IEnumerable<MenuCommand> commands)
    {
        _all = commands.DistinctBy(c => c.Command.Id).Select(c => new Row(c, c.Command.CanExecute?.Invoke() ?? true,
            c.Command.IsChecked?.Invoke() == true, Plain(c.Command.Label + " " + c.Path), Plain(c.Command.Label))).ToList();
        _filter.Text = "";
        ApplyFilter();
        _popup.IsOpen = true;
        _filter.Focus();
    }

    /// <summary>Lower case without diacritics: "zamien" finds "Zamień", "lamanie" finds "Łamanie".</summary>
    internal static string Plain(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text.ToLowerInvariant().Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c is 'ł' ? 'l' : c);
        return sb.ToString();
    }

    /// <summary>The rows with every word typed, in the command's name or its menus: names first, then what can run now.</summary>
    internal static List<Row> Matching(IEnumerable<Row> rows, string text)
    {
        var words = Plain(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return rows.Where(r => words.All(r.Search.Contains))
            .OrderBy(r => r.Enabled ? 0 : 1)
            .ThenBy(r => words.Length == 0 ? 0
                : r.SearchLabel.StartsWith(words[0], StringComparison.Ordinal) ? 0
                : words.All(w => (" " + r.SearchLabel).Contains(" " + w)) ? 1
                : words.All(r.SearchLabel.Contains) ? 2 : 3)
            .ToList();
    }

    private void ApplyFilter()
    {
        var rows = Matching(_all, _filter.Text ?? "");
        _list.ItemsSource = rows;
        _list.SelectedIndex = rows.Count > 0 ? 0 : -1;
        if (rows.Count > 0) _list.ScrollIntoView(0);
    }

    private void Move(int delta)
    {
        int n = _list.ItemCount;
        if (n == 0) return;
        _list.SelectedIndex = Math.Abs(delta) == 1 ? (_list.SelectedIndex + delta + n) % n : Math.Clamp(_list.SelectedIndex + delta, 0, n - 1);
        _list.ScrollIntoView(_list.SelectedIndex);
    }

    private void Commit()
    {
        if (_list.SelectedItem is not Row { Enabled: true } row) return;
        _popup.IsOpen = false;
        _run(row.Item.Command);
    }

    private static Control RowView(Row r)
    {
        var name = new TextBlock { Text = (r.Checked ? "✓ " : "") + r.Item.Command.Label, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
        var path = new TextBlock { Text = r.Item.Path, FontSize = 11, Opacity = 0.6, Margin = new Thickness(10, 0), VerticalAlignment = VerticalAlignment.Center };
        var keys = new TextBlock { Text = r.Item.Command.GestureText is { } g ? ShortcutsPopup.Pretty(g) : "", FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(path, 1);
        Grid.SetColumn(keys, 2);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Opacity = r.Enabled ? 1 : 0.45, Children = { name, path, keys } };
        if (r.Item.Command.TooltipKey is { } tip) ToolTip.SetTip(row, Loc.T(tip));
        return row;
    }
}
