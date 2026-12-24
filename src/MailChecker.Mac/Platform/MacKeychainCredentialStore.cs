using System.Runtime.InteropServices;
using System.Text;
using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using MailChecker.Core.Storage;
using MailChecker.Mac.Native;

namespace MailChecker.Mac.Platform;

internal interface IMacKeychainBackend
{
    bool IsAvailable { get; }
    void Save(string service, string account, string label, byte[] secretUtf8);
    bool TryGet(string service, string account, out byte[]? secretUtf8);
    bool HasItem(string service, string account);
    void Delete(string service, string account);
}

/// <summary>
/// macOS credential store backed strictly by Apple's Security.framework Keychain API
/// (SecItemAdd / SecItemCopyMatching / SecItemUpdate / SecItemDelete).
/// Never invokes external CLI processes, never passes passwords in process arguments,
/// never logs secrets, and never falls back to plaintext files.
/// </summary>
public sealed class MacKeychainCredentialStore : ICredentialStore
{
    public const string ServiceName = MacPaths.BundleIdentifier;

    private readonly IMacKeychainBackend _backend;

    public MacKeychainCredentialStore()
        : this(new SecurityFrameworkKeychainBackend())
    {
    }

    internal MacKeychainCredentialStore(IMacKeychainBackend backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    public static string BuildAccountName(string mailboxId) =>
        CredentialKeyBuilder.BuildTargetName(mailboxId);

    public void SavePassword(string mailboxId, string username, string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException(AppStrings.CredentialPasswordEmpty(), nameof(password));
        }

        EnsureAvailable();
        var account = BuildAccountName(mailboxId);
        var label = AppStrings.CredentialComment();
        var bytes = Encoding.UTF8.GetBytes(password);
        try
        {
            _backend.Save(ServiceName, account, label, bytes);
        }
        finally
        {
            Array.Clear(bytes);
        }
    }

    public bool TryGetPassword(string mailboxId, out string? password)
    {
        password = null;
        EnsureAvailable();
        var account = BuildAccountName(mailboxId);
        if (!_backend.TryGet(ServiceName, account, out var bytes) || bytes is null || bytes.Length == 0)
        {
            return false;
        }

        try
        {
            password = Encoding.UTF8.GetString(bytes);
            return !string.IsNullOrEmpty(password);
        }
        finally
        {
            Array.Clear(bytes);
        }
    }

    public bool HasPassword(string mailboxId)
    {
        if (!_backend.IsAvailable)
        {
            return false;
        }

        try
        {
            var account = BuildAccountName(mailboxId);
            return _backend.HasItem(ServiceName, account);
        }
        catch
        {
            return false;
        }
    }

    public void DeletePassword(string mailboxId)
    {
        EnsureAvailable();
        var account = BuildAccountName(mailboxId);
        _backend.Delete(ServiceName, account);
    }

    private void EnsureAvailable()
    {
        if (!_backend.IsAvailable)
        {
            throw new SecretStoreException(AppStrings.KeychainUnavailable());
        }
    }

    private sealed class SecurityFrameworkKeychainBackend : IMacKeychainBackend
    {
        private readonly bool _available = MacNative.IsLibraryAvailable();

        public bool IsAvailable => _available;

        public void Save(string service, string account, string label, byte[] secretUtf8)
        {
            if (!_available)
            {
                throw new SecretStoreException(AppStrings.KeychainUnavailable());
            }

            var status = MacNative.mc_mac_keychain_set(service, account, label, secretUtf8, secretUtf8.Length);
            if (status != MacNative.ErrSecSuccess)
            {
                var detail = FormatOsStatus(status);
                throw new SecretStoreException(AppStrings.KeychainSaveFailed(detail));
            }
        }

        public bool TryGet(string service, string account, out byte[]? secretUtf8)
        {
            secretUtf8 = null;
            if (!_available)
            {
                throw new SecretStoreException(AppStrings.KeychainUnavailable());
            }

            var status = MacNative.mc_mac_keychain_get(service, account, out var ptr, out var len);
            if (status == MacNative.ErrSecItemNotFound)
            {
                if (ptr != IntPtr.Zero)
                {
                    MacNative.mc_mac_secure_free(ptr, len);
                }

                return false;
            }

            if (status != MacNative.ErrSecSuccess)
            {
                if (ptr != IntPtr.Zero)
                {
                    MacNative.mc_mac_secure_free(ptr, len);
                }

                var detail = FormatOsStatus(status);
                throw new SecretStoreException(AppStrings.KeychainReadFailed(detail));
            }

            if (ptr == IntPtr.Zero || len <= 0)
            {
                if (ptr != IntPtr.Zero)
                {
                    MacNative.mc_mac_secure_free(ptr, len);
                }

                return false;
            }

            try
            {
                var buffer = new byte[len];
                Marshal.Copy(ptr, buffer, 0, len);
                secretUtf8 = buffer;
                return true;
            }
            finally
            {
                MacNative.mc_mac_secure_free(ptr, len);
            }
        }

        public bool HasItem(string service, string account)
        {
            if (!_available)
            {
                return false;
            }

            var status = MacNative.mc_mac_keychain_has(service, account, out var found);
            return status == MacNative.ErrSecSuccess && found != 0;
        }

        public void Delete(string service, string account)
        {
            if (!_available)
            {
                throw new SecretStoreException(AppStrings.KeychainUnavailable());
            }

            var status = MacNative.mc_mac_keychain_delete(service, account);
            if (status != MacNative.ErrSecSuccess && status != MacNative.ErrSecItemNotFound)
            {
                var detail = FormatOsStatus(status);
                throw new SecretStoreException(AppStrings.KeychainDeleteFailed(detail));
            }
        }

        private static string FormatOsStatus(int status)
        {
            var ptr = MacNative.mc_mac_keychain_copy_error_message(status);
            var msg = MacNative.ReadAndFreeUtf8(ptr);
            return string.IsNullOrWhiteSpace(msg)
                ? $"OSStatus {status}"
                : $"{msg} (OSStatus {status})";
        }
    }
}
