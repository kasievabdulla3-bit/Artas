using System.Runtime.InteropServices;
using System.Text;
using Artas.Core.Security;

namespace Artas.Infrastructure.Security;

public sealed class WindowsCredentialManagerStore : ISecureCredentialStore
{
    private const uint CredentialTypeGeneric = 1;
    private const uint CredentialPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private readonly object _gate = new();

    public string BackendName => "windows-credential-manager";

    public bool IsAvailable => OperatingSystem.IsWindows();

    public ISecureCredentialStore.ReadResult Read(string key)
    {
        if (!IsAvailable)
        {
            return ISecureCredentialStore.ReadResult.Unavailable("Windows Credential Manager доступен только на Windows.");
        }

        if (!SecureCredentialKey.IsValid(key))
        {
            return ISecureCredentialStore.ReadResult.Failure("Недопустимое внутреннее имя credential.");
        }

        lock (_gate)
        {
            var target = TargetName(key);
            if (!CredReadW(target, CredentialTypeGeneric, 0, out var credential))
            {
                return Marshal.GetLastWin32Error() == ErrorNotFound
                    ? ISecureCredentialStore.ReadResult.NotFound()
                    : ISecureCredentialStore.ReadResult.Failure("Не удалось прочитать ключ из Windows Credential Manager.");
            }

            var bytes = Array.Empty<byte>();
            try
            {
                var native = Marshal.PtrToStructure<NativeCredential>(credential);
                if (native.CredentialBlobSize is 0 or > 4096 || native.CredentialBlob == IntPtr.Zero)
                {
                    return ISecureCredentialStore.ReadResult.Failure("Windows Credential Manager вернул некорректный credential blob.");
                }

                bytes = new byte[native.CredentialBlobSize];
                Marshal.Copy(native.CredentialBlob, bytes, 0, bytes.Length);
                var value = Encoding.UTF8.GetString(bytes);
                return value.Length == 0
                    ? ISecureCredentialStore.ReadResult.NotFound()
                    : ISecureCredentialStore.ReadResult.Found(value);
            }
            catch (Exception error) when (error is ArgumentException or DecoderFallbackException or InvalidOperationException or AccessViolationException)
            {
                return ISecureCredentialStore.ReadResult.Failure("Не удалось безопасно прочитать ключ из Windows Credential Manager.");
            }
            finally
            {
                CryptographicOperationsZero(bytes);
                CredFree(credential);
            }
        }
    }

    public bool TryWrite(string key, string value, out string failure)
    {
        if (!IsAvailable)
        {
            failure = "Windows Credential Manager доступен только на Windows.";
            return false;
        }

        if (!SecureCredentialKey.IsValid(key) || value.Length == 0 || Encoding.UTF8.GetByteCount(value) > 2048)
        {
            failure = "Недопустимое внутреннее имя или размер credential.";
            return false;
        }

        lock (_gate)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            var blob = IntPtr.Zero;
            try
            {
                blob = Marshal.AllocHGlobal(bytes.Length);
                Marshal.Copy(bytes, 0, blob, bytes.Length);
                var fileTime = DateTime.UtcNow.ToFileTimeUtc();
                var credential = new ManagedCredential
                {
                    Flags = 0,
                    Type = CredentialTypeGeneric,
                    TargetName = TargetName(key),
                    Comment = "Artas provider credential",
                    LastWritten = new System.Runtime.InteropServices.ComTypes.FILETIME
                    {
                        dwLowDateTime = (int)(fileTime & 0xffffffffL),
                        dwHighDateTime = (int)(fileTime >> 32),
                    },
                    CredentialBlobSize = (uint)bytes.Length,
                    CredentialBlob = blob,
                    Persist = CredentialPersistLocalMachine,
                    AttributeCount = 0,
                    Attributes = IntPtr.Zero,
                    TargetAlias = null,
                    UserName = Environment.UserName,
                };

                if (CredWriteW(ref credential, 0))
                {
                    failure = string.Empty;
                    return true;
                }

                failure = "Не удалось сохранить ключ в Windows Credential Manager.";
                return false;
            }
            catch (Exception exception) when (exception is OutOfMemoryException or ArgumentException or InvalidOperationException)
            {
                failure = "Не удалось сохранить ключ в Windows Credential Manager.";
                return false;
            }
            finally
            {
                CryptographicOperationsZero(bytes);
                if (blob != IntPtr.Zero)
                {
                    ZeroNativeMemory(blob, bytes.Length);
                    Marshal.FreeHGlobal(blob);
                }
            }
        }
    }

    public bool TryDelete(string key, out string failure)
    {
        if (!IsAvailable)
        {
            failure = "Windows Credential Manager доступен только на Windows.";
            return false;
        }

        if (!SecureCredentialKey.IsValid(key))
        {
            failure = "Недопустимое внутреннее имя credential.";
            return false;
        }

        lock (_gate)
        {
            if (CredDeleteW(TargetName(key), CredentialTypeGeneric, 0) || Marshal.GetLastWin32Error() == ErrorNotFound)
            {
                failure = string.Empty;
                return true;
            }

            failure = "Не удалось удалить ключ из Windows Credential Manager.";
            return false;
        }
    }

    private static string TargetName(string key) => "Artas/" + key;

    private static void CryptographicOperationsZero(byte[] bytes)
    {
        if (bytes.Length != 0)
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(bytes);
        }
    }

    private static void ZeroNativeMemory(IntPtr memory, int length)
    {
        var zeros = new byte[length];
        Marshal.Copy(zeros, 0, memory, length);
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string targetName, uint type, uint flags, out IntPtr credential);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref ManagedCredential credential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string targetName, uint type, uint flags);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern void CredFree(IntPtr buffer);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ManagedCredential
    {
        public uint Flags;
        public uint Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }
}
