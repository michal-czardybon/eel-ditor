using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using EelDitor.App.Services;

namespace EelDitor.App.Views;

/// <summary>
/// The underlined letters of the menus and dialogs (Alt+letter; the letter alone in an open menu). They are chosen from
/// the label shown, so every language has its own and the translations carry no marks: the first letter, else the first
/// of another word, else any letter not taken on the same level. Only letters a Latin keyboard types without AltGr; a
/// label without a free one (Cyrillic) has none. macOS has no such letters.
/// </summary>
public static class AccessKeys
{
    /// <summary>The letter that already runs this control (Alt+A: Replace all): underlined if the label has it, never another.</summary>
    public static readonly AttachedProperty<char> FixedProperty = AvaloniaProperty.RegisterAttached<Control, char>("Fixed", typeof(AccessKeys));

    /// <summary>On a menu whose items are not commands (names of files) or a window with fixed letters: no letter is chosen.</summary>
    public static readonly AttachedProperty<bool> NoneProperty = AvaloniaProperty.RegisterAttached<Control, bool>("None", typeof(AccessKeys));

    /// <summary>What a control was marked with: its label and the letter's place in it (-1: none).</summary>
    private static readonly AttachedProperty<(string Label, int At)?> MarkProperty =
        AvaloniaProperty.RegisterAttached<Control, (string Label, int At)?>("Mark", typeof(AccessKeys));

    private static bool _registered;

    /// <summary>Marks every menu when it opens (many are filled just then) and every dialog.</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        // Bubbling: the menu's own handler, which fills it, has run before.
        MenuItem.SubmenuOpenedEvent.AddClassHandler<MenuBase>((_, e) => { if (e.Source is MenuItem item) MarkItems(item); }, handledEventsToo: true);
        MenuBase.OpenedEvent.AddClassHandler<ContextMenu>((menu, _) => MarkItems(menu));
        InputElement.KeyDownEvent.AddClassHandler<MenuBase>(OnMenuKey);
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => { if (window is not MainWindow) MarkDialog(window); });
        // Avalonia shows the letters for AltGr too: the menu bar would flicker at every ą.
        InputElement.KeyDownEvent.AddClassHandler<Window>((window, e) =>
        {
            if (e.Key is Key.LeftAlt or Key.RightAlt && e.KeyModifiers.HasFlag(KeyModifiers.Control)) window.SetValue(AccessText.ShowAccessKeyProperty, false);
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>The letter underlined in a control, or null.</summary>
    internal static char? LetterOf(Control control) =>
        control.GetValue(MarkProperty) is { At: >= 0 } mark ? char.ToUpperInvariant(mark.Label[mark.At]) : null;

    /// <summary>Marks the items of the menu bar (letters shown while Alt is held) or of a menu that opens (always shown).</summary>
    internal static void MarkItems(ItemsControl menu, IEnumerable<char>? taken = null)
    {
        if (Shortcuts.IsMac) return;
        Mark(menu.Items.OfType<MenuItem>().Where(i => i.Header is string).ToList(), taken, menu.GetValue(NoneProperty), always: menu is not Menu);
    }

    private static void MarkDialog(Window window)
    {
        if (Shortcuts.IsMac) return;
        var controls = window.GetLogicalDescendants().OfType<ContentControl>() // the visual ones are not there yet
            .Where(c => c is Label { Target: not null } or Button { TemplatedParent: null } && c.Content is string && c.IsVisible).ToList<Control>();
        Mark(controls, null, window.GetValue(NoneProperty), always: false);
    }

    private static void Mark(IReadOnlyList<Control> controls, IEnumerable<char>? taken, bool none, bool always)
    {
        var labels = controls.Select(c => ((c is MenuItem m ? m.Header : ((ContentControl)c).Content) as string ?? "", c.GetValue(FixedProperty))).ToList();
        int[] places = Choose(labels, taken);
        if (none) for (int i = 0; i < places.Length; i++) if (labels[i].Item2 is '\0') places[i] = -1;
        for (int i = 0; i < controls.Count; i++)
        {
            var mark = (labels[i].Item1, places[i]);
            if (controls[i].GetValue(MarkProperty) == mark) continue;
            controls[i].SetValue(MarkProperty, mark);
            var template = Template(mark.Item1, mark.Item2, always);
            if (controls[i] is MenuItem item) item.HeaderTemplate = template;
            else ((ContentControl)controls[i]).ContentTemplate = template;
        }
    }

    /// <summary>The label stays a plain string; only what is drawn has the mark (and a "_" of its own stays a "_").</summary>
    private static FuncDataTemplate<string> Template(string label, int at, bool always) => new((text, _) =>
    {
        string shown = text ?? "";
        shown = at >= 0 && shown == label ? Escape(shown[..at]) + "_" + Escape(shown[at..]) : Escape(shown);
        var block = new AccessText { Text = shown };
        if (always || SystemShowsAlways) block.ShowAccessKey = true;
        return block;
    });

    private static string Escape(string text) => text.Replace("_", "__");

    /// <summary>The place of each label's letter, or -1; no letter twice, none of <paramref name="taken"/>.</summary>
    internal static int[] Choose(IReadOnlyList<(string Label, char Fixed)> labels, IEnumerable<char>? taken = null)
    {
        var used = new HashSet<char>((taken ?? []).Concat(labels.Select(l => l.Fixed)).Select(char.ToUpperInvariant));
        var places = new int[labels.Count];
        Array.Fill(places, -1);
        for (int i = 0; i < labels.Count; i++)
        {
            if (labels[i].Fixed is '\0') continue;
            var own = Places(labels[i].Label).Where(p => char.ToUpperInvariant(labels[i].Label[p.At]) == char.ToUpperInvariant(labels[i].Fixed)).ToList();
            if (own.Count > 0) places[i] = own.MinBy(p => p.Rank).At;
        }
        for (int rank = 0; rank <= 2; rank++)
        {
            for (int i = 0; i < labels.Count; i++)
            {
                if (places[i] >= 0 || labels[i].Fixed is not '\0') continue;
                foreach (var (at, r) in Places(labels[i].Label))
                {
                    if (r != rank || !used.Add(char.ToUpperInvariant(labels[i].Label[at]))) continue;
                    places[i] = at;
                    break;
                }
            }
        }
        // One left without a letter takes another's that has a different one to go to ("Paste" was left out): by the fewest
        // moves, and never the first letter of a label ("Cut" keeps its C).
        char Letter(int i, int at) => char.ToUpperInvariant(labels[i].Label[at]);
        void Give(int left)
        {
            var from = new Dictionary<char, (int Label, int At)>(); // who would take the letter
            var queue = new Queue<int>([left]);
            while (queue.TryDequeue(out int i))
            {
                foreach (var (at, _) in Places(labels[i].Label).OrderBy(p => p.Rank))
                {
                    char letter = Letter(i, at);
                    if (!from.TryAdd(letter, (i, at))) continue;
                    int owner = -1;
                    for (int o = 0; o < places.Length; o++) if (places[o] >= 0 && Letter(o, places[o]) == letter) owner = o;
                    if (used.Contains(letter))
                    {
                        if (owner >= 0 && labels[owner].Fixed is '\0' && Places(labels[owner].Label).First(p => p.At == places[owner]).Rank > 0) queue.Enqueue(owner);
                        continue;
                    }
                    used.Add(letter);
                    for (var step = (Label: i, At: at); ;)
                    {
                        int old = places[step.Label];
                        places[step.Label] = step.At;
                        if (old < 0) return;
                        step = from[Letter(step.Label, old)];
                    }
                }
            }
        }
        for (int i = 0; i < labels.Count; i++)
            if (places[i] < 0 && labels[i].Fixed is '\0') Give(i);
        return places;
    }

    /// <summary>The usable letters of a label: 0 the first (or the number at the end: "Heading 2"), 1 the first of another word, 2 the others.</summary>
    private static IEnumerable<(int At, int Rank)> Places(string label)
    {
        bool numbered = label.Length > 2 && label[^2] == ' ' && char.IsAsciiDigit(label[^1]);
        if (numbered) yield return (label.Length - 1, 0);
        bool first = !numbered;
        for (int i = 0; i < label.Length && label[i] != '\t'; i++) // after a tab: the shortcut
        {
            bool starts = i == 0 || !char.IsLetterOrDigit(label[i - 1]);
            if (char.IsAsciiLetterOrDigit(label[i])) yield return (i, first ? 0 : starts ? 1 : 2);
            if (char.IsLetterOrDigit(label[i])) first = false;
        }
    }

    /// <summary>
    /// A letter in an open menu. Avalonia finds only those of the window itself: on Windows an open menu is a window of its
    /// own, so neither the items of the bar's menus nor a context menu answered (headless tests show menus in the window).
    /// </summary>
    private static void OnMenuKey(MenuBase menu, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Shift or KeyModifiers.Alt)) return;
        char key = e.Key switch
        {
            >= Key.A and <= Key.Z => (char)('A' + (e.Key - Key.A)),
            >= Key.D0 and <= Key.D9 => (char)('0' + (e.Key - Key.D0)),
            _ => '\0',
        };
        if (key == '\0') return;
        ItemsControl level = menu;
        while (level.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsSubMenuOpen) is { } open) level = open;
        if (level.Items.OfType<MenuItem>().FirstOrDefault(i => LetterOf(i) == key) is not { IsEffectivelyEnabled: true } item) return;
        e.Handled = true;
        if (item.Items.Count > 0)
        {
            item.IsSelected = true;
            item.IsSubMenuOpen = true;
            return;
        }
        menu.Close();
        item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    /// <summary>Windows' setting "Underline access keys when available" (accessibility): shown without Alt too.</summary>
    private static bool SystemShowsAlways => OperatingSystem.IsWindows() && WindowsKeyboard.AlwaysUnderlinesAccessKeys;
}
