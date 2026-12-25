using Avalonia.Controls;
using Avalonia.Interactivity;

namespace EelDitor.App.Views;

/// <summary>
/// The window's menu as macOS shows menus: in the bar at the top of the screen (reported by a macOS user: the menu
/// sat inside the window). A mirror of the window's own menu, so both have the same items, labels, shortcuts and
/// commands: a native item clicks its menu item, and before a submenu opens it is built again from its menu item,
/// after that item's own preparation (enabled and checked states, the encodings, recent files).
/// <para>macOS takes a shortcut from this menu before the window sees the key, and not from a disabled item. The states
/// are those of the last opening, so <b>an item with a shortcut is enabled while its menu is closed</b>; the command
/// itself checks whether it can run. (User's report: Cmd+F did nothing, and the text went into the document: Find was
/// disabled since the start, before there was a document, until the Search menu was opened.)</para>
/// </summary>
internal static class MacMenu
{
    /// <param name="menu">The window's menu.</param>
    /// <param name="handled">Called when an item is chosen; true: done, the menu item is not clicked.</param>
    public static NativeMenu Mirror(Menu menu, Func<MenuItem, bool> handled)
    {
        var root = new NativeMenu();
        foreach (var top in menu.Items.OfType<MenuItem>()) root.Add(SubmenuOf(top, handled));
        return root;
    }

    /// <summary>
    /// The program's menu (About, Settings; macOS adds Hide and Quit). Set before Avalonia makes its own right after
    /// <see cref="App.Initialize"/>, or it stays "About Avalonia" (reported by a macOS user). One for all windows: a
    /// command runs in the active one.
    /// </summary>
    public static NativeMenu ProgramMenu()
    {
        var menu = new NativeMenu();
        foreach (var (label, command) in new[] { ("Menu.Help.About", "help.about"), ("Menu.Settings.Open", "settings.open") })
        {
            var item = new NativeMenuItem(Services.Loc.T(label).Replace("_", ""));
            item.Click += (_, _) => (Avalonia.Application.Current?.ApplicationLifetime as Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?
                .Windows.OfType<MainWindow>().OrderByDescending(w => w.IsActive).FirstOrDefault()?.RunCommand(command);
            menu.Add(item);
        }
        return menu;
    }

    private static NativeMenuItem SubmenuOf(MenuItem item, Func<MenuItem, bool> handled)
    {
        var native = new NativeMenuItem(Header(item)) { Menu = new NativeMenu() };
        Fill(native.Menu, item, handled);
        EnableShortcuts(native.Menu);
        native.Menu.Closed += (_, _) => EnableShortcuts(native.Menu);
        native.Menu.NeedsUpdate += (_, _) =>
        {
            // What the window's menu does as it opens (a top menu refreshes the commands' states; the encodings and
            // indentation fill themselves in).
            item.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, item));
            Fill(native.Menu, item, handled);
            native.IsEnabled = item.IsEnabled;
        };
        native.IsEnabled = item.IsEnabled;
        return native;
    }

    private static void EnableShortcuts(NativeMenu menu)
    {
        foreach (var item in menu.Items.OfType<NativeMenuItem>())
            if (item.Gesture is not null) item.IsEnabled = true;
    }

    private static void Fill(NativeMenu target, MenuItem source, Func<MenuItem, bool> handled)
    {
        target.Items.Clear();
        foreach (var child in source.Items)
        {
            if (child is Separator) target.Add(new NativeMenuItemSeparator());
            else if (child is MenuItem m && (m.Items.Count > 0 || m.Tag as string == SubmenuTag)) target.Add(SubmenuOf(m, handled));
            else if (child is MenuItem leaf) target.Add(LeafOf(leaf, handled));
        }
    }

    /// <summary>Marks a menu item that is a submenu filled only as it opens (it can be empty before).</summary>
    public const string SubmenuTag = "submenu";

    private static NativeMenuItem LeafOf(MenuItem item, Func<MenuItem, bool> handled)
    {
        var native = new NativeMenuItem(Header(item))
        {
            Gesture = item.InputGesture,
            IsEnabled = item.IsEnabled,
            ToggleType = item.ToggleType switch
            {
                MenuItemToggleType.CheckBox => NativeMenuItemToggleType.CheckBox,
                MenuItemToggleType.Radio => NativeMenuItemToggleType.Radio,
                _ => NativeMenuItemToggleType.None,
            },
            IsChecked = item.IsChecked,
        };
        // Lists whose current choice is marked by a ✓ icon (the encodings, the line ends).
        if (item.ToggleType == MenuItemToggleType.None && item.Icon is TextBlock { Text: "✓" })
        {
            native.ToggleType = NativeMenuItemToggleType.CheckBox;
            native.IsChecked = true;
        }
        if (ToolTip.GetTip(item) is string tip) native.ToolTip = tip;
        native.Click += (_, _) =>
        {
            if (!handled(item)) item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item));
        };
        return native;
    }

    /// <summary>The label without access-key underscores (macOS menus have none); "a__b" is a literal underscore.</summary>
    internal static string Header(MenuItem item) =>
        (item.Header?.ToString() ?? "").Replace("__", "\u0001").Replace("_", "").Replace("\u0001", "_");
}
