using EelDitor.App.Services;
using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using EelDitor.App.Editor;
using EelDitor.Core.Files;
using EelDitor.Core.Text;

namespace EelDitor.App.Views;

/// <summary>
/// The hex view (as in HxD): offsets, 16 bytes a row in hexadecimal and the same bytes as characters of the system's
/// ANSI code page. Typing overwrites (Insert switches to inserting); Tab goes between the two columns of bytes.
/// Only the rows in view are drawn.
/// </summary>
internal sealed class HexView : DockPanel
{
    public const int BytesPerRow = 16;
    // Columns in characters: the offset, the hex pairs (one more space after the eighth), the characters.
    private const int HexColumn = 10, TextColumn = HexColumn + BytesPerRow * 3 + 2;

    private readonly Surface _surface;
    private readonly ScrollBar _scroll = new() { Orientation = Avalonia.Layout.Orientation.Vertical, AllowAutoHide = false };

    private ByteBuffer? _buffer;
    private int _caret, _anchor, _dragFrom;
    private bool _secondDigit, _dragging;
    private FontFamily _font = FontFamily.Default;
    private double _fontSize = 14, _charWidth = 8, _rowHeight = 20;
    private EditorPalette _palette = EditorPalette.Dark;
    private readonly Encoding _encoding;
    private readonly char[] _characters = new char[256];

    public HexView()
    {
        TextEncoding.EnsureInitialized();
        _encoding = Encoding.GetEncoding(TextEncoding.AnsiCodePage, EncoderFallback.ExceptionFallback, DecoderFallback.ReplacementFallback);
        var single = new byte[1];
        for (int b = 0; b < 256; b++)
        {
            single[0] = (byte)b;
            string s = _encoding.GetString(single);
            _characters[b] = s.Length == 1 && !char.IsControl(s[0]) && s[0] is not ('�' or '­') ? s[0] : '.';
        }
        _surface = new Surface(this) { Focusable = true, ClipToBounds = true, Cursor = new Cursor(StandardCursorType.Ibeam) };
        SetDock(_scroll, Dock.Right);
        Children.Add(_scroll);
        Children.Add(_surface);
        _scroll.ValueChanged += (_, _) => _surface.InvalidateVisual();
        _surface.SizeChanged += (_, _) => UpdateScroll();
        _surface.TextInput += (_, e) => { if (e.Text is { Length: > 0 } text) { Type(text); e.Handled = true; } };
        _surface.KeyDown += OnKey;
        _surface.PointerPressed += OnPressed;
        _surface.PointerMoved += OnMoved;
        _surface.PointerReleased += (_, e) => { _dragging = false; e.Pointer.Capture(null); };
        _surface.PointerWheelChanged += (_, e) =>
        {
            if (Shortcuts.HasCommand(e.KeyModifiers)) return; // zoom
            _scroll.Value = Math.Clamp(Math.Round(_scroll.Value - e.Delta.Y * 3), 0, _scroll.Maximum);
            e.Handled = true;
        };
    }

    /// <summary>The caret or the selection moved, or the typing mode changed.</summary>
    public event Action? CaretChanged;

    public ByteBuffer? Buffer => _buffer;

    /// <summary>The offset the next byte typed goes to (0 … length).</summary>
    public int Caret => _caret;

    public int SelectionStart => Math.Min(_caret, _anchor);

    public int SelectionLength => Math.Abs(_caret - _anchor);

    /// <summary>The caret is in the column of characters, not of hex digits.</summary>
    public bool InText { get; private set; }

    /// <summary>Typing replaces bytes (the default, as in HxD) instead of inserting them.</summary>
    public bool Overwrite { get; private set; } = true;

    public int FirstVisibleRow => (int)_scroll.Value;

    public void FocusBytes() => _surface.Focus();

    public bool HasFocus => _surface.IsFocused;

    public void Show(ByteBuffer? buffer, int caret = 0, int firstRow = 0)
    {
        if (_buffer is not null) _buffer.Changed -= OnBufferChanged;
        _buffer = buffer;
        if (_buffer is not null) _buffer.Changed += OnBufferChanged;
        _secondDigit = false;
        _caret = _anchor = Math.Clamp(caret, 0, buffer?.Length ?? 0);
        UpdateScroll();
        _scroll.Value = Math.Clamp(firstRow, 0, _scroll.Maximum);
        _surface.InvalidateVisual();
    }

    public void SetStyle(FontFamily font, double size, EditorPalette palette)
    {
        _font = font;
        _fontSize = size;
        _palette = palette;
        var sample = Format("0000000000", palette.Foreground);
        _charWidth = sample.Width / 10;
        _rowHeight = Math.Ceiling(sample.Height + 3);
        UpdateScroll();
        _surface.InvalidateVisual();
    }

    private void OnBufferChanged()
    {
        _caret = Math.Min(_caret, _buffer!.Length);
        _anchor = Math.Min(_anchor, _buffer.Length);
        UpdateScroll();
        _surface.InvalidateVisual();
    }

    private int Rows => (_buffer?.Length ?? 0) / BytesPerRow + 1;

    private int VisibleRows => Math.Max(1, (int)((_surface.Bounds.Height - _rowHeight) / _rowHeight));

    private void UpdateScroll()
    {
        _scroll.Maximum = Math.Max(0, Rows - VisibleRows);
        _scroll.ViewportSize = VisibleRows;
        _scroll.LargeChange = VisibleRows;
        _scroll.SmallChange = 1;
        if (_scroll.Value > _scroll.Maximum) _scroll.Value = _scroll.Maximum;
    }

    private void ScrollToCaret()
    {
        if (_surface.Bounds.Height <= 0) return;
        int row = _caret / BytesPerRow;
        if (row < _scroll.Value) _scroll.Value = row;
        else if (row >= _scroll.Value + VisibleRows) _scroll.Value = row - VisibleRows + 1;
    }

    // ---------------------------------------------------------------- caret and selection

    public void Select(int start, int length)
    {
        if (_buffer is null) return;
        _anchor = Math.Clamp(start, 0, _buffer.Length);
        MoveTo(start + length, extend: true);
    }

    public void SelectAll() => Select(0, _buffer?.Length ?? 0);

    public void MoveTo(int offset, bool extend = false)
    {
        if (_buffer is null) return;
        _caret = Math.Clamp(offset, 0, _buffer.Length);
        if (!extend) _anchor = _caret;
        _secondDigit = false;
        ScrollToCaret();
        _surface.InvalidateVisual();
        CaretChanged?.Invoke();
    }

    // ---------------------------------------------------------------- editing

    private void Type(string text)
    {
        if (_buffer is null) return;
        foreach (char c in text)
        {
            if (InText) TypeCharacter(c);
            else if (Uri.IsHexDigit(c)) TypeDigit(Uri.FromHex(c));
        }
    }

    private void TypeCharacter(char c)
    {
        if (char.IsControl(c)) return;
        byte[] bytes;
        try { bytes = _encoding.GetBytes([c]); }
        catch (EncoderFallbackException) { return; }
        Put(bytes);
    }

    private void TypeDigit(int digit)
    {
        var buffer = _buffer!;
        if (SelectionLength > 0)
        {
            int start = SelectionStart;
            if (!Overwrite) buffer.Replace(start, SelectionLength, []);
            MoveTo(start);
        }
        int at = _caret;
        if (!_secondDigit)
        {
            if (Overwrite && at < buffer.Length) buffer.Replace(at, 1, [(byte)(digit << 4 | buffer[at] & 0x0F)]);
            else buffer.Replace(at, 0, [(byte)(digit << 4)]);
            MoveTo(at);
            _secondDigit = true;
        }
        else
        {
            buffer.Replace(at, 1, [(byte)(buffer[at] & 0xF0 | digit)], merge: true);
            MoveTo(at + 1);
        }
    }

    /// <summary>Writes bytes at the selection or caret: over what is there, or inserted.</summary>
    private void Put(ReadOnlySpan<byte> bytes)
    {
        if (_buffer is null || bytes.Length == 0) return;
        int at = SelectionStart;
        _buffer.Replace(at, Overwrite ? Math.Min(bytes.Length, _buffer.Length - at) : SelectionLength, bytes);
        MoveTo(at + bytes.Length);
    }

    /// <summary>Removes the selection, or the byte before (Backspace) or at the caret (Delete); the file gets shorter.</summary>
    private void Remove(bool backwards)
    {
        if (_buffer is null) return;
        int start = SelectionStart, length = SelectionLength;
        if (length == 0)
        {
            if (backwards && _secondDigit) { MoveTo(_caret); return; }
            start = backwards ? _caret - 1 : _caret;
            if (start < 0 || start >= _buffer.Length) return;
            length = 1;
        }
        _buffer.Replace(start, length, []);
        MoveTo(start);
    }

    public void Undo()
    {
        if (_buffer?.Undo() is { } at) MoveTo(at);
    }

    public void Redo()
    {
        if (_buffer?.Redo() is { } at) MoveTo(at);
    }

    /// <summary>The selected bytes (or the one at the caret) as the column with the caret shows them.</summary>
    public string? CopyText()
    {
        if (_buffer is null || _buffer.Length == 0) return null;
        int length = SelectionLength > 0 ? SelectionLength : _caret < _buffer.Length ? 1 : 0;
        if (length == 0) return null;
        var bytes = _buffer.Span.Slice(SelectionStart, length);
        if (!InText) return ByteBuffer.ToHex(bytes);
        var text = new StringBuilder(length);
        foreach (byte b in bytes) text.Append(_characters[b]);
        return text.ToString();
    }

    public void Cut()
    {
        if (SelectionLength > 0) Remove(backwards: false);
    }

    /// <summary>
    /// Pastes hex digits ("DE AD BE EF") in the hex column, text in the column of characters. False when there is
    /// nothing that can be pasted there.
    /// </summary>
    public bool Paste(string text)
    {
        byte[] bytes;
        if (InText)
        {
            var lenient = Encoding.GetEncoding(TextEncoding.AnsiCodePage);
            bytes = lenient.GetBytes(text);
        }
        else if (!ByteBuffer.TryParseHex(text, out bytes)) return false;
        Put(bytes);
        return bytes.Length > 0;
    }

    /// <summary>The next match after the selection (or before it), going around the end; selects it.</summary>
    public bool Find(byte[] pattern, bool forward, bool ignoreAsciiCase)
    {
        if (_buffer is null) return false;
        // A match found before is selected: go on from the next byte.
        bool onMatch = SelectionLength == pattern.Length;
        int from = forward ? SelectionStart + (onMatch ? 1 : 0) : SelectionStart - 1;
        int found = _buffer.Find(pattern, from, forward, ignoreAsciiCase);
        if (found < 0) found = _buffer.Find(pattern, forward ? 0 : _buffer.Length, forward, ignoreAsciiCase);
        if (found < 0) return false;
        Select(found, pattern.Length);
        return true;
    }

    /// <summary>The bytes of a search text: hex digits, or a text (in quotes, or anything that is not hex).</summary>
    public static (byte[] Bytes, bool IsText) SearchPattern(string input)
    {
        bool quoted = input.Length >= 2 && input[0] == '"' && input[^1] == '"';
        if (!quoted && ByteBuffer.TryParseHex(input, out var hex)) return (hex, false);
        TextEncoding.EnsureInitialized();
        return (Encoding.GetEncoding(TextEncoding.AnsiCodePage).GetBytes(quoted ? input[1..^1] : input), true);
    }

    /// <summary>"31", "0x1F", "1Fh"; "+16" and "-0x10" are relative to the caret.</summary>
    public static bool TryParseOffset(string input, int current, out int offset)
    {
        offset = 0;
        string s = input.Trim().Replace(" ", "");
        int sign = 0;
        if (s.StartsWith('+')) { sign = 1; s = s[1..]; }
        else if (s.StartsWith('-')) { sign = -1; s = s[1..]; }
        var style = NumberStyles.None;
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { s = s[2..]; style = NumberStyles.AllowHexSpecifier; }
        else if (s.EndsWith('h') || s.EndsWith('H')) { s = s[..^1]; style = NumberStyles.AllowHexSpecifier; }
        if (!long.TryParse(s, style, CultureInfo.InvariantCulture, out long value) || value < 0) return false;
        long result = sign == 0 ? value : current + sign * Math.Min(value, int.MaxValue);
        offset = (int)Math.Clamp(result, 0, int.MaxValue);
        return true;
    }

    // ---------------------------------------------------------------- input

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_buffer is null || e.Handled) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift), ctrl = e.KeyModifiers.HasFlag(Shortcuts.Command);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Alt)) return;
        int row = _caret / BytesPerRow * BytesPerRow;
        switch (e.Key)
        {
            case Key.Left: MoveTo(_caret - (ctrl ? 4 : 1), shift); break;
            case Key.Right: MoveTo(_caret + (ctrl ? 4 : 1), shift); break;
            case Key.Up: if (_caret >= BytesPerRow) MoveTo(_caret - BytesPerRow, shift); break;
            case Key.Down: MoveTo(_caret + BytesPerRow, shift); break;
            case Key.PageUp: MoveTo(_caret - VisibleRows * BytesPerRow, shift); break;
            case Key.PageDown: MoveTo(_caret + VisibleRows * BytesPerRow, shift); break;
            case Key.Home: MoveTo(ctrl ? 0 : row, shift); break;
            case Key.End: MoveTo(ctrl ? _buffer.Length : row + BytesPerRow - 1, shift); break;
            case Key.Back: Remove(backwards: true); break;
            case Key.Delete when !shift: Remove(backwards: false); break;
            case Key.Insert when e.KeyModifiers == KeyModifiers.None:
                Overwrite = !Overwrite;
                _surface.InvalidateVisual();
                CaretChanged?.Invoke();
                break;
            case Key.Tab when !ctrl:
                InText = !InText;
                _secondDigit = false;
                _surface.InvalidateVisual();
                CaretChanged?.Invoke();
                break;
            default: return;
        }
        e.Handled = true;
    }

    private int? OffsetAt(Point point, out bool inText)
    {
        inText = false;
        if (_buffer is null) return null;
        int row = FirstVisibleRow + (int)Math.Floor((point.Y - _rowHeight) / _rowHeight);
        double column = point.X / _charWidth - 0.5;
        int index;
        if (column >= TextColumn - 0.5)
        {
            inText = true;
            index = (int)(column - TextColumn + 0.5);
        }
        else
        {
            double c = column - HexColumn + 0.5;
            if (c >= BytesPerRow / 2 * 3) c -= 1; // the wider gap in the middle
            index = (int)(c / 3);
        }
        int offset = Math.Max(0, row) * BytesPerRow + Math.Clamp(index, 0, BytesPerRow - 1);
        return Math.Clamp(offset, 0, _buffer.Length);
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        _surface.Focus();
        var point = e.GetCurrentPoint(_surface);
        if (!point.Properties.IsLeftButtonPressed || point.Position.Y < _rowHeight) return;
        if (OffsetAt(point.Position, out bool inText) is not { } offset) return;
        InText = inText;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) MoveTo(offset >= _anchor ? offset + 1 : offset, extend: true);
        else
        {
            MoveTo(offset);
            _dragFrom = offset;
            _dragging = true;
            e.Pointer.Capture(_surface);
        }
        e.Handled = true;
    }

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging) return;
        bool inText = InText;
        if (OffsetAt(e.GetPosition(_surface), out _) is not { } offset) return;
        InText = inText;
        // Both the byte pressed and the byte under the pointer are in the selection.
        if (offset == _dragFrom) MoveTo(offset);
        else
        {
            _anchor = offset > _dragFrom ? _dragFrom : Math.Min(_dragFrom + 1, _buffer!.Length);
            MoveTo(offset > _dragFrom ? offset + 1 : offset, extend: true);
        }
    }

    // ---------------------------------------------------------------- drawing

    private readonly Dictionary<(string Text, IBrush Brush), ShapedLine> _shaped = [];
    private (FontFamily Font, double Size) _shapedIn;

    /// <summary>Each text laid out once: a step of the caret or the wheel changes few of the 150 in view.</summary>
    private ShapedLine Format(string text, IBrush brush)
    {
        if (_shapedIn != (_font, _fontSize) || _shaped.Count > 3000)
        {
            _shaped.Clear();
            _shapedIn = (_font, _fontSize);
        }
        return _shaped.TryGetValue((text, brush), out var known) ? known
            : _shaped[(text, brush)] = new ShapedLine(text, new Typeface(_font), _fontSize, brush, CultureInfo.InvariantCulture);
    }

    private static int HexX(int index) => HexColumn + index * 3 + (index >= BytesPerRow / 2 ? 1 : 0);

    private void Draw(DrawingContext context)
    {
        var bounds = new Rect(_surface.Bounds.Size);
        context.FillRectangle(_palette.Background, bounds);
        if (_buffer is null) return;
        double cw = _charWidth, rh = _rowHeight;

        var header = new StringBuilder("Offset(h) ");
        for (int i = 0; i < BytesPerRow; i++) header.Append(i == BytesPerRow / 2 ? " " : "").Append(i.ToString("X2")).Append(' ');
        Format(header.ToString(), _palette.Accent).Draw(context, new Point(cw * 0.5, 1));

        int selStart = SelectionStart, selEnd = selStart + SelectionLength;
        var caretPen = new Pen(_palette.Accent, 1);
        var hex = new StringBuilder();
        var text = new StringBuilder();
        for (int line = 0; line <= VisibleRows; line++)
        {
            int row = FirstVisibleRow + line;
            if (row >= Rows) break;
            double y = rh * (line + 1);
            int start = row * BytesPerRow, count = Math.Min(BytesPerRow, _buffer.Length - start);

            if (_caret / BytesPerRow == row) context.FillRectangle(_palette.CurrentLine, new Rect(0, y, bounds.Width, rh));
            int from = Math.Max(selStart, start), to = Math.Min(selEnd, start + count);
            if (to > from)
            {
                int a = from - start, b = to - start - 1;
                context.FillRectangle(_palette.Selection, new Rect(cw * (HexX(a) + 0.5), y, cw * (HexX(b) - HexX(a) + 2), rh));
                context.FillRectangle(_palette.Selection, new Rect(cw * (TextColumn + a + 0.5), y, cw * (b - a + 1), rh));
            }

            hex.Clear();
            text.Clear();
            for (int i = 0; i < count; i++)
            {
                byte value = _buffer[start + i];
                if (i == BytesPerRow / 2) hex.Append(' ');
                hex.Append(value.ToString("X2")).Append(' ');
                text.Append(_characters[value]);
            }
            Format(start.ToString("X8"), _palette.LineNumbers).Draw(context, new Point(cw * 0.5, y + 1));
            if (count <= 0) { DrawCaret(context, caretPen, row, y); continue; }
            Format(hex.ToString(), _palette.Foreground).Draw(context, new Point(cw * (HexColumn + 0.5), y + 1));
            Format(text.ToString(), _palette.Foreground).Draw(context, new Point(cw * (TextColumn + 0.5), y + 1));
            DrawCaret(context, caretPen, row, y);
        }
    }

    /// <summary>The caret in both columns: a bar where typing goes, a frame on the same byte in the other one.</summary>
    private void DrawCaret(DrawingContext context, Pen pen, int row, double y)
    {
        if (_caret / BytesPerRow != row) return;
        int index = _caret % BytesPerRow;
        double cw = _charWidth, rh = _rowHeight;
        var hex = new Rect(cw * (HexX(index) + 0.5), y, cw * 2, rh - 1);
        var text = new Rect(cw * (TextColumn + index + 0.5), y, cw, rh - 1);
        var active = InText ? text : hex;
        context.DrawRectangle(pen, InText ? hex : text);
        double x = active.X + (!InText && _secondDigit ? cw : 0);
        // Overwriting: a line under the character to be replaced; inserting: a bar before it.
        if (Overwrite) context.FillRectangle(_palette.Accent, new Rect(x, y + rh - 3, cw, 2));
        else context.FillRectangle(_palette.Accent, new Rect(x - 1, y, 2, rh - 1));
    }

    private sealed class Surface(HexView owner) : Control
    {
        public override void Render(DrawingContext context) => owner.Draw(context);
    }
}
