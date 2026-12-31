using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

/// <summary>
/// How new paragraphs are broken: a combo box on the toolbar (prose files only), or a button with a
/// menu where the toolbar has no room for it. Converting a file that exists is in
/// Edit → Line breaks at edit.
/// </summary>
public partial class MainWindow
{
    private static readonly WrapMode[] ParagraphModes = [WrapMode.OneLine, WrapMode.Width80, WrapMode.Width100, WrapMode.Width120, WrapMode.Sentences];

    private Button? _wrapButton;
    private ComboBox? _wrapCombo;
    private TextBlock? _wrapLabel;
    private bool _updatingWrapCombo, _wrapToolsNarrow;
    private double _wrapComboWidth;
    private readonly List<Control> _paragraphTools = [];
    private CancellationTokenSource? _textSettled;

    /// <summary>Runs <see cref="OnTextSettled"/> 600 ms after the last change (each change restarts the wait).</summary>
    private void ScheduleTextSettled()
    {
        _textSettled?.Cancel();
        var cts = _textSettled = new CancellationTokenSource();
        _ = Task.Delay(600, cts.Token).ContinueWith(t =>
        {
            if (!t.IsCanceled) Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (!cts.IsCancellationRequested) OnTextSettled(); });
        }, TaskScheduler.Default);
    }

    /// <summary>The setting for new text (tests).</summary>
    internal ComboBox? ParagraphCombo => _wrapCombo;

    /// <summary>The button in place of the combo box on a narrow toolbar (tests).</summary>
    internal Button? ParagraphButton => _wrapButton;

    /// <summary>An option of the setting: "Disabled (one line per paragraph)", "80 columns", "Break after each sentence"…</summary>
    internal static string ParagraphOptionLabel(WrapMode mode) => mode switch
    {
        WrapMode.OneLine => Loc.T("Wrap.OptionOneLine"),
        WrapMode.Sentences => Loc.T("Wrap.OptionSentences"),
        _ => ParagraphModeLabel(mode),
    };

    /// <summary>An option as shown in the toolbar's combo box: "Disabled" (the full text is in the tooltip).</summary>
    internal static string ParagraphComboLabel(WrapMode mode) => mode switch
    {
        WrapMode.OneLine => Loc.T("Wrap.OptionOneLineShort"),
        WrapMode.Sentences => Loc.T("Wrap.OptionSentencesShort"),
        _ => ParagraphOptionLabel(mode),
    };

    /// <summary>A width or style, short: "80 columns", "Sentence per line"…</summary>
    private static string ParagraphModeLabel(WrapMode mode) => Loc.T(mode switch
    {
        WrapMode.Width80 => "Wrap.Short80",
        WrapMode.Width100 => "Wrap.Short100",
        WrapMode.Width120 => "Wrap.Short120",
        WrapMode.Sentences => "Wrap.ShortSentences",
        _ => "Wrap.ShortOneLine",
    });

    /// <summary>
    /// The combo box with its label takes over 250 px: in half a Full HD screen the table's buttons did not fit. When they do not,
    /// the label gets shorter; when that is not enough, a button as small as the others takes the place of both, with the
    /// options in a menu and the one in use in its tooltip (user's decision: only then, not always).
    /// </summary>
    private void BuildParagraphTools(Action separator)
    {
        int start = Toolbar.Children.Count;
        separator();
        _wrapLabel = new TextBlock { Text = WrapLabelFull, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 2, 0) };
        ToolTip.SetTip(_wrapLabel, Loc.T("Wrap.Tip"));
        Toolbar.Children.Add(_wrapLabel);
        _wrapCombo = new ComboBox
        {
            ItemsSource = ParagraphModes.Select(ParagraphComboLabel).ToList(),
            FontSize = 12,
            MinWidth = 150,
            Height = 26,
            Padding = new Thickness(8, 0, 4, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(2, 0),
        };
        _wrapCombo.SelectionChanged += (_, _) =>
        {
            if (_updatingWrapCombo || _wrapCombo.SelectedIndex < 0) return;
            SetParagraphWrap(ParagraphModes[_wrapCombo.SelectedIndex]);
            Editor.Focus();
        };
        Toolbar.Children.Add(_wrapCombo);
        var icon = new PathIcon { Data = (Geometry)this.FindResource("IconLineBreaks")! }.Res(PathIcon.ForegroundProperty, "IconGrayBrush");
        var arrow = new TextBlock { Text = "▾", FontSize = 10, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3, 0, 0, 0) };
        _wrapButton = new Button { Classes = { "tool" }, Content = new StackPanel { Orientation = Orientation.Horizontal, Children = { icon, arrow } } };
        _wrapButton.Click += (_, _) =>
        {
            var menu = new ContextMenu { Placement = PlacementMode.BottomEdgeAlignedLeft };
            foreach (string id in (string[])["wrap.oneLine", "wrap.80", "wrap.100", "wrap.120", "wrap.sentences"]) menu.Items.Add(Item(id, track: false));
            menu.Open(_wrapButton);
        };
        Toolbar.Children.Add(_wrapButton);

        _paragraphTools.AddRange(Toolbar.Children.Skip(start).OfType<Control>());
        ShowParagraphTools(false); // until a document is shown
        // After every layout: the window's width changes, and buttons come and go (a table, a comparison).
        Toolbar.LayoutUpdated += (_, _) => FitParagraphTools();
    }

    private static string WrapLabelFull => Loc.T("Wrap.Menu") + ":";

    /// <summary>The label of the setting as shown now (tests).</summary>
    internal string? ParagraphLabel => _wrapLabel?.Text;

    /// <summary>
    /// The combo box with its full label when all the toolbar fits with them, else with the short label, else the button. The
    /// room is counted from the other buttons, the width the combo box had and the widths of both texts, never from what is
    /// shown now, so the three cannot take turns.
    /// </summary>
    private void FitParagraphTools()
    {
        if (_wrapCombo is not { } combo || _wrapLabel is not { } label || _wrapButton is not { } button) return;
        if ((!combo.IsVisible && !button.IsVisible) || ToolbarHost.Bounds.Width <= 0) return;
        if (combo.IsVisible && combo.DesiredSize.Width > 0) _wrapComboWidth = combo.DesiredSize.Width;
        double others = Toolbar.Children.Where(c => c.IsVisible && c != combo && c != label && c != button).Sum(c => c.DesiredSize.Width);
        double room = ToolbarHost.Bounds.Width - ToolbarHost.Padding.Left - ToolbarHost.Padding.Right;
        double With(string text) => others + _wrapComboWidth + label.Margin.Left + label.Margin.Right + Math.Ceiling(LabelWidth(text, label));
        string full = WrapLabelFull, brief = Loc.T("Wrap.ComboLabel");
        label.Text = With(full) <= room ? full : brief;
        bool narrow = With(brief) > room;
        if (narrow == _wrapToolsNarrow) return;
        _wrapToolsNarrow = narrow;
        ShowParagraphTools(true);
    }

    private readonly Dictionary<(string Text, FontFamily Font, double Size), double> _labelWidths = [];

    /// <summary>Measured once: the toolbar is looked at after every layout of the window, so at each key.</summary>
    private double LabelWidth(string text, TextBlock label)
    {
        var key = (text, label.FontFamily, label.FontSize);
        return _labelWidths.TryGetValue(key, out double width) ? width : _labelWidths[key] = new FormattedText(text,
            System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(label.FontFamily), label.FontSize, null).Width;
    }

    private void ShowParagraphTools(bool prose)
    {
        foreach (var c in _paragraphTools)
            c.IsVisible = prose && (c == _wrapButton ? _wrapToolsNarrow : (c != _wrapCombo && c != _wrapLabel) || !_wrapToolsNarrow);
    }

    private (TextDocument Document, ITextSourceVersion Version, int Longest)? _longestCache;

    /// <summary>The length of the longest line, recomputed when the text changes.</summary>
    private int CachedLongestLine(TextDocument doc)
    {
        if (_longestCache is { } c && ReferenceEquals(c.Document, doc) && c.Version.BelongsToSameDocumentAs(doc.Version) && c.Version.CompareAge(doc.Version) == 0)
            return c.Longest;
        int longest = LongestLine(doc);
        _longestCache = (doc, doc.Version, longest);
        return longest;
    }

    /// <summary>
    /// Notices about a state of the text go when the text changes (also by Ctrl+Z): "Split 8 long lines…" is about
    /// the text right after the split.
    /// </summary>
    private void DropStaleNotices()
    {
        if (_active is not { ReflowNotice: not null } d) return;
        var now = d.Document.Version;
        if (d.ReflowVersion is { } v && v.BelongsToSameDocumentAs(now) && v.CompareAge(now) == 0) return;
        d.ReflowNotice = null;
        d.ReflowVersion = null;
        UpdateInfoBar();
    }

    /// <summary>A moment after typing stops: what is derived from the whole text.</summary>
    private void OnTextSettled()
    {
        RefreshFindCount();
        RefreshEolState();
        UpdateParagraphTools();
    }

    /// <summary>
    /// The line endings as they are in the text now: after Ctrl+Z of "Convert to LF" the file is mixed again, and the
    /// status bar and the mixed-endings bar must say so.
    /// </summary>
    private void RefreshEolState()
    {
        if (_active is not { } d) return;
        var doc = d.Document;
        int crlf = 0, lf = 0, cr = 0;
        foreach (var line in doc.Lines)
        {
            if (line.DelimiterLength == 2) crlf++;
            else if (line.DelimiterLength == 1) { if (doc.GetCharAt(line.EndOffset) == '\n') lf++; else cr++; }
        }
        if (crlf + lf + cr == 0) return;
        bool mixed = (crlf > 0 ? 1 : 0) + (lf > 0 ? 1 : 0) + (cr > 0 ? 1 : 0) > 1;
        var dominant = crlf >= lf && crlf >= cr ? Core.Text.EolKind.CrLf : lf >= cr ? Core.Text.EolKind.Lf : Core.Text.EolKind.Cr;
        if (mixed == d.EolMixed && (mixed || dominant == d.Eol)) return;
        d.EolMixed = mixed;
        if (!mixed || !d.EolMixedAccepted) d.Eol = dominant;
        UpdateStatus();
        UpdateInfoBar();
    }

    private void UpdateParagraphTools()
    {
        var d = _active;
        bool prose = d is not null && IsProseDocument(d) && !d.IsLarge;
        ShowParagraphTools(prose);
        if (_wrapCombo is not null)
        {
            _updatingWrapCombo = true;
            _wrapCombo.SelectedIndex = Array.IndexOf(ParagraphModes, _settings.ParagraphWrap);
            ToolTip.SetTip(_wrapCombo, ParagraphOptionLabel(_settings.ParagraphWrap) + Environment.NewLine + Loc.T("Wrap.Tip"));
            _updatingWrapCombo = false;
        }
        if (_wrapButton is not null)
            ToolTip.SetTip(_wrapButton, Loc.T("Wrap.Menu") + ": " + ParagraphOptionLabel(_settings.ParagraphWrap) + Environment.NewLine + Loc.T("Wrap.Tip"));
        UpdateOutline();

        StatusLongest.IsVisible = StatusLongestSep.IsVisible = d is { IsMarkdown: true, IsLarge: false };
        if (prose && d is not null) StatusLongest.Text = Loc.T("Status.Longest", CachedLongestLine(d.Document).ToString("N0"));
    }
}
