using System.Text.Json;
using System.Text.Json.Serialization;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;

namespace MailChecker.Core.Storage;

// The portable format deliberately omits credential IDs, local paths and runtime state.
public static class SettingsBackup
{
    private sealed record Account(string DisplayName, string PresetId, string ImapHost, int ImapPort,
        ImapSecurityMode SecurityMode, string Username, string FolderName, string WebmailUrl,
        bool NotificationsEnabled, bool UseIdle, bool Enabled);

    private sealed record Backup(int MailCheckerVersion, AppSkin Skin, string Language, string TrayMenuSize,
        int PollIntervalSeconds, bool SoundEnabled, bool SystemNotificationsEnabled, bool LaunchOnStartup,
        List<Account> Mailboxes, bool? RestoreSoundEnabled = null, bool? RestoreSystemNotificationsEnabled = null);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    private const int MaxBytes = 4 * 1024 * 1024;

    public static void Export(string path, AppSettings settings)
    {
        var liveFile = OperatingSystem.IsWindows()
            ? AppPaths.GetSettingsFilePath()
            : OperatingSystem.IsMacOS()
                ? MacPaths.GetSettingsFilePath()
                : XdgPaths.GetSettingsFilePath();
        if (string.Equals(Path.GetFullPath(path), liveFile, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();

        var data = new Backup(1, settings.Skin, settings.Language, settings.TrayMenuSize,
            settings.PollIntervalSeconds, settings.SoundEnabled, settings.SystemNotificationsEnabled,
            settings.LaunchOnStartup, settings.Mailboxes.Select(m => new Account(m.DisplayName, m.PresetId,
                m.ImapHost, m.ImapPort, m.SecurityMode, m.Username, m.FolderName, m.WebmailUrl,
                m.NotificationsEnabled, m.UseIdle, m.Enabled)).ToList(),
            settings.RestoreSoundEnabled, settings.RestoreSystemNotificationsEnabled);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, Options);
        if (bytes.Length > MaxBytes) throw new InvalidDataException();

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var stream = new FileStream(temp, options)) stream.Write(bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }

    public static AppSettings Read(string path, AppSettings current)
    {
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > MaxBytes) throw new InvalidDataException();
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        var data = JsonSerializer.Deserialize<Backup>(bytes, Options);
        if (data is not { MailCheckerVersion: 1 } || data.Language != AppLanguages.Normalize(data.Language) ||
            data.TrayMenuSize != TrayMenuSizes.Normalize(data.TrayMenuSize) ||
            data.PollIntervalSeconds is < AppSettings.MinPollIntervalSeconds or > AppSettings.MaxPollIntervalSeconds)
            throw new InvalidDataException();

        var next = new AppSettings
        {
            Skin = data.Skin, Language = data.Language, TrayMenuSize = data.TrayMenuSize,
            PollIntervalSeconds = data.PollIntervalSeconds, SoundEnabled = data.SoundEnabled,
            SystemNotificationsEnabled = data.SystemNotificationsEnabled, LaunchOnStartup = data.LaunchOnStartup,
            RestoreSoundEnabled = data.RestoreSoundEnabled, RestoreSystemNotificationsEnabled = data.RestoreSystemNotificationsEnabled,
            CustomSoundPath = current.CustomSoundPath
        };
        var remaining = current.Mailboxes.ToList();
        foreach (var m in data.Mailboxes)
        {
            if (m is null || !ProviderPresets.All.Any(p => p.Id == m.PresetId) ||
                string.IsNullOrWhiteSpace(m.FolderName)) throw new InvalidDataException();
            var config = new MailboxConfig
            {
                DisplayName = m.DisplayName, PresetId = m.PresetId, ImapHost = m.ImapHost,
                ImapPort = m.ImapPort, SecurityMode = m.SecurityMode, Username = m.Username,
                FolderName = m.FolderName, WebmailUrl = m.WebmailUrl, NotificationsEnabled = m.NotificationsEnabled,
                UseIdle = m.UseIdle, Enabled = m.Enabled
            };
            if (!MailboxValidator.Validate(config, null, hasStoredPassword: true).IsValid)
                throw new InvalidDataException();
            var match = remaining.Find(old => old.SecurityMode == config.SecurityMode && old.HasSameMonitoringIdentity(config));
            if (match != null)
            {
                config.Id = match.Id;
                remaining.Remove(match);
            }
            else config.Enabled = false;
            next.Mailboxes.Add(config);
        }
        next.Normalize();
        return next;
    }
}
