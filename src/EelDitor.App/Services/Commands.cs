using Avalonia.Input;

namespace EelDitor.App.Services;

/// <summary>A user command reachable from menus, the toolbar and keyboard shortcuts.</summary>
public sealed class AppCommand
{
    public required string Id { get; init; }

    /// <summary>Localization key of the menu label.</summary>
    public required string LabelKey { get; init; }

    public required Action Execute { get; init; }

    /// <summary>
    /// When false the shortcut falls through to the next command bound to the same keys
    /// (e.g. Ctrl+B = bold in Markdown, matching brace elsewhere).
    /// </summary>
    public Func<bool>? CanExecute { get; init; }

    public Func<bool>? IsChecked { get; init; }

    /// <summary>One of several states, of which one is chosen: shown in menus with a radio mark, not a check mark.</summary>
    public bool IsChoice { get; init; }

    /// <summary>Optional explanation shown as a tooltip in menus and on the toolbar.</summary>
    public string? TooltipKey { get; init; }

    /// <summary>Shortcuts; a chord is written "Ctrl+K, Ctrl+C". The first one is shown in menus.</summary>
    public string[] Gestures { get; init; } = [];

    public string Label => Loc.T(LabelKey);

    public string? GestureText => Gestures.Length > 0 ? Gestures[0] : null;
}

/// <summary>Dispatches key presses to commands, including two-step chords (Visual Studio style).</summary>
public sealed class KeyMap
{
    private readonly List<(KeyGesture[] Steps, AppCommand Command)> _bindings = [];
    private KeyGesture? _pendingChord;

    public event Action<string?>? ChordStateChanged;

    /// <summary>The letters that run a command with Alt alone (Alt+Z): the menu bar must not take them.</summary>
    public IEnumerable<char> AltLetters => _bindings.Where(b => b.Steps[0].KeyModifiers == KeyModifiers.Alt && b.Steps[0].Key is >= Key.A and <= Key.Z)
        .Select(b => (char)('A' + (b.Steps[0].Key - Key.A)));

    public void Register(AppCommand command)
    {
        foreach (var g in command.Gestures)
        {
            var steps = g.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(KeyGesture.Parse).Select(Shortcuts.ForSystem).ToArray(); // on macOS Ctrl is Cmd
            _bindings.Add((steps, command));
        }
    }

    /// <summary>
    /// Returns true if the key was handled (executed or started a chord of a command that can run).
    /// </summary>
    /// <summary>
    /// Runs the command bound to the key, if any can run now; <paramref name="allowed"/> leaves out commands that do not
    /// apply where the key was pressed (a text box: those acting on the document's text).
    /// </summary>
    public bool Handle(KeyEventArgs e, Func<AppCommand, bool>? allowed = null)
    {
        bool Can(AppCommand c) => (allowed?.Invoke(c) ?? true) && (c.CanExecute?.Invoke() ?? true);
        if (IsAltGrText(e) || IsAltGrHeld(e) || IsOptionText(e)) return false;
        if (e.Key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt
            or Key.LWin or Key.RWin) return false;

        if (_pendingChord is { } first)
        {
            _pendingChord = null;
            ChordStateChanged?.Invoke(null);
            foreach (var (steps, cmd) in _bindings)
            {
                if (steps.Length == 2 && Same(steps[0], first) && steps[1].Matches(e) && Can(cmd))
                {
                    cmd.Execute();
                    return true;
                }
            }
            return true; // swallow unknown chord second key
        }

        foreach (var (steps, cmd) in _bindings)
        {
            if (steps.Length == 1 && steps[0].Matches(e) && Can(cmd))
            {
                cmd.Execute();
                return true;
            }
        }

        foreach (var (steps, cmd) in _bindings)
        {
            if (steps.Length == 2 && steps[0].Matches(e) && Can(cmd))
            {
                _pendingChord = steps[0];
                ChordStateChanged?.Invoke(steps[0].ToString());
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// AltGr is Ctrl+Alt on Windows: when Ctrl+Alt+key types a character in the current keyboard layout
    /// (Polish ą ć ę ł ń ó ś ź ż, German @ € …), it is text, never a shortcut.
    /// </summary>
    public static bool IsAltGrText(KeyEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || !e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return false;
        if (e.KeySymbol is { Length: > 0 } symbol) return !char.IsControl(symbol[0]);
        // No symbol reported: ask the keyboard layout directly (letters and digits).
        return OperatingSystem.IsWindows() && WindowsKeyboard.TypesCharacterWithAltGr(e.Key, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
    }

    /// <summary>
    /// The key is pressed with AltGr itself (the right Alt of a layout that types with it), also one that types nothing:
    /// Backspace pressed right after "ą", with AltGr not released yet, deleted a table row (Ctrl+Alt+Backspace). The left
    /// Ctrl and Alt still make such a shortcut.
    /// </summary>
    public static bool IsAltGrHeld(KeyEventArgs e) =>
        e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.KeyModifiers.HasFlag(KeyModifiers.Alt) && AltGrIsDown();

    /// <summary>Asks Windows, whose modifiers do not tell AltGr from Ctrl+Alt (tests replace it).</summary>
    internal static Func<bool> AltGrIsDown { get; set; } = WindowsKeyboard.AltGrIsDown;

    /// <summary>
    /// Option is macOS's AltGr: Option (+ Shift) + a key types a character in nearly every layout (Polish ż ć ę, US
    /// Ω ≈ ç), so there it is text, never an Alt shortcut (user's report: Option+Z ran a command instead of typing ż).
    /// Option with a key that types nothing (arrows, Enter) is still a shortcut.
    /// </summary>
    public static bool IsOptionText(KeyEventArgs e) => IsOptionText(e, OperatingSystem.IsMacOS());

    /// <summary>
    /// Alt held for a shortcut of a search form (Alt+A: Replace all). Not AltGr, which Windows reports as Ctrl+Alt: "ą" typed
    /// in the find bar replaced every match, and "ć", "ę", "ź" flipped its options.
    /// </summary>
    public static bool IsAltShortcut(KeyEventArgs e) =>
        e.KeyModifiers.HasFlag(KeyModifiers.Alt) && (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 && !IsOptionText(e);

    internal static bool IsOptionText(KeyEventArgs e, bool macOS) =>
        macOS && e.KeyModifiers.HasFlag(KeyModifiers.Alt)
        && !e.KeyModifiers.HasFlag(KeyModifiers.Control) && !e.KeyModifiers.HasFlag(KeyModifiers.Meta)
        && e.KeySymbol is { Length: > 0 } symbol && !char.IsControl(symbol[0]);

    private static bool Same(KeyGesture a, KeyGesture b) => a.Key == b.Key && a.KeyModifiers == b.KeyModifiers;
}

/// <summary>Asks the current Windows keyboard layout what Ctrl+Alt (AltGr) + a key types.</summary>
internal static unsafe partial class WindowsKeyboard
{
    internal static string? Probe(Key key, bool shift, bool altGr) // diagnostics: what a key types with or without AltGr
    {
        uint vk = (uint)('A' + (key - Key.A));
        var state = new byte[256];
        if (altGr) { state[0x11] = 0x80; state[0x12] = 0x80; }
        if (shift) state[0x10] = 0x80;
        IntPtr layout = GetKeyboardLayout(0);
        uint scan = MapVirtualKeyExW(vk, 0, layout);
        char* buffer = stackalloc char[8];
        int n;
        fixed (byte* keys = state) n = ToUnicodeEx(vk, scan, keys, buffer, 8, 4, layout);
        return n > 0 ? new string(buffer, 0, n) : null;
    }

    public static bool TypesCharacterWithAltGr(Key key, bool shift)
    {
        uint vk = key switch
        {
            >= Key.A and <= Key.Z => (uint)('A' + (key - Key.A)),
            >= Key.D0 and <= Key.D9 => (uint)('0' + (key - Key.D0)),
            _ => 0,
        };
        if (vk == 0) return false;
        try
        {
            var state = new byte[256];
            state[0x11] = 0x80; // VK_CONTROL
            state[0x12] = 0x80; // VK_MENU (Alt)
            if (shift) state[0x10] = 0x80;
            IntPtr layout = GetKeyboardLayout(0);
            uint scan = MapVirtualKeyExW(vk, 0, layout);
            char* buffer = stackalloc char[8];
            int n;
            fixed (byte* keys = state)
                n = ToUnicodeEx(vk, scan, keys, buffer, 8, 4, layout); // flag 4: keep the keyboard state (dead keys)
            return n > 0 && !char.IsControl(buffer[0]);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    /// <summary>The right Alt is held, in a layout where it types characters (in the US one it is an ordinary Alt).</summary>
    public static bool AltGrIsDown()
    {
        if (!OperatingSystem.IsWindows() || GetKeyState(0xA5) >= 0) return false; // VK_RMENU
        for (var key = Key.A; key <= Key.Z; key++) if (TypesCharacterWithAltGr(key, shift: false)) return true;
        for (var key = Key.D0; key <= Key.D9; key++) if (TypesCharacterWithAltGr(key, shift: false)) return true;
        return false;
    }

    /// <summary>The accessibility setting "Underline access keys when available".</summary>
    public static bool AlwaysUnderlinesAccessKeys
    {
        get
        {
            int on = 0;
            return SystemParametersInfoW(0x100A, 0, &on, 0) != 0 && on != 0; // SPI_GETKEYBOARDCUES
        }
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial int SystemParametersInfoW(uint action, uint param, int* value, uint update);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial short GetKeyState(int key);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial IntPtr GetKeyboardLayout(uint thread);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial uint MapVirtualKeyExW(uint code, uint mapType, IntPtr layout);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial int ToUnicodeEx(uint vk, uint scan, byte* state, char* buffer, int size, uint flags, IntPtr layout);
}
