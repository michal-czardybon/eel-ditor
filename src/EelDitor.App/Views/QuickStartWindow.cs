using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Html;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

/// <summary>
/// The welcome screen, shown once at the first start and from Help → Quick introduction: a greeting and what Eel-ditor does
/// differently, on one screen without scrolling. The text is Markdown in the translations (Help.Intro.Text), each
/// "##" section a block of two columns. It is not modal, so that what it describes can be tried.
/// </summary>
public sealed class QuickStartWindow : Window
{
    /// <summary>The blocks of the page (tests).</summary>
    internal Grid Sections { get; } = new() { ColumnDefinitions = new ColumnDefinitions("*,32,*") };

    internal QuickStartWindow(EditorPalette palette, FontFamily mono)
    {
        Title = Loc.T("Menu.Help.Intro");
        this.Res(BackgroundProperty, "ChromeBrush");
        Width = 1080;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var parts = SectionTexts();
        for (int i = 0; i < parts.Length; i++)
        {
            if (i % 2 == 0) Sections.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var block = new StackPanel();
            var html = HtmlParser.Parse(MarkdownHtml.Body("### " + parts[i]));
            new HtmlRenderer(palette, 14, mono, null, 480, _ => { }).RenderAsync(html.Find("body") ?? html, block, false, default)
                .AsTask().GetAwaiter().GetResult();
            Grid.SetRow(block, i / 2);
            Grid.SetColumn(block, i % 2 * 2);
            Sections.Children.Add(block);
        }

        var start = new Button { Content = Loc.T("Help.Intro.Start"), MinWidth = 120, IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
        start.Classes.Add("accent");
        start.Click += (_, _) => Close();
        var foot = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(start, Dock.Right);
        foot.Children.Add(start);
        foot.Children.Add(new TextBlock { Text = Loc.T("Help.Intro.Again", Loc.T("Menu.Help"), Loc.T("Menu.Help.Intro")), FontSize = 13, VerticalAlignment = VerticalAlignment.Center }
            .Res(TextBlock.ForegroundProperty, "DimTextBrush"));

        // On a screen too low for the page it scrolls; elsewhere it is as high as its text.
        Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = 900,
            Content = new StackPanel
            {
                Margin = new Thickness(28, 14, 28, 14),
                Children =
                {
                    new TextBlock { Text = Loc.T("Help.Intro.Title"), FontSize = 28, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = Loc.T("Help.Intro.Tagline"), FontSize = 15, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 6) }
                        .Res(TextBlock.ForegroundProperty, "DimTextBrush"),
                    Sections,
                    foot,
                },
            },
        };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
    }

    private static string[] SectionTexts() =>
        Text().Split("## ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>The text, with the names of menus and options as the window shows them and the system's names of keys.</summary>
    internal static string Text()
    {
        string text = Loc.T("Help.Intro.Text", Loc.T("Menu.View.WordWrap"), ShortcutsPopup.Pretty(CommandPaletteGesture),
            Loc.T("Side.Files"), Loc.T("Side.Git"), Loc.T("Side.Map"), Loc.T("Side.Outline"), Loc.T("Menu.View.Preview"));
        foreach (string key in (string[])["Alt", "Shift"]) text = text.Replace(key + "+", Shortcuts.ModifierName(key) + "+");
        return text;
    }

    /// <summary>
    /// Find a command: Ctrl+Space, as in Aurora Vision Studio (the user's choice). On macOS Cmd+Space is Spotlight and
    /// Ctrl+Space switches the keyboard's language, so it is Cmd+Shift+P there, as in other Mac editors.
    /// </summary>
    internal static string CommandPaletteGesture => Shortcuts.IsMac ? "Ctrl+Shift+P" : "Ctrl+Space";
}
