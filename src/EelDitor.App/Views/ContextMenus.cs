using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace EelDitor.App.Views;

/// <summary>
/// Every context menu is held by the control it belongs to (the list), not by the element under the pointer (a row's
/// text). Avalonia closes a menu when the element that holds it goes away, and a list filled anew makes new rows: a
/// right click in a window without the focus activated it, the Git tab refreshed, and the menu closed as it opened.
/// Registered once for the program, so a new list needs nothing of its own.
/// </summary>
public static class ContextMenus
{
    private static bool _registered;

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        // On the way down, before the menu opens at the event's source; the innermost control with a menu is the last.
        Control.ContextRequestedEvent.AddClassHandler<Control>(OnRequested, RoutingStrategies.Tunnel);
    }

    /// <summary>The command a double click on the same thing runs is in bold, as in Windows (user's request).</summary>
    internal static MenuItem AsDefault(this MenuItem item)
    {
        item.FontWeight = Avalonia.Media.FontWeight.Bold;
        return item;
    }

    private static void OnRequested(Control owner, ContextRequestedEventArgs e)
    {
        if (owner.ContextMenu is not { } menu) return;
        // From the keyboard the menu opens under the row, as before, not under the whole list.
        menu.PlacementRect = !e.TryGetPosition(null, out _) && e.Source is Control source && source != owner
            && source.TransformToVisual(owner) is { } toOwner
                ? new Rect(source.Bounds.Size).TransformToAABB(toOwner)
                : null;
        e.Source = owner;
    }
}
