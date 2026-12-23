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

    public bool LaunchOnStartup { get; set; }

    public string? CustomSoundPath { get; set; }

    public List<MailboxConfig> Mailboxes { get; set; } = new();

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

        Mailboxes ??= new List<MailboxConfig>();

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
            LaunchOnStartup = LaunchOnStartup,
            CustomSoundPath = CustomSoundPath,
            Mailboxes = Mailboxes.Select(m => m.Clone()).ToList()
        };
    }
}
