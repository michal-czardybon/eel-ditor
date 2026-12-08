using System.Globalization;
using System.Text;

namespace EelDitor.Core.Files;

/// <summary>
/// The bytes of a file edited in the hex view, with undo and redo. Every change is one primitive: some bytes at an
/// offset are replaced by others (overwrite, insert and delete are its cases). The whole file is held in memory.
/// </summary>
public sealed class ByteBuffer
{
    private sealed record Edit(long Id, int Offset, byte[] Removed, byte[] Inserted);

    private byte[] _data;
    private readonly Stack<Edit> _undo = new(), _redo = new();
    private long _lastId, _savedId;

    public ByteBuffer(byte[] data)
    {
        _data = data;
        Length = data.Length;
    }

    public int Length { get; private set; }

    public byte this[int offset] => (uint)offset < (uint)Length ? _data[offset] : throw new ArgumentOutOfRangeException(nameof(offset));

    public ReadOnlySpan<byte> Span => _data.AsSpan(0, Length);

    public byte[] ToArray() => Span.ToArray();

    /// <summary>Changes with every edit, undo and redo.</summary>
    public long Version { get; private set; }

    public event Action? Changed;

    private long CurrentId => _undo.Count == 0 ? 0 : _undo.Peek().Id;

    public bool IsModified => CurrentId != _savedId;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public void MarkSaved() => _savedId = CurrentId;

    /// <summary>
    /// Replaces <paramref name="removeLength"/> bytes at <paramref name="offset"/> with <paramref name="insert"/>.
    /// <paramref name="merge"/> joins it with the previous edit of the same single byte (the second hex digit), so
    /// one typed byte is one undo step.
    /// </summary>
    public void Replace(int offset, int removeLength, ReadOnlySpan<byte> insert, bool merge = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(removeLength);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, Length - removeLength, nameof(offset));
        if (removeLength == 0 && insert.Length == 0) return;
        byte[] removed = _data.AsSpan(offset, removeLength).ToArray();
        byte[] inserted = insert.ToArray();
        Apply(offset, removeLength, inserted);
        if (merge && removeLength == 1 && inserted.Length == 1 && _redo.Count == 0
            && _undo.TryPeek(out var last) && last.Offset == offset && last.Inserted.Length == 1 && last.Id != _savedId)
        {
            _undo.Pop();
            removed = last.Removed;
        }
        _undo.Push(new Edit(++_lastId, offset, removed, inserted));
        _redo.Clear();
        Raise();
    }

    /// <summary>Undoes the last edit; returns the offset it was at, or null when there is none.</summary>
    public int? Undo()
    {
        if (!_undo.TryPop(out var edit)) return null;
        Apply(edit.Offset, edit.Inserted.Length, edit.Removed);
        _redo.Push(edit);
        Raise();
        return edit.Offset;
    }

    public int? Redo()
    {
        if (!_redo.TryPop(out var edit)) return null;
        Apply(edit.Offset, edit.Removed.Length, edit.Inserted);
        _undo.Push(edit);
        Raise();
        return edit.Offset;
    }

    /// <summary>The file read again from the disk, as one edit that can be undone.</summary>
    public void Reload(byte[] data)
    {
        if (!Span.SequenceEqual(data)) Replace(0, Length, data);
        MarkSaved();
        Raise();
    }

    private void Apply(int offset, int removeLength, byte[] insert)
    {
        int newLength = checked(Length - removeLength + insert.Length);
        if (newLength > _data.Length)
        {
            int capacity = (int)Math.Min(Array.MaxLength, Math.Max(newLength, _data.Length * 3L / 2 + 64));
            Array.Resize(ref _data, capacity);
        }
        if (insert.Length != removeLength)
            Array.Copy(_data, offset + removeLength, _data, offset + insert.Length, Length - offset - removeLength);
        insert.CopyTo(_data, offset);
        Length = newLength;
    }

    private void Raise()
    {
        Version++;
        Changed?.Invoke();
    }

    /// <summary>
    /// The first match starting at or after <paramref name="start"/> (backwards: the last one starting at or before
    /// it), or -1. <paramref name="ignoreAsciiCase"/> is for text searched in a binary file.
    /// </summary>
    public int Find(ReadOnlySpan<byte> pattern, int start, bool forward, bool ignoreAsciiCase = false)
    {
        int last = Length - pattern.Length;
        if (pattern.Length == 0 || last < 0) return -1;
        if (!ignoreAsciiCase)
        {
            if (forward)
            {
                if (start > last) return -1;
                int from = Math.Max(0, start);
                int i = Span[from..].IndexOf(pattern);
                return i < 0 ? -1 : from + i;
            }
            return start < 0 ? -1 : Span[..(Math.Min(start, last) + pattern.Length)].LastIndexOf(pattern);
        }
        for (int i = forward ? Math.Max(0, start) : Math.Min(start, last); i >= 0 && i <= last; i += forward ? 1 : -1)
        {
            int k = 0;
            while (k < pattern.Length && Lower(_data[i + k]) == Lower(pattern[k])) k++;
            if (k == pattern.Length) return i;
        }
        return -1;

        static byte Lower(byte b) => b is >= (byte)'A' and <= (byte)'Z' ? (byte)(b + 32) : b;
    }

    /// <summary>"DE AD be ef", "DEADBEEF", "0xDE, 0xAD" → bytes. False for anything else (or no digits).</summary>
    public static bool TryParseHex(string text, out byte[] bytes)
    {
        bytes = [];
        var result = new List<byte>();
        foreach (string part in text.Split([' ', '\t', '\r', '\n', ',', ';', '-', ':'], StringSplitOptions.RemoveEmptyEntries))
        {
            string digits = part.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? part[2..] : part;
            if (digits.Length == 0) return false;
            // A lone digit is a byte ("F" = 0F); longer runs must be whole bytes.
            if (digits.Length == 1) digits = "0" + digits;
            if (digits.Length % 2 != 0) return false;
            for (int i = 0; i < digits.Length; i += 2)
            {
                if (!byte.TryParse(digits.AsSpan(i, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte b)) return false;
                result.Add(b);
            }
        }
        bytes = [.. result];
        return bytes.Length > 0;
    }

    public static string ToHex(ReadOnlySpan<byte> bytes)
    {
        var text = new StringBuilder(bytes.Length * 3);
        foreach (byte b in bytes)
        {
            if (text.Length > 0) text.Append(' ');
            text.Append(b.ToString("X2", CultureInfo.InvariantCulture));
        }
        return text.ToString();
    }
}
