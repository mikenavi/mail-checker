using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using ComTypes = System.Runtime.InteropServices.ComTypes;

namespace MailChecker.App.Platform;

/// <summary>
/// Реализация хранилища паролей приложений поверх Windows Credential Manager (advapi32.dll).
/// </summary>
public sealed class WindowsCredentialStore : ICredentialStore
{
    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2;
    private const int ErrorNotFound = 1168;
    private const int MaxCredentialBlobBytes = 2560;

    public void SavePassword(string mailboxId, string username, string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException(AppStrings.CredentialPasswordEmpty(), nameof(password));
        }

        var targetName = CredentialKeyBuilder.BuildTargetName(mailboxId);
        var secretBytes = Encoding.Unicode.GetBytes(password);

        if (secretBytes.Length > MaxCredentialBlobBytes)
        {
            CryptographicOperations.ZeroMemory(secretBytes);
            throw new InvalidOperationException(AppStrings.CredentialPasswordTooLarge());
        }

        var targetPtr = IntPtr.Zero;
        var userPtr = IntPtr.Zero;
        var commentPtr = IntPtr.Zero;
        var blobPtr = IntPtr.Zero;

        try
        {
            targetPtr = Marshal.StringToCoTaskMemUni(targetName);
            userPtr = Marshal.StringToCoTaskMemUni(username ?? string.Empty);
            commentPtr = Marshal.StringToCoTaskMemUni(AppStrings.CredentialComment());
            blobPtr = Marshal.AllocCoTaskMem(secretBytes.Length);
            Marshal.Copy(secretBytes, 0, blobPtr, secretBytes.Length);

            var credential = new NativeCredential
            {
                Flags = 0,
                Type = CredTypeGeneric,
                TargetName = targetPtr,
                Comment = commentPtr,
                CredentialBlobSize = (uint)secretBytes.Length,
                CredentialBlob = blobPtr,
                Persist = CredPersistLocalMachine,
                AttributeCount = 0,
                Attributes = IntPtr.Zero,
                TargetAlias = IntPtr.Zero,
                UserName = userPtr
            };

            if (!CredWriteW(ref credential, 0))
            {
                var errorCode = Marshal.GetLastWin32Error();
                throw new Win32Exception(
                    errorCode,
                    AppStrings.CredentialSaveFailed(errorCode));
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);

            if (blobPtr != IntPtr.Zero)
            {
                var zeros = new byte[secretBytes.Length];
                Marshal.Copy(zeros, 0, blobPtr, zeros.Length);
                Marshal.FreeCoTaskMem(blobPtr);
            }

            if (targetPtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(targetPtr);
            }

            if (userPtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(userPtr);
            }

            if (commentPtr != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(commentPtr);
            }
        }
    }

    public bool TryGetPassword(string mailboxId, out string? password)
    {
        password = null;
        var targetName = CredentialKeyBuilder.BuildTargetName(mailboxId);

        if (!CredReadW(targetName, CredTypeGeneric, 0, out var credPtr))
        {
            var errorCode = Marshal.GetLastWin32Error();
            if (errorCode == ErrorNotFound)
            {
                return false;
            }

            throw new Win32Exception(
                errorCode,
                AppStrings.CredentialReadFailed(errorCode));
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(credPtr);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0)
            {
                return false;
            }

            var bytes = new byte[credential.CredentialBlobSize];
            try
            {
                Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
                password = Encoding.Unicode.GetString(bytes);
                return !string.IsNullOrEmpty(password);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(bytes);
            }
        }
        finally
        {
            CredFree(credPtr);
        }
    }

    public bool HasPassword(string mailboxId)
    {
        var targetName = CredentialKeyBuilder.BuildTargetName(mailboxId);
        if (!CredReadW(targetName, CredTypeGeneric, 0, out var credPtr))
        {
            return false;
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeCredential>(credPtr);
            return credential.CredentialBlob != IntPtr.Zero && credential.CredentialBlobSize > 0;
        }
        finally
        {
            CredFree(credPtr);
        }
    }

    public void DeletePassword(string mailboxId)
    {
        var targetName = CredentialKeyBuilder.BuildTargetName(mailboxId);
        if (!CredDeleteW(targetName, CredTypeGeneric, 0))
        {
            var errorCode = Marshal.GetLastWin32Error();
            if (errorCode == ErrorNotFound)
            {
                return;
            }

            throw new Win32Exception(
                errorCode,
                AppStrings.CredentialDeleteFailed(errorCode));
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NativeCredential
    {
        public uint Flags;
        public uint Type;
        public IntPtr TargetName;
        public IntPtr Comment;
        public ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist;
        public uint AttributeCount;
        public IntPtr Attributes;
        public IntPtr TargetAlias;
        public IntPtr UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredReadW(string target, uint type, uint reservedFlag, out IntPtr credentialPtr);

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWriteW(ref NativeCredential userCredential, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDeleteW(string target, uint type, uint flags);

    [DllImport("advapi32.dll", EntryPoint = "CredFree", SetLastError = false)]
    private static extern void CredFree(IntPtr cred);
}
