using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace FTX1RemoteWindows.Services;

/// The WPSD dashboard's admin password (lighttpd basic auth, user pi-star),
/// kept in Windows Credential Manager as "FTX1Remote/WPSD" — the Mac's
/// WPSDAdminCredentials, which keeps it in the login keychain (service
/// "FTX1Remote-WPSD"). Empty when none is stored.
public static class WpsdAdminPassword
{
    private const string Target = "FTX1Remote/WPSD";
    private const int CredTypeGeneric = 1;
    private const int CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;

    /// Empty when none is stored.
    public static string Read()
    {
        if (!CredRead(Target, CredTypeGeneric, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error != ErrorNotFound)
            {
                AppLog.Write($"wpsd: reading the WPSD admin password failed: {new Win32Exception(error).Message}");
            }
            return "";
        }
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
            {
                return "";
            }
            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            CredFree(pointer);
        }
    }

    /// Stores `token`; an empty one removes the credential.
    public static void Write(string token)
    {
        if (token.Length == 0)
        {
            if (!CredDelete(Target, CredTypeGeneric, 0) && Marshal.GetLastWin32Error() is var error && error != ErrorNotFound)
            {
                AppLog.Write($"wpsd: removing the WPSD admin password failed: {new Win32Exception(error).Message}");
            }
            return;
        }
        var bytes = Encoding.UTF8.GetBytes(token);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = CredTypeGeneric,
                TargetName = Target,
                Comment = "FTX1Remote WPSD admin password",
                CredentialBlobSize = bytes.Length,
                CredentialBlob = blob,
                Persist = CredPersistLocalMachine,
                UserName = "admin",
            };
            if (!CredWrite(ref credential, 0))
            {
                AppLog.Write($"wpsd: storing the WPSD admin password failed: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
            }
        }
        finally
        {
            Marshal.FreeHGlobal(blob);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags;
        public int Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist;
        public int AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);

    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr buffer);
}
