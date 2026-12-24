using System.Runtime.InteropServices;
using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using MailChecker.Linux.Native;

namespace MailChecker.Linux.Platform;

internal interface ISecretServiceBackend : IDisposable
{
    bool IsAvailable { get; }
    bool IsLibraryMissing => false;
    void Store(IReadOnlyDictionary<string, string> attributes, string label, string password);
    bool TryLookup(IReadOnlyDictionary<string, string> attributes, out string? password);
    void Clear(IReadOnlyDictionary<string, string> attributes);
}

/// <summary>
/// Linux credential store backed strictly by Freedesktop Secret Service (libsecret-1).
/// Never falls back to plaintext files or environment variables.
/// </summary>
public sealed class LinuxSecretServiceCredentialStore : ICredentialStore, IDisposable
{
    public const string SchemaName = "org.mailchecker.MailboxPassword";
    public const string ServiceAttributeName = "service";
    public const string ServiceAttributeValue = "mailchecker";
    public const string TargetAttributeName = "target";

    private readonly ISecretServiceBackend _backend;

    public LinuxSecretServiceCredentialStore()
        : this(new LibSecretBackend())
    {
    }

    internal LinuxSecretServiceCredentialStore(ISecretServiceBackend backend)
    {
        _backend = backend ?? throw new ArgumentNullException(nameof(backend));
    }

    public static IReadOnlyDictionary<string, string> BuildAttributes(string mailboxId)
    {
        var targetName = CredentialKeyBuilder.BuildTargetName(mailboxId);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [ServiceAttributeName] = ServiceAttributeValue,
            [TargetAttributeName] = targetName
        };
    }

    public void SavePassword(string mailboxId, string username, string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new ArgumentException(AppStrings.CredentialPasswordEmpty(), nameof(password));
        }

        EnsureAvailable();
        var attributes = BuildAttributes(mailboxId);
        var label = AppStrings.CredentialComment();
        _backend.Store(attributes, label, password);
    }

    public bool TryGetPassword(string mailboxId, out string? password)
    {
        password = null;
        EnsureAvailable();
        var attributes = BuildAttributes(mailboxId);
        return _backend.TryLookup(attributes, out password);
    }

    public bool HasPassword(string mailboxId)
    {
        if (!_backend.IsAvailable)
        {
            return false;
        }

        try
        {
            var attributes = BuildAttributes(mailboxId);
            return _backend.TryLookup(attributes, out var password) && !string.IsNullOrEmpty(password);
        }
        catch
        {
            return false;
        }
    }

    public void DeletePassword(string mailboxId)
    {
        EnsureAvailable();
        var attributes = BuildAttributes(mailboxId);
        _backend.Clear(attributes);
    }

    public void Dispose() => _backend.Dispose();

    private void EnsureAvailable()
    {
        if (_backend.IsLibraryMissing)
        {
            throw new SecretStoreException(AppStrings.SecretServiceLibraryMissing());
        }

        if (!_backend.IsAvailable)
        {
            throw new SecretStoreException(AppStrings.SecretServiceUnavailable());
        }
    }

    private sealed class LibSecretBackend : ISecretServiceBackend
    {
        private readonly object _sync = new();
        private readonly bool _libraryPresent;
        private IntPtr _schema;
        private bool _disposed;

        public LibSecretBackend()
        {
            _libraryPresent = LibSecretNative.IsLibraryAvailable();
        }

        public bool IsAvailable => _libraryPresent && !_disposed;
        public bool IsLibraryMissing => !_libraryPresent;

        public void Store(IReadOnlyDictionary<string, string> attributes, string label, string password)
        {
            lock (_sync)
            {
                var schema = EnsureSchemaUnsafe();
                var attrTable = GLibNative.CreateStringHashTable(attributes);
                try
                {
                    var ok = LibSecretNative.secret_password_storev_sync(
                        schema,
                        attrTable,
                        LibSecretNative.SecretCollectionDefault,
                        label,
                        password,
                        IntPtr.Zero,
                        out var errorPtr);

                    if (errorPtr != IntPtr.Zero)
                    {
                        var detail = GLibNative.ConsumeGError(ref errorPtr);
                        throw new SecretStoreException(AppStrings.SecretServiceSaveFailed(detail));
                    }

                    if (ok == 0)
                    {
                        throw new SecretStoreException(AppStrings.SecretServiceSaveFailed());
                    }
                }
                finally
                {
                    GLibNative.g_hash_table_unref(attrTable);
                }
            }
        }

        public bool TryLookup(IReadOnlyDictionary<string, string> attributes, out string? password)
        {
            password = null;
            lock (_sync)
            {
                var schema = EnsureSchemaUnsafe();
                var attrTable = GLibNative.CreateStringHashTable(attributes);
                try
                {
                    var secretPtr = LibSecretNative.secret_password_lookupv_sync(
                        schema,
                        attrTable,
                        IntPtr.Zero,
                        out var errorPtr);

                    if (errorPtr != IntPtr.Zero)
                    {
                        var detail = GLibNative.ConsumeGError(ref errorPtr);
                        if (secretPtr != IntPtr.Zero)
                        {
                            LibSecretNative.secret_password_free(secretPtr);
                        }

                        throw new SecretStoreException(AppStrings.SecretServiceReadFailed(detail));
                    }

                    if (secretPtr == IntPtr.Zero)
                    {
                        return false;
                    }

                    try
                    {
                        password = Marshal.PtrToStringUTF8(secretPtr);
                        return !string.IsNullOrEmpty(password);
                    }
                    finally
                    {
                        // libsecret securely zeroes the native buffer before freeing it.
                        LibSecretNative.secret_password_free(secretPtr);
                    }
                }
                finally
                {
                    GLibNative.g_hash_table_unref(attrTable);
                }
            }
        }

        public void Clear(IReadOnlyDictionary<string, string> attributes)
        {
            lock (_sync)
            {
                var schema = EnsureSchemaUnsafe();
                var attrTable = GLibNative.CreateStringHashTable(attributes);
                try
                {
                    _ = LibSecretNative.secret_password_clearv_sync(
                        schema,
                        attrTable,
                        IntPtr.Zero,
                        out var errorPtr);

                    if (errorPtr != IntPtr.Zero)
                    {
                        var detail = GLibNative.ConsumeGError(ref errorPtr);
                        throw new SecretStoreException(AppStrings.SecretServiceDeleteFailed(detail));
                    }
                }
                finally
                {
                    GLibNative.g_hash_table_unref(attrTable);
                }
            }
        }

        private IntPtr EnsureSchemaUnsafe()
        {
            if (!_libraryPresent || _disposed)
            {
                throw new SecretStoreException(AppStrings.SecretServiceUnavailable());
            }

            if (_schema != IntPtr.Zero)
            {
                return _schema;
            }

            var schemaAttrs = GLibNative.CreateSchemaAttributeTypeHashTable(
            [
                (ServiceAttributeName, LibSecretNative.SecretSchemaAttributeString),
                (TargetAttributeName, LibSecretNative.SecretSchemaAttributeString)
            ]);

            try
            {
                _schema = LibSecretNative.secret_schema_newv(
                    SchemaName,
                    LibSecretNative.SecretSchemaNone,
                    schemaAttrs);

                if (_schema == IntPtr.Zero)
                {
                    throw new SecretStoreException(AppStrings.SecretServiceUnavailable());
                }

                return _schema;
            }
            finally
            {
                GLibNative.g_hash_table_unref(schemaAttrs);
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                if (_schema != IntPtr.Zero)
                {
                    LibSecretNative.secret_schema_unref(_schema);
                    _schema = IntPtr.Zero;
                }
            }
        }
    }
}
