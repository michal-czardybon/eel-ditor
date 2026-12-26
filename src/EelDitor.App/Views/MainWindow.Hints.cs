using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Threading;
using EelDitor.App.Services;

namespace EelDitor.App.Views;

/// <summary>
/// Hints: a bubble (a tooltip) next to a feature that is easy to miss, shown when what the user is doing would go better with it,
/// once ever (kept in the settings). The first one: the map while browsing a comparison.
/// </summary>
public partial class MainWindow
{
    /// <summary>How long a comparison is browsed (scrolled, F7) before the map is suggested.</summary>
    internal static readonly TimeSpan MapHintAfter = TimeSpan.FromSeconds(5);

    /// <summary>A pause this long in browsing starts the count again.</summary>
    private static readonly TimeSpan BrowsingPause = TimeSpan.FromSeconds(3);

    internal const string MapHint = "map";

    /// <summary>The clock (tests set their own).</summary>
    internal Func<DateTime> HintClock { get; set; } = () => DateTime.UtcNow;

    private DateTime? _diffBrowsingSince;
    private DateTime _diffBrowsedLast;

    /// <summary>The control whose hint bubble is open (tests).</summary>
    internal Control? ShownHint { get; private set; }

    private object? _tipBeforeHint;
    private DispatcherTimer? _hintTimer;

    /// <summary>How long a hint bubble stays.</summary>
    private static readonly TimeSpan HintShownFor = TimeSpan.FromSeconds(10);

    private bool MapShown => MainGrid.ColumnDefinitions[0].Width.Value > 0 && ReferenceEquals(SideTabs.SelectedItem, MapTab);

    /// <summary>The comparison was scrolled or moved through: after a while of it, the map is suggested.</summary>
    internal void NoteDiffBrowsing()
    {
        if (_settings.SeenHints.Contains(MapHint) || _diffView is null || MapShown || !MapTab.IsVisible) return;
        var now = HintClock();
        if (_diffBrowsingSince is null || now - _diffBrowsedLast > BrowsingPause) _diffBrowsingSince = now;
        _diffBrowsedLast = now;
        if (now - _diffBrowsingSince < MapHintAfter) return;
        // The tab's header is where the bubble points: a hidden side panel has none on screen.
        if (MainGrid.ColumnDefinitions[0].Width.Value == 0) return;
        ShowHint(MapHint, MapTab, Loc.T("Hint.Map"));
    }

    /// <summary>
    /// Shows a hint by <paramref name="anchor"/> as its tooltip, unless it was shown before; it is not shown again.
    /// Only a bubble (user's decision): no buttons, it takes neither the keyboard nor clicks, and goes by itself.
    /// </summary>
    private void ShowHint(string id, Control anchor, string text)
    {
        if (_settings.SeenHints.Contains(id) || ShownHint is not null) return;
        _settings.SeenHints.Add(id);
        SettingsStore.Save(_settings);
        _tipBeforeHint = ToolTip.GetTip(anchor);
        ToolTip.SetTip(anchor, text);
        ToolTip.SetPlacement(anchor, PlacementMode.Bottom);
        ToolTip.SetIsOpen(anchor, true);
        ShownHint = anchor;
        _hintTimer?.Stop();
        _hintTimer = new DispatcherTimer(HintShownFor, DispatcherPriority.Background, (_, _) => HideHint());
        _hintTimer.Start();
    }

    /// <summary>The hint bubble goes; the control's own tooltip comes back.</summary>
    internal void HideHint()
    {
        _hintTimer?.Stop();
        _hintTimer = null;
        if (ShownHint is not { } anchor) return;
        ToolTip.SetIsOpen(anchor, false);
        ToolTip.SetTip(anchor, _tipBeforeHint);
        _tipBeforeHint = null;
        ShownHint = null;
    }

    /// <summary>The map was opened: its hint is no longer needed (nor shown later).</summary>
    private void OnSideTabShown(object? tab)
    {
        if (ReferenceEquals(tab, OutlineTab)) UpdateOutline();
        if (ReferenceEquals(tab, MapTab))
        {
            HideHint();
            if (!_settings.SeenHints.Contains(MapHint) && _diffView is not null)
            {
                _settings.SeenHints.Add(MapHint);
                SettingsStore.Save(_settings);
            }
        }
    }
}
