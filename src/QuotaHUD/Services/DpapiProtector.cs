using System.Runtime.InteropServices;
using System.Text;

namespace QuotaHUD.Services;

public static class DpapiProtector
{
    private const int CryptProtectUiForbidden = 0x01;
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("QuotaHUD.Credentials.v1");

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public static string? Protect(string? plaintext)
    {
        if (string.IsNullOrWhiteSpace(plaintext))
        {
            return null;
        }

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var inBlob = CreateBlob(plainBytes);
        var entropyBlob = CreateBlob(Entropy);
        var outBlob = default(DataBlob);

        try
        {
            var ok = CryptProtectData(
                ref inBlob,
                "QuotaHUD",
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out outBlob);

            if (!ok || outBlob.pbData == IntPtr.Zero || outBlob.cbData <= 0)
            {
                return null;
            }

            var protectedBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, protectedBytes, 0, outBlob.cbData);
            return Convert.ToBase64String(protectedBytes);
        }
        finally
        {
            FreeHGlobalBlob(ref inBlob);
            FreeHGlobalBlob(ref entropyBlob);
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }

    public static string? Unprotect(string? base64Protected)
    {
        if (string.IsNullOrWhiteSpace(base64Protected))
        {
            return null;
        }

        byte[] protectedBytes;
        try
        {
            protectedBytes = Convert.FromBase64String(base64Protected.Trim());
        }
        catch (FormatException)
        {
            return null;
        }

        if (protectedBytes.Length == 0)
        {
            return null;
        }

        var inBlob = CreateBlob(protectedBytes);
        var entropyBlob = CreateBlob(Entropy);
        var outBlob = default(DataBlob);

        try
        {
            var ok = CryptUnprotectData(
                ref inBlob,
                IntPtr.Zero,
                ref entropyBlob,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectUiForbidden,
                out outBlob);

            if (!ok || outBlob.pbData == IntPtr.Zero || outBlob.cbData <= 0)
            {
                return null;
            }

            var plainBytes = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, plainBytes, 0, outBlob.cbData);
            return Encoding.UTF8.GetString(plainBytes);
        }
        finally
        {
            FreeHGlobalBlob(ref inBlob);
            FreeHGlobalBlob(ref entropyBlob);
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }

    private static DataBlob CreateBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { cbData = bytes.Length, pbData = ptr };
    }

    private static void FreeHGlobalBlob(ref DataBlob blob)
    {
        if (blob.pbData != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(blob.pbData);
            blob.pbData = IntPtr.Zero;
            blob.cbData = 0;
        }
    }
}
