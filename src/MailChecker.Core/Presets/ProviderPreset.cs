using MailChecker.Core.Localization;
using MailChecker.Core.Models;

namespace MailChecker.Core.Presets;

/// <summary>
/// Пресет IMAP-провайдера с готовыми параметрами сервера, ссылкой веб-почты и подсказкой по паролю приложения.
/// </summary>
public sealed record ProviderPreset(
    string Id,
    string Name,
    string ImapHost,
    int ImapPort,
    ImapSecurityMode SecurityMode,
    string DefaultWebmailUrl,
    string AccentColorHex,
    string AppPasswordHint,
    string MultiAccountUrlHint);

public static class ProviderPresets
{
    public const string GmailId = "gmail";
    public const string YandexId = "yandex";
    public const string MailRuId = "mailru";
    public const string RamblerId = "rambler";
    public const string CustomId = "custom";

    private static readonly IReadOnlyList<ProviderPreset> EnglishPresets =
    [
        new ProviderPreset(
            Id: GmailId,
            Name: "Gmail",
            ImapHost: "imap.gmail.com",
            ImapPort: 993,
            SecurityMode: ImapSecurityMode.SslOnConnect,
            DefaultWebmailUrl: "https://mail.google.com/mail/u/0/",
            AccentColorHex: "#D93025",
            AppPasswordHint: "Enable 2-Step Verification in your Google Account and create an App Password (16 characters, no spaces).",
            MultiAccountUrlHint: "Click \"From login\" to insert the mailbox email into the Gmail URL."),

        new ProviderPreset(
            Id: YandexId,
            Name: "Yandex",
            ImapHost: "imap.yandex.ru",
            ImapPort: 993,
            SecurityMode: ImapSecurityMode.SslOnConnect,
            DefaultWebmailUrl: "https://mail.yandex.ru/",
            AccentColorHex: "#FC3F1D",
            AppPasswordHint: "In Yandex ID → Security → App passwords, create a password for Mail. Enable IMAP access from imap.yandex.ru in mail settings.",
            MultiAccountUrlHint: "For each mailbox, enter your Yandex UID or copy the inbox URL with the uid parameter from your browser."),

        new ProviderPreset(
            Id: MailRuId,
            Name: "Mail.ru",
            ImapHost: "imap.mail.ru",
            ImapPort: 993,
            SecurityMode: ImapSecurityMode.SslOnConnect,
            DefaultWebmailUrl: "https://e.mail.ru/inbox/",
            AccentColorHex: "#005FF9",
            AppPasswordHint: "In Mail ID → Security → Passwords for external apps, create a separate password with IMAP mail access.",
            MultiAccountUrlHint: "Opens https://e.mail.ru/inbox/ by default; you can use \"From login\" or set any custom URL."),

        new ProviderPreset(
            Id: RamblerId,
            Name: "Rambler",
            ImapHost: "imap.rambler.ru",
            ImapPort: 993,
            SecurityMode: ImapSecurityMode.SslOnConnect,
            DefaultWebmailUrl: "https://mail.rambler.ru/folder/INBOX",
            AccentColorHex: "#315EFB",
            AppPasswordHint: "Enable IMAP access for mail clients in Rambler Mail settings and create an app password if required.",
            MultiAccountUrlHint: "You can specify a URL for a specific folder or webmail view."),

        new ProviderPreset(
            Id: CustomId,
            Name: "Other IMAP",
            ImapHost: string.Empty,
            ImapPort: 993,
            SecurityMode: ImapSecurityMode.SslOnConnect,
            DefaultWebmailUrl: string.Empty,
            AccentColorHex: "#4B5563",
            AppPasswordHint: "Specify the server, port (usually 993 for TLS or 143 for STARTTLS), username, and app password. No OAuth required.",
            MultiAccountUrlHint: "Specify a webmail URL (https://...) if you want to open the mailbox from the tray.")
    ];

    private static readonly IReadOnlyList<ProviderPreset> RussianPresets =
    [
        new ProviderPreset(
            Id: GmailId,
            Name: "Gmail",
            ImapHost: "imap.gmail.com",
            ImapPort: 993,
            SecurityMode: ImapSecurityMode.SslOnConnect,
            DefaultWebmailUrl: "https://mail.google.com/mail/u/0/",
            AccentColorHex: "#D93025",
            AppPasswordHint: "Включите 2FA в Google Аккаунте и создайте пароль приложения (16 символов без пробелов).",
            MultiAccountUrlHint: "Кнопка «По логину» подставит адрес ящика в ссылку Gmail."),

        new ProviderPreset(
            Id: YandexId,
            Name: "Яндекс",
            ImapHost: "imap.yandex.ru",
            ImapPort: 993,
            SecurityMode: ImapSecurityMode.SslOnConnect,
            DefaultWebmailUrl: "https://mail.yandex.ru/",
            AccentColorHex: "#FC3F1D",
            AppPasswordHint: "В Яндекс ID → Безопасность → Пароли приложений создайте пароль для «Почта». В настройках почты разрешите доступ с сервера imap.yandex.ru.",
            MultiAccountUrlHint: "Для каждого ящика скопируйте свою ссылку на входящие с параметром uid из браузера."),

        new ProviderPreset(
            Id: MailRuId,
            Name: "Mail.ru",
            ImapHost: "imap.mail.ru",
            ImapPort: 993,
            SecurityMode: ImapSecurityMode.SslOnConnect,
            DefaultWebmailUrl: "https://e.mail.ru/inbox/",
            AccentColorHex: "#005FF9",
            AppPasswordHint: "В Mail ID → Безопасность → Пароли для внешних приложений создайте отдельный пароль с доступом к почте по IMAP.",
            MultiAccountUrlHint: "По умолчанию открывается https://e.mail.ru/inbox/; можно заменить на любую свою ссылку."),

        new ProviderPreset(
            Id: RamblerId,
            Name: "Рамблер",
            ImapHost: "imap.rambler.ru",
            ImapPort: 993,
            SecurityMode: ImapSecurityMode.SslOnConnect,
            DefaultWebmailUrl: "https://mail.rambler.ru/folder/INBOX",
            AccentColorHex: "#315EFB",
            AppPasswordHint: "В настройках Рамблер/почты включите доступ почтовых программ по IMAP и при необходимости создайте пароль приложения.",
            MultiAccountUrlHint: "Можно указать ссылку на нужную папку или почтовый интерфейс."),

        new ProviderPreset(
            Id: CustomId,
            Name: "Другой IMAP",
            ImapHost: string.Empty,
            ImapPort: 993,
            SecurityMode: ImapSecurityMode.SslOnConnect,
            DefaultWebmailUrl: string.Empty,
            AccentColorHex: "#4B5563",
            AppPasswordHint: "Укажите сервер, порт (обычно 993 для TLS или 143 для STARTTLS), логин и пароль приложения. OAuth не требуется.",
            MultiAccountUrlHint: "Укажите ссылку на веб-интерфейс почты (https://...), если хотите открывать ящик из трея.")
    ];

    public static IReadOnlyList<ProviderPreset> All => GetAll();

    public static IReadOnlyList<ProviderPreset> GetAll(string? language = null) =>
        AppStrings.IsRussian(language) ? RussianPresets : EnglishPresets;

    public static ProviderPreset GetById(string? presetId, string? language = null)
    {
        var list = GetAll(language);
        if (string.IsNullOrWhiteSpace(presetId))
        {
            return list[^1];
        }

        foreach (var preset in list)
        {
            if (string.Equals(preset.Id, presetId, StringComparison.OrdinalIgnoreCase))
            {
                return preset;
            }
        }

        return list[^1];
    }

    /// <summary>
    /// Формирует индивидуальную ссылку Gmail для конкретного аккаунта (?authuser=...).
    /// </summary>
    public static string BuildGmailAuthUserUrl(string email)
    {
        var trimmed = (email ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return "https://mail.google.com/mail/u/0/";
        }

        return $"https://mail.google.com/mail/?authuser={Uri.EscapeDataString(trimmed)}";
    }
}
