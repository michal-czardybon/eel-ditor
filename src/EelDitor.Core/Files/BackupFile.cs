using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using EelDitor.Core.Text;

namespace EelDitor.Core.Files;

/// <summary>What a backup needs besides the text to bring an unsaved document back as it was.</summary>
public sealed class BackupHeader
{
    public string Id { get; set; } = "";

    /// <summary>The window that owns the backup (<see cref="BackupInstanceLock"/>); others take it only when it is gone.</summary>
    public string Instance { get; set; } = "";

    /// <summary>The file the changes belong to; null for an untitled document.</summary>
    public string? Path { get; set; }

    public int UntitledNumber { get; set; }
    public int CodePage { get; set; } = TextEncoding.Utf8CodePage;
    public bool Bom { get; set; }
    public EolKind Eol { get; set; }

    /// <summary>An encoding conversion not yet saved.</summary>
    public bool MetadataDirty { get; set; }

    /// <summary>Hash of the file on disk the changes were made against.</summary>
    public string? BaseHash { get; set; }

    /// <summary>The file had changed on disk while the document was open with unsaved changes.</summary>
    public bool ChangedOnDisk { get; set; }

    public string? Syntax { get; set; }

    /// <summary>A document edited in the hex view: the text of the backup is its bytes in Base64.</summary>
    public bool Binary { get; set; }
    public string? RevisionPath { get; set; }
    public int CaretOffset { get; set; }
    public DateTime SavedUtc { get; set; }

    public TextEncoding Encoding => new(CodePage, Bom);
}

public sealed record Backup(BackupHeader Header, string Text);

[JsonSourceGenerationOptions(UseStringEnumConverter = true)]
[JsonSerializable(typeof(BackupHeader))]
internal partial class BackupJsonContext : JsonSerializerContext;

/// <summary>
/// One unsaved document in the backup folder: <c>EELBAK</c>, a format version, a protection byte, then (encrypted with
/// <see cref="Dpapi"/> on Windows) the header as JSON and the text as UTF-16, so any string comes back exactly.
/// Written atomically and flushed to the disk, so a power cut leaves the old backup or the new one, never half of one.
/// </summary>
public static class BackupFile
{
    public const string Extension = ".eelbak";
    private const byte Version = 1;
    private const byte Plain = 0, ProtectedForUser = 1;
    private static ReadOnlySpan<byte> Magic => "EELBAK"u8;

    /// <summary>Creates the folder; on Linux and macOS only its owner may enter it (Windows: the profile's own ACL).</summary>
    public static void EnsureDirectory(string directory)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(directory);
        else Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public static string PathOf(string directory, string id) => System.IO.Path.Combine(directory, CheckId(id) + Extension);

    public static IEnumerable<string> List(string directory) =>
        Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*" + Extension) : [];

    public static void Write(string directory, BackupHeader header, string text)
    {
        EnsureDirectory(directory);
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(header, BackupJsonContext.Default.BackupHeader);
        var chars = MemoryMarshal.AsBytes(text.AsSpan());
        byte[] body = new byte[4 + json.Length + chars.Length];
        BinaryPrimitives.WriteInt32LittleEndian(body, json.Length);
        json.CopyTo(body, 4);
        chars.CopyTo(body.AsSpan(4 + json.Length));
        byte protection = Plain;
        if (OperatingSystem.IsWindows())
        {
            byte[] plain = body;
            body = Dpapi.Protect(plain);
            CryptographicOperations.ZeroMemory(plain);
            protection = ProtectedForUser;
        }

        string path = PathOf(directory, header.Id);
        string temp = path + ".tmp";
        using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            fs.Write(Magic);
            fs.WriteByte(Version);
            fs.WriteByte(protection);
            fs.Write(body);
            fs.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Throws <see cref="InvalidDataException"/> or <see cref="CryptographicException"/> for a damaged or foreign file.</summary>
    public static Backup Read(string path)
    {
        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length < Magic.Length + 2 || !bytes.AsSpan(0, Magic.Length).SequenceEqual(Magic) || bytes[Magic.Length] != Version)
            throw new InvalidDataException("Not an Eel-ditor backup: " + path);
        byte[] body = bytes[(Magic.Length + 2)..];
        switch (bytes[Magic.Length + 1])
        {
            case Plain: break;
            case ProtectedForUser when OperatingSystem.IsWindows(): body = Dpapi.Unprotect(body); break;
            default: throw new InvalidDataException("Unknown protection: " + path);
        }
        try
        {
            int length = body.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(body) : -1;
            if (length < 0 || 4 + length > body.Length || (body.Length - 4 - length) % 2 != 0)
                throw new InvalidDataException("Damaged backup: " + path);
            var header = JsonSerializer.Deserialize(body.AsSpan(4, length), BackupJsonContext.Default.BackupHeader)
                         ?? throw new InvalidDataException("Damaged backup: " + path);
            CheckId(header.Id);
            string text = new(MemoryMarshal.Cast<byte, char>(body.AsSpan(4 + length)));
            return new Backup(header, text);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Damaged backup: " + path, ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(body);
        }
    }

    public static void Delete(string directory, string id)
    {
        string path = PathOf(directory, id);
        if (File.Exists(path)) File.Delete(path);
    }

    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Ids are file names: only the hex digits <see cref="NewId"/> makes, so a header can never point outside the folder.</summary>
    private static string CheckId(string id) =>
        id.Length is > 0 and <= 64 && id.All(char.IsAsciiHexDigit) ? id : throw new InvalidDataException("Bad backup id: " + id);
}

/// <summary>
/// Held by a running window for as long as it lives: a file opened without sharing (and deleted when closed). A window
/// that starts takes over only backups whose owner's lock is free, so a second window (<c>--new-window</c>) never takes
/// the backups of one that is still open; after a crash the system closes the handle and the backups are free.
/// </summary>
public sealed class BackupInstanceLock : IDisposable
{
    private readonly FileStream _stream;

    private BackupInstanceLock(string id, FileStream stream)
    {
        Id = id;
        _stream = stream;
    }

    public string Id { get; }

    public static BackupInstanceLock Acquire(string directory)
    {
        BackupFile.EnsureDirectory(directory);
        string id = BackupFile.NewId();
        var stream = new FileStream(LockPath(directory, id), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        return new BackupInstanceLock(id, stream);
    }

    /// <summary>True while the window that wrote <paramref name="instance"/>'s backups is still running.</summary>
    public static bool IsAlive(string directory, string instance)
    {
        if (instance.Length == 0 || !instance.All(char.IsAsciiHexDigit)) return false;
        string path = LockPath(directory, instance);
        if (!File.Exists(path)) return false;
        try
        {
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
        // Left behind by a process that ended without closing it (Linux and macOS keep the file).
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    private static string LockPath(string directory, string id) => System.IO.Path.Combine(directory, id + ".lock");

    public void Dispose() => _stream.Dispose();
}
