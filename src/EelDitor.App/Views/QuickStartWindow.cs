using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using EelDitor.App.Editor;
using EelDitor.App.Services;
using EelDitor.Core.Html;
using EelDitor.Markdown;

namespace EelDitor.App.Views;

/// <summary>
/// Help → Quick introduction: what Eel-ditor does differently, on one page. The text is Markdown in the translations
/// (Help.Intro.Text), drawn as the HTML preview draws it. It is not modal, so that what it describes can be tried.
/// </summary>
public sealed class QuickStartWindow : Window
{
    /// <summary>The page (tests).</summary>
    internal StackPanel Page { get; } = new() { Margin = new Thickness(24, 8, 24, 24) };

    internal QuickStartWindow(EditorPalette palette, FontFamily mono)
    {
        Title = Loc.T("Menu.Help.Intro");
        this.Res(BackgroundProperty, "ChromeBrush");
        Width = 640;
        Height = 660;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var html = HtmlParser.Parse(MarkdownHtml.Body(Text()));
        new HtmlRenderer(palette, 14, mono, null, 560, _ => { }).RenderAsync(html.Find("body") ?? html, Page, false, default)
            .AsTask().GetAwaiter().GetResult();
        Content = new ScrollViewer { Content = Page, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
    }

    /// <summary>The text, with the names of menus and options as the window shows them and the system's names of keys.</summary>
    internal static string Text()
    {
        string text = Loc.T("Help.Intro.Text", Loc.T("Menu.File"), Loc.T("Side.Files"), Loc.T("Menu.View.WordWrap"), Loc.T("Wrap.ComboLabel").TrimEnd(':'));
        foreach (string key in (string[])["Ctrl", "Alt", "Shift"])
            text = key == "Ctrl" ? text.Replace("Ctrl+Tab", "\u0001").Replace("Ctrl+", Shortcuts.ModifierName(key) + "+").Replace("\u0001", "Ctrl+Tab") // stays Ctrl on macOS
                : text.Replace(key + "+", Shortcuts.ModifierName(key) + "+");
        return text;
    }
}
