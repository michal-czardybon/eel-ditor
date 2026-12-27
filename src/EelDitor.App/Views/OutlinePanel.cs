using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using EelDitor.App.Services;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

/// <summary>
/// The Contents tab: the headings of the current Markdown document (or the elements, types and functions of another one),
/// indented by level; the one the caret is under is selected. A click (or Enter) goes to the heading.
/// </summary>
public sealed class OutlinePanel : DockPanel
{
    private readonly ListBox _list = new() { Background = Brushes.Transparent };
    private readonly TextBlock _message = new() { FontSize = 12, Margin = new Thickness(8, 6), TextWrapping = TextWrapping.Wrap };
    private IReadOnlyList<Heading> _headings = [];

    /// <summary>The line (from 0) of a heading to go to.</summary>
    public event Action<int>? HeadingChosen;

    public OutlinePanel()
    {
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        _message.Res(TextBlock.ForegroundProperty, "DimTextBrush");
        _list.ItemTemplate = new FuncDataTemplate<Heading?>((h, _) =>
        {
            var text = new TextBlock
            {
                Text = h?.Text,
                FontSize = 13,
                FontWeight = h?.Level == 1 && !ShowsCode ? FontWeight.SemiBold : FontWeight.Normal,
                Margin = new Thickness(((h?.Level ?? 1) - 1) * 14, 0, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTip.SetTip(text, h?.Text);
            return text;
        });
        SetDock(_message, Dock.Top);
        Children.Add(_message);
        Children.Add(_list);
        _list.AddHandler(TappedEvent, (_, e) =>
        {
            if ((e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is Heading h) HeadingChosen?.Invoke(h.Line);
        });
        _list.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || _list.SelectedItem is not Heading h) return;
            e.Handled = true;
            HeadingChosen?.Invoke(h.Line);
        };
        ShowMessage(Loc.T("Outline.NotAvailable"));
    }

    /// <summary>The entries are not headings: those of the first level (each function of a C file) are not titles, so not bold.</summary>
    internal bool ShowsCode { get; set; }

    internal IReadOnlyList<Heading> Headings => _headings;
    internal Heading? Current => _list.SelectedItem as Heading;
    internal string? Message => _message.IsVisible ? _message.Text : null;

    /// <summary>The headings of a document; the same ones as before leave the list (its scrolling) alone.</summary>
    public void Show(IReadOnlyList<Heading> headings, int caretLine, bool code = false)
    {
        if (ShowsCode != code) ShowMessage(""); // the rows are made anew
        ShowsCode = code;
        if (!_headings.SequenceEqual(headings)) _list.ItemsSource = _headings = headings;
        _message.Text = Loc.T(code ? "Outline.EmptyCode" : "Outline.Empty");
        _message.IsVisible = headings.Count == 0;
        MarkCurrent(caretLine);
    }

    public void ShowMessage(string message)
    {
        ShowsCode = false;
        _list.ItemsSource = _headings = [];
        _message.Text = message;
        _message.IsVisible = message.Length > 0;
    }

    /// <summary>Selects the heading that line <paramref name="caretLine"/> (from 0) is under.</summary>
    public void MarkCurrent(int caretLine)
    {
        int index = -1;
        while (index + 1 < _headings.Count && _headings[index + 1].Line <= caretLine) index++;
        if (_list.SelectedIndex == index) return;
        _list.SelectedIndex = index;
        if (index >= 0) _list.ScrollIntoView(index);
    }
}
