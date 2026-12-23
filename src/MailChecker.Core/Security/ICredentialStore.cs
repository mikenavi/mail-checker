using MailChecker.Core.Localization;

namespace MailChecker.Core.Security;

/// <summary>
/// Хранилище паролей приложений. В Windows реализуется через Windows Credential Manager,
/// в Linux — через Freedesktop Secret Service (libsecret) без plaintext fallback.
/// </summary>
public interface ICredentialStore
{
    void SavePassword(string mailboxId, string username, string password);

    bool TryGetPassword(string mailboxId, out string? password);

    bool HasPassword(string mailboxId);

    void DeletePassword(string mailboxId);
}

/// <summary>
/// Safe, localized error raised when the OS secret store (for example Linux Secret Service)
/// is unavailable, locked, or refuses to persist/read a credential. Never contains raw secrets.
/// </summary>
public sealed class SecretStoreException : InvalidOperationException
{
    public SecretStoreException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

public static class CredentialKeyBuilder
{
    public const string TargetPrefix = "MailChecker:mailbox:";

    public static string BuildTargetName(string mailboxId)
    {
        if (string.IsNullOrWhiteSpace(mailboxId))
        {
            throw new ArgumentException(AppStrings.MailboxIdEmpty(), nameof(mailboxId));
        }

        return TargetPrefix + mailboxId.Trim();
    }
}
