using MailChecker.Core.Localization;

namespace MailChecker.Core.Security;

/// <summary>
/// Хранилище паролей приложений. В Windows реализуется через Windows Credential Manager.
/// </summary>
public interface ICredentialStore
{
    void SavePassword(string mailboxId, string username, string password);

    bool TryGetPassword(string mailboxId, out string? password);

    bool HasPassword(string mailboxId);

    void DeletePassword(string mailboxId);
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
