using System.Text.Json.Serialization;
using MailChecker.Core.Localization;

namespace MailChecker.Core.Models;

public enum AppSkin { Black, White, Dark }

/// <summary>
/// Глобальные настройки приложения, сохраняемые в JSON.
/// Не содержит паролей или токенов.
/// </summary>
public sealed class AppSettings
{
    public const int MinPollIntervalSeconds = 15;
    public const int MaxPollIntervalSeconds = 3600;
    public const int DefaultPollIntervalSeconds = 60;

    public int SchemaVersion { get; set; } = 1;

    public AppSkin Skin { get; set; } = AppSkin.Black;

    // Read older settings without writing the two former theme switches.
    public bool LightTheme { set { if (value) Skin = AppSkin.White; } }
    public bool UseT3Palette { set { if (value && Skin != AppSkin.White) Skin = AppSkin.Dark; } }

    public string Language { get; set; } = AppLanguages.Default;

    public string TrayMenuSize { get; set; } = TrayMenuSizes.Default;

    public int PollIntervalSeconds { get; set; } = DefaultPollIntervalSeconds;

    public bool SoundEnabled { get; set; } = true;

    public bool SystemNotificationsEnabled { get; set; } = true;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RestoreSoundEnabled { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RestoreSystemNotificationsEnabled { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? NotificationsPausedUntilUtc { get; set; }

    public bool LaunchOnStartup { get; set; }

    public string? CustomSoundPath { get; set; }

    public List<MailboxConfig> Mailboxes { get; set; } = new();

    /// <summary>
    /// Toggles global tray notifications off/on while preserving the user's individual
    /// Sound and System Notifications channel selections across the mute/unmute cycle.
    /// </summary>
    public void ToggleGlobalNotificationsFromTray()
    {
        if (SoundEnabled || SystemNotificationsEnabled)
        {
            RestoreSoundEnabled = SoundEnabled;
            RestoreSystemNotificationsEnabled = SystemNotificationsEnabled;
            SoundEnabled = false;
            SystemNotificationsEnabled = false;
            return;
        }

        if ((RestoreSoundEnabled ?? false) || (RestoreSystemNotificationsEnabled ?? false))
        {
            SoundEnabled = RestoreSoundEnabled ?? false;
            SystemNotificationsEnabled = RestoreSystemNotificationsEnabled ?? false;
        }
        else
        {
            SoundEnabled = true;
            SystemNotificationsEnabled = true;
        }

        RestoreSoundEnabled = null;
        RestoreSystemNotificationsEnabled = null;
    }

    public void Normalize()
    {
        SchemaVersion = 1;
        if (!Enum.IsDefined(Skin)) Skin = AppSkin.Black;
        Language = AppLanguages.Normalize(Language);
        TrayMenuSize = TrayMenuSizes.Normalize(TrayMenuSize);
        PollIntervalSeconds = Math.Clamp(
            PollIntervalSeconds <= 0 ? DefaultPollIntervalSeconds : PollIntervalSeconds,
            MinPollIntervalSeconds,
            MaxPollIntervalSeconds);

        if (SoundEnabled || SystemNotificationsEnabled ||
            !((RestoreSoundEnabled ?? false) || (RestoreSystemNotificationsEnabled ?? false)))
        {
            RestoreSoundEnabled = null;
            RestoreSystemNotificationsEnabled = null;
        }

        if (NotificationsPausedUntilUtc.HasValue)
        {
            NotificationsPausedUntilUtc = NotificationsPausedUntilUtc.Value.ToUniversalTime();
        }

        Mailboxes ??= new List<MailboxConfig>();
        Mailboxes.RemoveAll(m => m is null);

        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mailbox in Mailboxes)
        {
            if (string.IsNullOrWhiteSpace(mailbox.Id) || !seenIds.Add(mailbox.Id))
            {
                mailbox.Id = Guid.NewGuid().ToString("N");
                seenIds.Add(mailbox.Id);
            }

            mailbox.DisplayName = (mailbox.DisplayName ?? string.Empty).Trim();
            mailbox.ImapHost = (mailbox.ImapHost ?? string.Empty).Trim();
            mailbox.Username = (mailbox.Username ?? string.Empty).Trim();
            mailbox.FolderName = string.IsNullOrWhiteSpace(mailbox.FolderName) ? "INBOX" : mailbox.FolderName.Trim();
            mailbox.WebmailUrl = (mailbox.WebmailUrl ?? string.Empty).Trim();
            mailbox.ImapPort = mailbox.ImapPort is >= 1 and <= 65535 ? mailbox.ImapPort : 993;
            if (!Enum.IsDefined(mailbox.SecurityMode))
            {
                mailbox.SecurityMode = ImapSecurityMode.SslOnConnect;
            }
        }
    }

    public AppSettings Clone()
    {
        return new AppSettings
        {
            SchemaVersion = SchemaVersion,
            Language = Language,
            Skin = Skin,
            TrayMenuSize = TrayMenuSize,
            PollIntervalSeconds = PollIntervalSeconds,
            SoundEnabled = SoundEnabled,
            SystemNotificationsEnabled = SystemNotificationsEnabled,
            RestoreSoundEnabled = RestoreSoundEnabled,
            RestoreSystemNotificationsEnabled = RestoreSystemNotificationsEnabled,
            NotificationsPausedUntilUtc = NotificationsPausedUntilUtc,
            LaunchOnStartup = LaunchOnStartup,
            CustomSoundPath = CustomSoundPath,
            Mailboxes = Mailboxes.Select(m => m.Clone()).ToList()
        };
    }
}
