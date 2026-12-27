using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using EelDitor.App.Services;
using EelDitor.Core.Git;

namespace EelDitor.App.Views;

/// <summary>
/// The table of commits, one look in the three places that have it: the repository log (<see cref="GitLogWindow"/>), svn's
/// (<see cref="SvnLogWindow"/>) and a file's history in the bottom panel (<see cref="HistoryPanel"/>).
/// </summary>
internal static class LogTable
{
    /// <summary>Widths for columns of so many characters of the font, and the rest for the last one.</summary>
    public static string Columns(FontFamily font, double size, params int[] chars)
    {
        double ch = CharWidth(font, size);
        return string.Join(",", chars.Select(c => ((int)Math.Ceiling(c * ch + 10)).ToString())) + ",*";
    }

    /// <summary>The columns of <see cref="CommitCells"/>: hash, date, author, size (not for svn), subject.</summary>
    public static string CommitColumns(FontFamily font, double size, bool withSize) =>
        withSize ? Columns(font, size, 8, 16, 18, 13) : Columns(font, size, 8, 16, 18);

    public static double ChipSize(double textSize) => textSize - 1.5;

    public static string DateHeader(bool commitDate) => Loc.T(commitDate ? "Git.LogCommitDate" : "Git.LogAuthorDate") + " ⇄";

    public static string[] CommitHeaders(string date, bool withSize) => withSize
        ? [Loc.T("Git.LogHash"), date, Loc.T("Git.LogAuthor"), Loc.T("Git.LogChanges"), Loc.T("Git.LogSubject")]
        : [Loc.T("Git.LogHash"), date, Loc.T("Git.LogAuthor"), Loc.T("Git.LogSubject")];

    public static Control[] CommitCells(GitCommit commit, bool commitDate, double textSize, bool withSize)
    {
        var subject = Cell(commit.Subject);
        Control subjectCell = subject;
        if (commit.Refs.Count > 0)
        {
            var chips = Chips(commit.Refs, ChipSize(textSize), wrap: false);
            DockPanel.SetDock(chips, Dock.Left);
            subjectCell = new DockPanel { Children = { chips, subject } };
        }
        var hash = Cell(commit.ShortHash, "IconAmberBrush");
        var date = Cell((commitDate ? commit.CommitDate ?? commit.Date : commit.Date).LocalDateTime.ToString("yyyy-MM-dd HH:mm"), "DimTextBrush");
        return withSize ? [hash, date, Cell(commit.Author), commit.Stat is { } s ? StatCell(s) : new StackPanel(), subjectCell]
            : [hash, date, Cell(commit.Author), subjectCell];
    }

    /// <summary>The header of the date column switches between the author's date and the commit's.</summary>
    public static void MakeDateSwitch(TextBlock header, Action toggle)
    {
        header.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
        header.Background = Brushes.Transparent;
        ToolTip.SetTip(header, Loc.T("Git.LogDateTip"));
        header.PointerPressed += (_, e) => { toggle(); e.Handled = true; };
    }

    /// <summary>"+12 -3": lines added in green, removed in red; the number of files in the tooltip.</summary>
    public static StackPanel StatCell(GitStat stat)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { Cell("+" + stat.Insertions, "GitAddedBrush"), Cell(" -" + stat.Deletions, "GitDeletedBrush") },
        };
        foreach (var child in panel.Children.OfType<TextBlock>()) ToolTip.SetTip(child, null);
        ToolTip.SetTip(panel, Loc.T("Git.LogStatTip", stat.Files, stat.Insertions, stat.Deletions));
        return panel;
    }

    /// <summary>Branches and tags as small framed labels: HEAD blue, local branches green, remote violet, tags amber.</summary>
    public static Panel Chips(IReadOnlyList<GitRef> refs, double size, bool wrap)
    {
        Panel panel = wrap ? new WrapPanel() : new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var r in refs)
        {
            string brush = r.Kind switch
            {
                GitRefKind.Head => "AccentTextBrush",
                GitRefKind.Branch => "GitAddedBrush",
                GitRefKind.Remote => "IconVioletBrush",
                GitRefKind.Tag => "IconAmberBrush",
                _ => "DimTextBrush",
            };
            var text = new TextBlock { Text = r.Name, FontSize = size, VerticalAlignment = VerticalAlignment.Center, Classes = { "chip" } }
                .Res(TextBlock.ForegroundProperty, brush);
            panel.Children.Add(new Border
            {
                Child = text,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(4, 0),
                Margin = new Thickness(0, 0, 5, wrap ? 2 : 0),
                VerticalAlignment = VerticalAlignment.Center,
            }.Res(Border.BorderBrushProperty, brush));
        }
        return panel;
    }

    /// <summary>The width of one character of the (monospace) font, for columns as wide as their text.</summary>
    public static double CharWidth(FontFamily font, double size)
    {
        try
        {
            var text = new FormattedText("0123456789", System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(font), size, null);
            return text.Width > 0 ? text.Width / 10 : size * 0.6;
        }
        catch (Exception) { return size * 0.6; }
    }

    public static ListBox TableList()
    {
        var list = new ListBox();
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        list.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters = { new Setter(ListBoxItem.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch),
                new Setter(ListBoxItem.PaddingProperty, new Thickness(8, 3)) },
        });
        return list;
    }

    public static DockPanel Section(ListBox list, TextBlock status, Grid header)
    {
        var bar = new Border { Child = header, Padding = new Thickness(8, 5) }.Res(Border.BackgroundProperty, "PanelBrush");
        DockPanel.SetDock(bar, Dock.Top);
        DockPanel.SetDock(status, Dock.Top);
        return new DockPanel { Children = { bar, status, list } };
    }

    public static Grid Row(string columns, params Control[] cells)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions(columns) };
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i].Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(cells[i], i);
            row.Children.Add(cells[i]);
        }
        return row;
    }

    public static Grid Header(string columns, params string[] names) =>
        Row(columns, [.. names.Select(name =>
        {
            var cell = Cell(name);
            cell.FontWeight = FontWeight.SemiBold;
            cell.VerticalAlignment = VerticalAlignment.Center; // the arrows of the date make its cell higher
            ToolTip.SetTip(cell, null);
            return cell;
        })]);

    /// <summary>A table cell: one line, cut with an ellipsis (the whole text in its tooltip), optionally coloured.</summary>
    public static TextBlock Cell(string text, string? brush = null)
    {
        var cell = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(cell, text);
        return brush is null ? cell : cell.Res(TextBlock.ForegroundProperty, brush);
    }

    public static TextBlock Status() => new TextBlock { IsVisible = false, Margin = new Thickness(8), TextWrapping = TextWrapping.Wrap }
        .Res(TextBlock.ForegroundProperty, "DimTextBrush");

    public static void SetStatus(TextBlock control, string? message)
    {
        control.Text = message;
        control.IsVisible = message is not null;
    }
}
