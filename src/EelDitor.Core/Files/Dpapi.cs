using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace EelDitor.Core.Files;

/// <summary>
/// Windows Data Protection (DPAPI) for the current user, called directly in crypt32 (no extra package). The key comes
/// from the user's Windows password: another account, an administrator, or the disk read on another computer cannot
/// decrypt the data.
/// </summary>
[SupportedOSPlatform("windows")]
public static class Dpapi
{
    // Ties the data to this program: another program of the same user must know it to call CryptUnprotectData.
    private static readonly byte[] Entropy = "Eel-ditor unsaved document backup v1"u8.ToArray();

    private const int UiForbidden = 0x1;

    public static byte[] Protect(byte[] data) => Run(data, protect: true);

    /// <summary>Throws <see cref="CryptographicException"/> when the data is not ours or the key is gone (password reset).</summary>
    public static byte[] Unprotect(byte[] data) => Run(data, protect: false);

    private static byte[] Run(byte[] data, bool protect)
    {
        var input = GCHandle.Alloc(data, GCHandleType.Pinned);
        var entropy = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var inBlob = new DataBlob { Size = data.Length, Data = input.AddrOfPinnedObject() };
            var entropyBlob = new DataBlob { Size = Entropy.Length, Data = entropy.AddrOfPinnedObject() };
            bool ok = protect
                ? CryptProtectData(ref inBlob, null, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out var outBlob)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out outBlob);
            if (!ok) throw new CryptographicException(new Win32Exception(Marshal.GetLastWin32Error()).Message);
            try
            {
                var result = new byte[outBlob.Size];
                Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
                return result;
            }
            finally
            {
                if (!protect) ZeroNative(outBlob);
                LocalFree(outBlob.Data);
            }
        }
        finally
        {
            input.Free();
            entropy.Free();
        }
    }

    private static void ZeroNative(DataBlob blob)
    {
        var zeros = new byte[Math.Min(blob.Size, 1 << 16)];
        for (int done = 0; done < blob.Size; done += zeros.Length)
            Marshal.Copy(zeros, 0, blob.Data + done, Math.Min(zeros.Length, blob.Size - done));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, IntPtr description, ref DataBlob entropy,
        IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr memory);
}
