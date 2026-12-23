using MailChecker.Core.Localization;
using MailChecker.Core.Presets;
using MailChecker.Core.Security;

namespace MailChecker.Core.Models;

/// <summary>
/// Настройки одного почтового ящика.
/// Пароли и любые секреты намеренно отсутствуют в этой модели и хранятся только в Windows Credential Manager.
/// </summary>
public sealed class MailboxConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string DisplayName { get; set; } = string.Empty;

    public string PresetId { get; set; } = ProviderPresets.GmailId;

    public string ImapHost { get; set; } = string.Empty;

    public int ImapPort { get; set; } = 993;

    public ImapSecurityMode SecurityMode { get; set; } = ImapSecurityMode.SslOnConnect;

    public string Username { get; set; } = string.Empty;

    public string FolderName { get; set; } = "INBOX";

    public string WebmailUrl { get; set; } = string.Empty;

    public bool NotificationsEnabled { get; set; } = true;

    public bool UseIdle { get; set; } = true;

    public bool Enabled { get; set; } = true;

    public MailboxConfig Clone()
    {
        return new MailboxConfig
        {
            Id = Id,
            DisplayName = DisplayName,
            PresetId = PresetId,
            ImapHost = ImapHost,
            ImapPort = ImapPort,
            SecurityMode = SecurityMode,
            Username = Username,
            FolderName = FolderName,
            WebmailUrl = WebmailUrl,
            NotificationsEnabled = NotificationsEnabled,
            UseIdle = UseIdle,
            Enabled = Enabled
        };
    }

    public string GetEffectiveDisplayName(string? language = null) =>
        !string.IsNullOrWhiteSpace(DisplayName)
            ? DisplayName.Trim()
            : (!string.IsNullOrWhiteSpace(Username) ? Username.Trim() : AppStrings.UntitledMailbox(language));

    public string EffectiveDisplayName => GetEffectiveDisplayName();

    public string EffectiveFolderName =>
        string.IsNullOrWhiteSpace(FolderName) ? "INBOX" : FolderName.Trim();

    public static string NormalizeFolderIdentity(string? folderName)
    {
        var normalized = string.IsNullOrWhiteSpace(folderName) ? "INBOX" : folderName.Trim();
        return string.Equals(normalized, "INBOX", StringComparison.OrdinalIgnoreCase)
            ? "INBOX"
            : normalized;
    }

    /// <summary>
    /// Compares the IMAP monitoring identity (server, port, case-sensitive username, and folder).
    /// Used to reset unread baselines when target mailbox identity changes (even while disabled).
    /// </summary>
    public bool HasSameMonitoringIdentity(MailboxConfig other)
    {
        ArgumentNullException.ThrowIfNull(other);

        return string.Equals(ImapHost.Trim(), other.ImapHost.Trim(), StringComparison.OrdinalIgnoreCase) &&
               ImapPort == other.ImapPort &&
               string.Equals(Username.Trim(), other.Username.Trim(), StringComparison.Ordinal) &&
               string.Equals(
                   NormalizeFolderIdentity(FolderName),
                   NormalizeFolderIdentity(other.FolderName),
                   StringComparison.Ordinal);
    }
}

public sealed record MailboxValidationResult(bool IsValid, IReadOnlyList<string> Errors)
{
    public static MailboxValidationResult Success { get; } = new(true, Array.Empty<string>());

    public string JoinedErrors => string.Join(Environment.NewLine, Errors);
}

public static class MailboxValidator
{
    public static MailboxValidationResult Validate(
        MailboxConfig config,
        string? newPassword,
        bool hasStoredPassword,
        string? language = null)
    {
        ArgumentNullException.ThrowIfNull(config);

        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(config.DisplayName))
        {
            errors.Add(AppStrings.ValidationDisplayNameRequired(language));
        }

        if (string.IsNullOrWhiteSpace(config.ImapHost))
        {
            errors.Add(AppStrings.ValidationImapHostRequired(language));
        }
        else if (config.ImapHost.Trim().Any(char.IsWhiteSpace))
        {
            errors.Add(AppStrings.ValidationImapHostNoSpaces(language));
        }

        if (config.ImapPort is < 1 or > 65535)
        {
            errors.Add(AppStrings.ValidationImapPortRange(language));
        }

        if (string.IsNullOrWhiteSpace(config.Username))
        {
            errors.Add(AppStrings.ValidationUsernameRequired(language));
        }

        if (string.IsNullOrEmpty(newPassword) && !hasStoredPassword)
        {
            errors.Add(AppStrings.ValidationPasswordRequired(language));
        }

        if (!string.IsNullOrWhiteSpace(config.WebmailUrl) &&
            !WebUrlValidator.TryValidate(config.WebmailUrl, out _, out var urlError, language))
        {
            errors.Add(urlError ?? AppStrings.ValidationInvalidWebmailUrl(language));
        }

        return errors.Count == 0
            ? MailboxValidationResult.Success
            : new MailboxValidationResult(false, errors);
    }
}
