using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Text;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

/// <summary>
/// The Tab key, the width of a tab and the line endings of new documents, with a sample drawn as the editor would draw it.
/// Nothing here changes the text of a file: that is what the commands in the Edit menu are for.
/// </summary>
public sealed class IndentationWindow : Window
{
    private const int WidestTab = 16;

    private static readonly string[] SampleLines = ["if (ready)", "{", "\tstart();", "\twhile (busy)", "\t\twait();", "}"];

    private readonly RadioButton _tabs = new() { Name = "IndentTabs", Content = Loc.T("Indent.UseTabs"), GroupName = "Indent" };
    private readonly RadioButton _spaces = new() { Name = "IndentSpaces", Content = Loc.T("Indent.UseSpaces"), GroupName = "Indent" };
    private readonly NumericUpDown _width;
    private readonly ComboBox _eol;
    private readonly WhitespaceMarks _marks;
    private readonly int _oldWidth;

    /// <summary>The choices of line endings; null: the system's.</summary>
    private static readonly EolKind?[] Eols = [null, EolKind.CrLf, EolKind.Lf];

    public IndentationWindow(AppSettings s, EditorPalette palette)
    {
        Title = Loc.T("Menu.Settings.Indent");
        this.Res(BackgroundProperty, "ChromeBrush");
        Width = 600;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _oldWidth = Math.Clamp(s.TabSize, 1, WidestTab);
        _spaces.IsChecked = s.UseSpaces;
        _tabs.IsChecked = !s.UseSpaces;
        _width = new NumericUpDown
        {
            Name = "IndentWidth", Value = _oldWidth, Minimum = 1, Maximum = WidestTab, Increment = 1, FormatString = "0", HorizontalAlignment = HorizontalAlignment.Left, Width = 110,
        };
        _eol = new ComboBox
        {
            Name = "NewLineEndings",
            ItemsSource = Eols.Select(e => e?.DisplayName() ?? Loc.T("Settings.EolSystem", EolConverter.PlatformDefault.DisplayName())).ToList(),
            SelectedIndex = Math.Max(0, Array.IndexOf(Eols, s.NewLineEndings)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        Sample = new TextEditor
        {
            Name = "IndentSample",
            FontFamily = new FontFamily(s.FontFamily),
            FontSize = s.FontSize,
            Foreground = palette.Foreground,
            Background = Brushes.Transparent,
            IsReadOnly = true,
            Focusable = false,
            IsHitTestVisible = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        Sample.Options.HighlightCurrentLine = false;
        Sample.Options.EnableHyperlinks = Sample.Options.EnableEmailHyperlinks = false;
        _marks = new WhitespaceMarks(Sample) { Spaces = true, LineEnds = true, Brush = palette.Whitespace };
        var sampleBox = new Border { Child = Sample, Padding = new Thickness(8, 6), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3) }
            .Res(Border.BorderBrushProperty, "BorderSubtleBrush").Res(Border.BackgroundProperty, "EditorBrush");

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(20) };
        int row = 0;
        void Row(string key, params Control[] controls)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var label = new TextBlock { Text = Loc.T(key), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 16, 6) };
            var panel = new StackPanel { Margin = new Thickness(0, 4) };
            panel.Children.AddRange(controls);
            Grid.SetRow(label, row);
            Grid.SetRow(panel, row++);
            Grid.SetColumn(panel, 1);
            grid.Children.Add(label);
            grid.Children.Add(panel);
        }
        static TextBlock Note(string key) =>
            new TextBlock { Text = Loc.T(key), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }.Res(TextBlock.ForegroundProperty, "DimTextBrush");
        Row("Settings.TabKey", _tabs, _spaces);
        Row("Settings.TabSize", _width, Note("Settings.TabSizeHelp"));
        Row("Settings.NewLineEndings", _eol, Note("Settings.NewLineEndingsHelp"));
        Row("Settings.Sample", sampleBox);

        _spaces.IsCheckedChanged += (_, _) => UpdateSample();
        _width.ValueChanged += (_, _) => UpdateSample();
        _eol.SelectionChanged += (_, _) => UpdateSample();
        UpdateSample();

        var ok = new Button { Content = Loc.T("Button.Ok"), MinWidth = 90, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Classes.Add("accent");
        var cancel = new Button { Content = Loc.T("Button.Cancel"), MinWidth = 90, IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center };
        ok.Click += (_, _) =>
        {
            s.UseSpaces = UsesSpaces;
            s.TabSize = IndentWidth;
            s.NewLineEndings = LineEndings;
            Saved = true;
            Close();
        };
        cancel.Click += (_, _) => Close();
        Content = new StackPanel
        {
            Children =
            {
                grid,
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(20, 0, 20, 20), Children = { ok, cancel } },
            },
        };
    }

    public bool Saved { get; private set; }

    internal TextEditor Sample { get; }

    private bool UsesSpaces => _spaces.IsChecked == true;
    private int IndentWidth => (int)(_width.Value ?? _oldWidth); // null: the box is empty while a number is typed
    private EolKind? LineEndings => Eols[Math.Max(0, _eol.SelectedIndex)];

    /// <summary>The sample as it would be typed with these settings, its line ends included.</summary>
    private void UpdateSample()
    {
        string indent = UsesSpaces ? new string(' ', IndentWidth) : "\t";
        string end = (LineEndings ?? EolConverter.PlatformDefault).ToNewLine();
        Sample.Options.IndentationSize = IndentWidth;
        Sample.Document = new TextDocument(string.Join(end, SampleLines).Replace("\t", indent));
        _marks.InvalidateVisual();
    }
}
