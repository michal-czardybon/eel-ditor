using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using AvaloniaEdit.Document;
using EelDitor.App.Documents;
using EelDitor.App.Services;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

/// <summary>
/// How new paragraphs are broken: a combo box on the toolbar (prose files only). Converting a file that exists is in
/// Edit → Line breaks at edit.
/// </summary>
public partial class MainWindow
{
    private static readonly WrapMode[] ParagraphModes = [WrapMode.OneLine, WrapMode.Width80, WrapMode.Width100, WrapMode.Width120, WrapMode.Sentences];

    private ComboBox? _wrapCombo;
    private readonly List<Control> _paragraphTools = [];
    private bool _updatingWrapCombo;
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

    private void BuildParagraphTools(Action separator)
    {
        int start = Toolbar.Children.Count;
        separator();
        // A short name: with the table's buttons the longer one ("Line breaks at edit") did not fit a window of 1100 px.
        var label = new TextBlock { Text = Loc.T("Wrap.ComboLabel"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 2, 0) };
        ToolTip.SetTip(label, Loc.T("Wrap.Tip"));
        Toolbar.Children.Add(label);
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
        ToolTip.SetTip(_wrapCombo, Loc.T("Wrap.Tip"));
        _wrapCombo.SelectionChanged += (_, _) =>
        {
            if (_updatingWrapCombo || _wrapCombo.SelectedIndex < 0) return;
            SetParagraphWrap(ParagraphModes[_wrapCombo.SelectedIndex]);
            Editor.Focus();
        };
        Toolbar.Children.Add(_wrapCombo);

        _paragraphTools.AddRange(Toolbar.Children.Skip(start).OfType<Control>());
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
        foreach (var c in _paragraphTools) c.IsVisible = prose;
        if (_wrapCombo is not null)
        {
            _updatingWrapCombo = true;
            _wrapCombo.SelectedIndex = Array.IndexOf(ParagraphModes, _settings.ParagraphWrap);
            ToolTip.SetTip(_wrapCombo, ParagraphOptionLabel(_settings.ParagraphWrap) + Environment.NewLine + Loc.T("Wrap.Tip"));
            _updatingWrapCombo = false;
        }

        StatusLongest.IsVisible = StatusLongestSep.IsVisible = d is { IsMarkdown: true, IsLarge: false };
        if (prose && d is not null) StatusLongest.Text = Loc.T("Status.Longest", CachedLongestLine(d.Document).ToString("N0"));
    }
}
