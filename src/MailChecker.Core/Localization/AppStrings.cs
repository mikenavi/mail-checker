using MailChecker.Core.Models;
using MailChecker.Core.Services;

namespace MailChecker.Core.Localization;

/// <summary>
/// Supported UI languages with English as the default.
/// </summary>
public static class AppLanguages
{
    public const string English = "en";
    public const string Russian = "ru";
    public const string Default = English;

    public static string Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return Default;
        }

        var trimmed = language.Trim();
        if (trimmed.Equals(Russian, StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("ru-", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("ru_", StringComparison.OrdinalIgnoreCase))
        {
            return Russian;
        }

        return Default;
    }
}

/// <summary>
/// Semantic IMAP check error codes so active errors re-localize immediately when the user switches language.
/// </summary>
public enum ImapErrorCode
{
    MissingAppPassword = 1,
    PasswordMissingInStore = 2,
    AuthFailed = 3,
    TlsError = 4,
    SslHandshakeFailed = 5,
    CommandRejected = 6,
    ProtocolDisconnected = 7,
    ServerUnreachable = 8,
    NetworkError = 9,
    FolderNotFound = 10,
    FolderUnreadUnavailable = 11,
    ConnectionInterrupted = 12,
    IdleInterrupted = 13,
    TemporaryCheckError = 14,
    DefaultCheckError = 15
}

public enum MailboxEventReasonCode
{
    None = 0,
    ImapError = 1,
    Custom = 2,
    IdleCommandRejected = 3,
    IdleRepeatedDrops = 4,
    ConnectionRestored = 5
}

public enum MailboxEventOutcomeCode
{
    ReopeningIdle = 1,
    RetryingInBackground = 2,
    FallbackToPolling = 3,
    ErrorShownRetrying = 4,
    AuthRequired = 5,
    MonitoringIdle = 6,
    MonitoringPolling = 7
}

/// <summary>
/// Centralized EN/RU localization strings for MailChecker.Core and MailChecker.App.
/// </summary>
public static class AppStrings
{
    private static volatile string _currentLanguage = AppLanguages.Default;

    public static string CurrentLanguage
    {
        get => _currentLanguage;
        set => _currentLanguage = AppLanguages.Normalize(value);
    }

    public static string ResolveLanguage(string? language) =>
        language is null ? _currentLanguage : AppLanguages.Normalize(language);

    public static bool IsRussian(string? language = null) =>
        string.Equals(ResolveLanguage(language), AppLanguages.Russian, StringComparison.OrdinalIgnoreCase);

    private static string Pick(string? language, string en, string ru) =>
        IsRussian(language) ? ru : en;

    // General / App
    public static string AppName(string? language = null) =>
        Pick(language, "Mail Checker", "Mail Checker");

    public static string UntitledMailbox(string? language = null) =>
        Pick(language, "Untitled", "Без названия");

    public static string LanguageNativeName(string language) =>
        string.Equals(AppLanguages.Normalize(language), AppLanguages.Russian, StringComparison.OrdinalIgnoreCase)
            ? "Русский"
            : "English";

    // Mailbox validation
    public static string ValidationDisplayNameRequired(string? language = null) =>
        Pick(language,
            "Enter a mailbox name (e.g., \"Work Gmail\").",
            "Укажите название ящика (например, «Gmail рабочий»).");

    public static string ValidationImapHostRequired(string? language = null) =>
        Pick(language,
            "Enter the IMAP server address (e.g., imap.gmail.com).",
            "Укажите адрес IMAP-сервера (например, imap.gmail.com).");

    public static string ValidationImapHostNoSpaces(string? language = null) =>
        Pick(language,
            "The IMAP server address must not contain spaces.",
            "Адрес IMAP-сервера не должен содержать пробелы.");

    public static string ValidationImapPortRange(string? language = null) =>
        Pick(language,
            "The IMAP port must be between 1 and 65535 (typically 993).",
            "Порт IMAP должен быть в диапазоне от 1 до 65535 (обычно 993).");

    public static string ValidationUsernameRequired(string? language = null) =>
        Pick(language,
            "Enter the mailbox username or email address.",
            "Укажите логин или email почтового ящика.");

    public static string ValidationPasswordRequired(string? language = null) =>
        OperatingSystem.IsMacOS()
            ? Pick(language,
                "Enter an app password (it will be stored in macOS Keychain).",
                "Введите пароль приложения (он будет сохранён в Связке ключей macOS).")
            : OperatingSystem.IsLinux()
                ? Pick(language,
                    "Enter an app password (it will be stored in the system keyring via Secret Service).",
                    "Введите пароль приложения (он будет сохранён в системной связке ключей через Secret Service).")
                : Pick(language,
                    "Enter an app password (it will be stored in Windows Credential Manager).",
                    "Введите пароль приложения (он будет сохранён в Диспетчере учётных данных Windows).");

    public static string ValidationInvalidWebmailUrl(string? language = null) =>
        Pick(language,
            "Invalid webmail URL.",
            "Некорректная ссылка веб-почты.");

    // WebUrlValidator
    public static string UrlNotSpecified(string? language = null) =>
        Pick(language,
            "Webmail URL is not specified.",
            "Ссылка веб-почты не указана.");

    public static string UrlMustBeAbsolute(string? language = null) =>
        Pick(language,
            "Enter a full URL starting with https:// or http://.",
            "Введите полную ссылку, начинающуюся с https:// или http://.");

    public static string UrlOnlyHttpHttps(string? language = null) =>
        Pick(language,
            "Only http:// and https:// web URLs are allowed.",
            "Разрешены только веб-ссылки http:// и https://.");

    public static string UrlMissingHost(string? language = null) =>
        Pick(language,
            "The webmail URL is missing a host name.",
            "В ссылке веб-почты отсутствует адрес сайта.");

    // IMAP errors & connection test
    public static string FormatImapError(ImapErrorCode code, string? argument = null, string? language = null)
    {
        var folder = string.IsNullOrWhiteSpace(argument) ? "INBOX" : argument;
        return code switch
        {
            ImapErrorCode.MissingAppPassword => OperatingSystem.IsMacOS()
                ? Pick(language,
                    "App password is not set in macOS Keychain.",
                    "Не задан пароль приложения в Связке ключей macOS.")
                : OperatingSystem.IsLinux()
                    ? Pick(language,
                        "App password is not set in the system keyring (Secret Service).",
                        "Не задан пароль приложения в системной связке ключей (Secret Service).")
                    : Pick(language,
                        "App password is not set in Windows Credential Manager.",
                        "Не задан пароль приложения в Диспетчере учётных данных Windows."),
            ImapErrorCode.PasswordMissingInStore => OperatingSystem.IsMacOS()
                ? Pick(language,
                    "App password was not found in macOS Keychain. Open mailbox settings and save the password.",
                    "Пароль приложения не найден в Связке ключей macOS. Откройте настройки ящика и сохраните пароль.")
                : OperatingSystem.IsLinux()
                    ? Pick(language,
                        "App password was not found in the system keyring (Secret Service). Open mailbox settings and save the password.",
                        "Пароль приложения не найден в системной связке ключей (Secret Service). Откройте настройки ящика и сохраните пароль.")
                    : Pick(language,
                        "App password was not found in Windows Credential Manager. Open mailbox settings and save the password.",
                        "Пароль приложения не найден в Диспетчере учётных данных Windows. Откройте настройки ящика и сохраните пароль."),
            ImapErrorCode.AuthFailed => Pick(language,
                "Sign-in failed: check your username, app password, and that IMAP access is enabled.",
                "Ошибка входа: проверьте логин, пароль приложения и включён ли доступ по IMAP."),
            ImapErrorCode.TlsError => Pick(language,
                "TLS/SSL error while connecting to the IMAP server. Check the port and encryption mode.",
                "Ошибка TLS/SSL при подключении к IMAP-серверу. Проверьте порт и режим шифрования."),
            ImapErrorCode.SslHandshakeFailed => Pick(language,
                "Failed to establish a secure TLS connection to the server.",
                "Не удалось установить защищённое TLS-соединение с сервером."),
            ImapErrorCode.CommandRejected => Pick(language,
                "The IMAP server rejected the command. Check your IMAP access settings.",
                "IMAP-сервер отклонил команду. Проверьте настройки доступа по IMAP."),
            ImapErrorCode.ProtocolDisconnected => Pick(language,
                "IMAP protocol error. Reconnecting automatically.",
                "Разрыв протокола IMAP. Будет выполнено переподключение."),
            ImapErrorCode.ServerUnreachable => Pick(language,
                "IMAP server is unreachable. Check your internet connection and server address.",
                "Сервер IMAP недоступен. Проверьте интернет-соединение и адрес сервера."),
            ImapErrorCode.NetworkError => Pick(language,
                "Network error while communicating with the IMAP server.",
                "Сетевая ошибка при обмене с IMAP-сервером."),
            ImapErrorCode.FolderNotFound => Pick(language,
                $"Folder \"{folder}\" was not found on the server.",
                $"Папка «{folder}» не найдена на сервере."),
            ImapErrorCode.FolderUnreadUnavailable => Pick(language,
                $"The server did not return the unread count for folder \"{folder}\".",
                $"Сервер не вернул число непрочитанных для папки «{folder}»."),
            ImapErrorCode.ConnectionInterrupted => Pick(language,
                "Connection to the IMAP server was interrupted.",
                "Соединение с IMAP-сервером прервано."),
            ImapErrorCode.IdleInterrupted => Pick(language,
                "IMAP IDLE connection was interrupted. Reconnecting…",
                "Соединение IMAP IDLE прервано, выполняется переподключение."),
            ImapErrorCode.TemporaryCheckError => Pick(language,
                "Temporary error while checking the mailbox. Will retry automatically.",
                "Временная ошибка при проверке ящика. Выполнится повторная попытка."),
            _ => Pick(language,
                "Failed to check mailbox.",
                "Не удалось проверить ящик.")
        };
    }

    public static string ConnectionTestPasswordRequired(string? language = null) =>
        Pick(language,
            "Enter an app password to test the connection.",
            "Введите пароль приложения для проверки подключения.");

    public static string ConnectionTestSuccess(int unreadCount, bool supportsIdle, string? language = null)
    {
        if (IsRussian(language))
        {
            var modeText = supportsIdle ? "IDLE поддерживается" : "режим опроса";
            return $"Подключение успешно · Непрочитанных: {unreadCount} · {modeText}";
        }

        var enMode = supportsIdle ? "IDLE supported" : "polling mode";
        return $"Connection successful · Unread: {unreadCount} · {enMode}";
    }

    public static string ConnectionTestCancelled(string? language = null) =>
        Pick(language,
            "Connection test was canceled.",
            "Проверка подключения отменена.");

    public static string ConnectionTestUnexpectedError(string? language = null) =>
        Pick(language,
            "Failed to connect to the server. Check your settings.",
            "Не удалось подключиться к серверу. Проверьте настройки.");

    // Tray & notifications
    public static string TrayStarting(string? language = null) =>
        Pick(language,
            "Mail Checker: starting…",
            "Mail Checker: запуск…");

    public static string TrayTooltipNoMailboxes(string? language = null) =>
        Pick(language,
            "Mail Checker: no mailboxes added",
            "Mail Checker: ящики не добавлены");

    public static string TrayTooltipPrefix(string? language = null) =>
        Pick(language, "Mail: ", "Почта: ");

    public static string TrayTooltipNoNewMail(string? language = null) =>
        Pick(language, "no new mail", "нет новых писем");

    public static string TrayTooltipUnreadCount(int count, string? language = null)
    {
        if (IsRussian(language))
        {
            return $"{count} {UnreadNotificationEngine.Pluralize(count, "непрочитанное", "непрочитанных", "непрочитанных")}";
        }

        return $"{count} unread";
    }

    public static string TrayTooltipErrorCount(int count, string? language = null)
    {
        if (IsRussian(language))
        {
            return $"{count} {UnreadNotificationEngine.Pluralize(count, "ошибка", "ошибки", "ошибок")}";
        }

        return count == 1 ? "1 error" : $"{count} errors";
    }

    public static string NotificationBody(int delta, int currentCount, bool hasWebmailUrl, string? language = null)
    {
        string body;
        if (IsRussian(language))
        {
            var addedWord = UnreadNotificationEngine.Pluralize(delta, "новое письмо", "новых письма", "новых писем");
            body = $"+{delta} {addedWord} (всего непрочитанных: {currentCount})";
            if (hasWebmailUrl)
            {
                body += "\nНажмите, чтобы открыть ящик";
            }

            return body;
        }

        var enWord = delta == 1 ? "new email" : "new emails";
        body = $"+{delta} {enWord} (total unread: {currentCount})";
        if (hasWebmailUrl)
        {
            body += "\nClick to open mailbox";
        }

        return body;
    }

    public static string TrayAddFirstMailbox(string? language = null) =>
        Pick(language,
            "Add first mailbox…",
            "Добавить первый почтовый ящик…");

    public static string TrayMutedSuffix(string? language = null) =>
        Pick(language, " (muted)", " (тихо)");

    public static string TrayCountOff(string? language = null) =>
        Pick(language, "off", "выкл");

    public static string TrayCountError(string? language = null) =>
        Pick(language, "error", "ошибка");

    public static string TrayModePolling(string? language = null) =>
        Pick(language, "Polling", "Опрос");

    public static string TrayMailboxTooltipDisabled(string username, string? language = null) =>
        Pick(language,
            $"{username} — checking disabled",
            $"{username} — проверка отключена");

    public static string TrayMailboxTooltipReady(string username, bool usingIdle, bool hasWebmailUrl, string? language = null)
    {
        var mode = usingIdle ? "IMAP IDLE" : TrayModePolling(language);
        if (!hasWebmailUrl)
        {
            return $"{username} ({mode})";
        }

        return Pick(language,
            $"{username} ({mode}) · click to open webmail",
            $"{username} ({mode}) · нажмите, чтобы открыть веб-почту");
    }

    public static string TrayOpenMailboxUrlMissing(string? language = null) =>
        Pick(language,
            "Specify a webmail URL in mailbox settings.",
            "Укажите ссылку в настройках ящика.");

    public static string TrayMenuCheckNow(string? language = null) =>
        Pick(language, "Check now", "Проверить сейчас");

    public static string TrayMenuManageMailboxes(string? language = null) =>
        Pick(language, "Manage mailboxes…", "Настройка ящиков…");

    public static string TrayMenuSoundAndNotifications(string? language = null) =>
        Pick(language, "Sound & notifications", "Звук и уведомления");

    public static string TrayMenuPauseAlerts(string? language = null) =>
        Pick(language, "Pause alerts", "Пауза уведомлений");

    public static string TrayMenuPauseOneHour(string? language = null) =>
        Pick(language, "For 1 hour", "На 1 час");

    public static string TrayMenuPauseUntilMorning(
        string? language = null,
        SystemTimeFormatInfo? timeFormat = null)
    {
        var morning = SystemTimeFormat.FormatMorningTime(timeFormat);
        return Pick(language, $"Until {morning}", $"До {morning}");
    }

    public static string TrayMenuResumeAlerts(string formattedUntil, string? language = null) =>
        Pick(language,
            $"Resume alerts (until {formattedUntil})",
            $"Возобновить уведомления (до {formattedUntil})");

    public static string TrayTooltipPausedUntil(string formattedUntil, string? language = null) =>
        Pick(language,
            $"paused until {formattedUntil}",
            $"пауза до {formattedUntil}");

    public static string PauseTomorrowTime(string timeHhMm, string? language = null) =>
        Pick(language,
            $"tomorrow {timeHhMm}",
            $"завтра {timeHhMm}");

    // Mailbox event history (reasons and outcomes)
    public static string FormatMailboxEventReason(
        MailboxEventReasonCode reasonCode,
        ImapErrorCode? errorCode,
        string? errorArgument,
        string? customReason,
        string? language = null)
    {
        return reasonCode switch
        {
            MailboxEventReasonCode.ImapError when errorCode.HasValue =>
                FormatImapError(errorCode.Value, errorArgument, language),
            MailboxEventReasonCode.Custom when !string.IsNullOrWhiteSpace(customReason) =>
                customReason,
            MailboxEventReasonCode.IdleCommandRejected => Pick(language,
                "IMAP server rejected IDLE for this folder.",
                "IMAP-сервер отклонил команду IDLE для этой папки."),
            MailboxEventReasonCode.IdleRepeatedDrops => Pick(language,
                "IMAP IDLE dropped repeatedly right after connecting.",
                "Соединение IMAP IDLE несколько раз прервалось сразу после подключения."),
            MailboxEventReasonCode.ConnectionRestored => Pick(language,
                "Mailbox check succeeded after an earlier interruption.",
                "Проверка ящика снова прошла успешно после сбоя."),
            _ => FormatImapError(ImapErrorCode.DefaultCheckError, errorArgument, language)
        };
    }

    public static string FormatMailboxEventOutcome(MailboxEventOutcomeCode outcomeCode, string? language = null) =>
        outcomeCode switch
        {
            MailboxEventOutcomeCode.ReopeningIdle => Pick(language,
                "Reopening IMAP IDLE connection automatically.",
                "Автоматическое переподключение IMAP IDLE."),
            MailboxEventOutcomeCode.RetryingInBackground => Pick(language,
                "Previous unread count kept; retrying in background.",
                "Прежний счётчик сохранён; повторная попытка в фоне."),
            MailboxEventOutcomeCode.FallbackToPolling => Pick(language,
                "Switched to periodic polling until the next IDLE check.",
                "Переключено на периодический опрос до следующей проверки IDLE."),
            MailboxEventOutcomeCode.ErrorShownRetrying => Pick(language,
                "Error shown; retrying automatically with backoff.",
                "Показана ошибка; автоматические повторы продолжаются."),
            MailboxEventOutcomeCode.AuthRequired => Pick(language,
                "Sign-in required; verify app password and IMAP access.",
                "Требуется вход; проверьте пароль приложения и доступ по IMAP."),
            MailboxEventOutcomeCode.MonitoringIdle => Pick(language,
                "Recovered; listening via IMAP IDLE.",
                "Восстановлено; отслеживание через IMAP IDLE."),
            MailboxEventOutcomeCode.MonitoringPolling => Pick(language,
                "Recovered; checking by periodic polling.",
                "Восстановлено; периодическая проверка активна."),
            _ => string.Empty
        };

    // Update checker & trusted release links
    public static string UpdateStatusUpToDate(string currentVersion, string? language = null) =>
        Pick(language,
            $"You are on the latest stable version (v{currentVersion}).",
            $"Установлена последняя стабильная версия (v{currentVersion}).");

    public static string UpdateStatusAvailable(string latestVersion, string? language = null) =>
        Pick(language,
            $"Version v{latestVersion} is available on GitHub Releases.",
            $"На GitHub Releases доступна версия v{latestVersion}.");

    public static string UpdateErrorNoStableRelease(string? language = null) =>
        Pick(language,
            "No stable release was found on GitHub.",
            "Стабильные релизы на GitHub не найдены.");

    public static string UpdateErrorRateLimited(string? language = null) =>
        Pick(language,
            "GitHub API rate limit reached. Try again later.",
            "Превышен лимит запросов GitHub API. Попробуйте позже.");

    public static string UpdateErrorTimeout(string? language = null) =>
        Pick(language,
            "Update check timed out. Check your connection and try again.",
            "Превышено время ожидания проверки обновлений. Проверьте сеть и повторите попытку.");

    public static string UpdateErrorNetwork(string? language = null) =>
        Pick(language,
            "Could not reach GitHub Releases. Check your internet connection.",
            "Не удалось связаться с GitHub Releases. Проверьте интернет-соединение.");

    public static string UpdateErrorInvalidResponse(string? language = null) =>
        Pick(language,
            "Received an unexpected or untrusted response from GitHub Releases.",
            "Получен некорректный или недоверенный ответ от GitHub Releases.");

    public static string UntrustedReleaseUrl(string? language = null) =>
        Pick(language,
            "Only official mikenavi/mail-checker GitHub Releases links are allowed.",
            "Разрешены только официальные ссылки GitHub Releases mikenavi/mail-checker.");

    // Test notification
    public static string TestNotificationTitle(string? language = null) =>
        AppName(language);

    public static string TestNotificationBody(string? language = null) =>
        Pick(language,
            "Test notification: system notifications and sound are working.",
            "Тестовое уведомление: системные уведомления и звук работают.");

    public static string TestNotificationUnavailable(string? language = null) =>
        Pick(language,
            "System notifications are unavailable in this host.",
            "Системные уведомления недоступны в этом режиме.");

    public static string TestNotificationDbusUnavailable(string? language = null) =>
        Pick(language,
            "Desktop notifications are unavailable (session D-Bus is not connected).",
            "Системные уведомления недоступны (нет подключения к D-Bus сессии).");

    public static string BridgeInvalidPausePreset(string? language = null) =>
        Pick(language,
            "Invalid notification pause option.",
            "Некорректный параметр паузы уведомлений.");

    public static string TrayMenuLaunchOnStartup(string? language = null) =>
        OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()
            ? Pick(language, "Launch on login", "Автозапуск при входе")
            : Pick(language, "Launch on Windows startup", "Автозапуск с Windows");

    public static string TrayReconnecting(string? language = null) =>
        Pick(language, "Reconnecting…", "Переподключение…");

    public static string TrayMenuTheme(string? language = null) =>
        Pick(language, "Theme", "Тема");

    public static string SkinName(AppSkin skin, string? language = null) => skin switch
    {
        AppSkin.White => Pick(language, "White", "Белая"),
        AppSkin.Dark => Pick(language, "Dark", "Тёмная"),
        _ => Pick(language, "Black", "Чёрная")
    };

    public static string TrayMenuMailboxes(string? language = null) =>
        Pick(language, "Mailboxes", "Ящики");

    public static string NotificationOpenAction(string? language = null) =>
        Pick(language, "Open mailbox", "Открыть ящик");

    public static string TrayMenuLanguage(string? language = null) =>
        Pick(language, "Language", "Язык");

    public static string TrayMenuExit(string? language = null) =>
        OperatingSystem.IsMacOS()
            ? Pick(language, "Quit Mail Checker", "Завершить Mail Checker")
            : Pick(language, "Exit", "Выход");

    public static string TraySettingsNotSavedTitle(string? language = null) =>
        Pick(language, "Settings not saved", "Настройки не сохранены");

    // Platform services & credentials
    public static string RegistryAutoStartOpenFailed(string? language = null) =>
        Pick(language,
            "Failed to open the Windows startup registry key.",
            "Не удалось открыть ветку автозапуска реестра Windows.");

    public static string ExecutablePathNotFound(string? language = null) =>
        Pick(language,
            "Failed to determine the executable file path.",
            "Не удалось определить путь к исполняемому файлу.");

    public static string BrowserOpenFailed(string details, string? language = null) =>
        Pick(language,
            $"Failed to open browser: {details}",
            $"Не удалось открыть браузер: {details}");

    public static string CredentialPasswordEmpty(string? language = null) =>
        Pick(language,
            "Password cannot be empty.",
            "Пароль не может быть пустым.");

    public static string CredentialPasswordTooLarge(string? language = null) =>
        Pick(language,
            "Password exceeds the maximum size for Windows Credential Manager.",
            "Пароль превышает максимальный размер хранилища Диспетчера учётных данных Windows.");

    public static string CredentialComment(string? language = null) =>
        Pick(language,
            "Mail Checker (IMAP app password)",
            "Mail Checker (пароль приложения IMAP)");

    public static string CredentialSaveFailed(int errorCode, string? language = null) =>
        Pick(language,
            $"Failed to save password in Windows Credential Manager (code {errorCode}).",
            $"Не удалось сохранить пароль в Диспетчере учётных данных Windows (код {errorCode}).");

    public static string CredentialReadFailed(int errorCode, string? language = null) =>
        Pick(language,
            $"Failed to read password from Windows Credential Manager (code {errorCode}).",
            $"Не удалось прочитать пароль из Диспетчера учётных данных Windows (код {errorCode}).");

    public static string CredentialDeleteFailed(int errorCode, string? language = null) =>
        Pick(language,
            $"Failed to delete password from Windows Credential Manager (code {errorCode}).",
            $"Не удалось удалить пароль из Диспетчера учётных данных Windows (код {errorCode}).");

    public static string SecretServiceUnavailable(string? language = null) =>
        Pick(language,
            "System keyring (Secret Service / libsecret) is unavailable. Unlock or start your keyring service (such as GNOME Keyring or KWallet) and try again. Plaintext password storage is disabled.",
            "Системная связка ключей (Secret Service / libsecret) недоступна. Разблокируйте или запустите службу связки ключей (например, GNOME Keyring или KWallet) и повторите попытку. Хранение паролей в открытом виде отключено.");

    public static string SecretServiceLibraryMissing(string? language = null) =>
        Pick(language,
            "System keyring library (libsecret-1.so.0) is not installed. Install the libsecret package for your distribution (for example, libsecret-1-0 on Debian/Ubuntu/openSUSE or libsecret on Fedora/Arch) and restart Mail Checker. Plaintext password storage is disabled.",
            "Библиотека системной связки ключей (libsecret-1.so.0) не установлена. Установите пакет libsecret для вашего дистрибутива (например, libsecret-1-0 в Debian/Ubuntu/openSUSE или libsecret в Fedora/Arch) и перезапустите Mail Checker. Хранение паролей в открытом виде отключено.");

    public static string SecretServiceSaveFailed(string? details = null, string? language = null) =>
        string.IsNullOrWhiteSpace(details)
            ? Pick(language,
                "Failed to save password in the system keyring (Secret Service). Check that your keyring is unlocked.",
                "Не удалось сохранить пароль в системной связке ключей (Secret Service). Проверьте, что связка ключей разблокирована.")
            : Pick(language,
                $"Failed to save password in the system keyring (Secret Service): {details}",
                $"Не удалось сохранить пароль в системной связке ключей (Secret Service): {details}");

    public static string SecretServiceReadFailed(string? details = null, string? language = null) =>
        string.IsNullOrWhiteSpace(details)
            ? Pick(language,
                "Failed to read password from the system keyring (Secret Service). Check that your keyring is unlocked.",
                "Не удалось прочитать пароль из системной связки ключей (Secret Service). Проверьте, что связка ключей разблокирована.")
            : Pick(language,
                $"Failed to read password from the system keyring (Secret Service): {details}",
                $"Не удалось прочитать пароль из системной связки ключей (Secret Service): {details}");

    public static string SecretServiceDeleteFailed(string? details = null, string? language = null) =>
        string.IsNullOrWhiteSpace(details)
            ? Pick(language,
                "Failed to delete password from the system keyring (Secret Service).",
                "Не удалось удалить пароль из системной связки ключей (Secret Service).")
            : Pick(language,
                $"Failed to delete password from the system keyring (Secret Service): {details}",
                $"Не удалось удалить пароль из системной связки ключей (Secret Service): {details}");

    public static string LinuxAutoStartFailed(string? details = null, string? language = null) =>
        string.IsNullOrWhiteSpace(details)
            ? Pick(language,
                "Failed to update the Linux user autostart entry.",
                "Не удалось обновить запись пользовательского автозапуска Linux.")
            : Pick(language,
                $"Failed to update the Linux user autostart entry: {details}",
                $"Не удалось обновить запись пользовательского автозапуска Linux: {details}");

    public static string MailboxIdEmpty(string? language = null) =>
        Pick(language,
            "Mailbox ID cannot be empty.",
            "Идентификатор ящика не может быть пустым.");

    // WebViewBridge IPC
    public static string BridgeUnsupportedCommand(string? language = null) =>
        Pick(language, "Unsupported command.", "Неподдерживаемая команда.");

    public static string BackupTitle(bool export, string language) => export
        ? Pick(language, "Export settings", "Экспорт настроек")
        : Pick(language, "Import settings", "Импорт настроек");

    public static string BackupFailed(bool export, string language) => export
        ? Pick(language, "Could not save the backup. Choose another JSON file.", "Не удалось сохранить копию. Выберите другой файл JSON.")
        : Pick(language, "Open a valid Mail Checker backup and try again.", "Выберите корректную копию настроек Mail Checker и повторите импорт.");

    public static string BridgeSaveSettingsFailed(string? language = null) =>
        OperatingSystem.IsMacOS()
            ? Pick(language,
                "Failed to save settings. Check access to the settings file in Application Support and macOS Keychain.",
                "Не удалось сохранить настройки. Проверьте доступ к файлу настроек в Application Support и Связке ключей macOS.")
            : OperatingSystem.IsLinux()
                ? Pick(language,
                    "Failed to save settings. Check access to the XDG settings file and system keyring (Secret Service).",
                    "Не удалось сохранить настройки. Проверьте доступ к файлу настроек XDG и системной связке ключей (Secret Service).")
                : Pick(language,
                    "Failed to save settings. Check access to the settings file and Windows storage.",
                    "Не удалось сохранить настройки. Проверьте доступ к файлу настроек и хранилищу Windows.");

    public static string BridgeInternalError(string? language = null) =>
        Pick(language,
            "Internal error while processing the request.",
            "Внутренняя ошибка обработки запроса.");

    public static string BridgeInvalidMailboxParams(string? language = null) =>
        Pick(language,
            "Invalid mailbox settings.",
            "Некорректные параметры ящика.");

    public static string BridgeEditMailboxIdRequired(string? language = null) =>
        Pick(language,
            "Mailbox ID is required when editing.",
            "Не указан идентификатор редактируемого ящика.");

    public static string BridgeEditMailboxNotFound(string? language = null) =>
        Pick(language,
            "The mailbox being edited was not found.",
            "Редактируемый ящик не найден.");

    public static string BridgeMailboxSaved(string? language = null) =>
        Pick(language,
            "Mailbox saved. Background check started.",
            "Ящик сохранён. Проверка запущена в фоне.");

    public static string BridgeInvalidTestParams(string? language = null) =>
        Pick(language,
            "Invalid connection test parameters.",
            "Некорректные параметры проверки подключения.");

    public static string BridgeMailboxIdRequired(string? language = null) =>
        Pick(language,
            "Mailbox ID is not specified.",
            "Не указан идентификатор ящика.");

    public static string BridgeMailboxNotFound(string? language = null) =>
        Pick(language,
            "Mailbox not found.",
            "Ящик не найден.");

    public static string BridgeMailboxDeletedPasswordFailed(string? language = null) =>
        OperatingSystem.IsMacOS()
            ? Pick(language,
                "The mailbox was deleted, but its password could not be removed from macOS Keychain.",
                "Ящик удалён, но не удалось удалить его пароль из Связки ключей macOS.")
            : OperatingSystem.IsLinux()
                ? Pick(language,
                    "The mailbox was deleted, but its password could not be removed from the system keyring (Secret Service).",
                    "Ящик удалён, но не удалось удалить его пароль из системной связки ключей (Secret Service).")
                : Pick(language,
                    "The mailbox was deleted, but its password could not be removed from Windows Credential Manager.",
                    "Ящик удалён, но не удалось удалить его пароль из Диспетчера учётных данных Windows.");

    public static string BridgeOpenWebmailMissingUrl(string? language = null) =>
        Pick(language,
            "Webmail URL is not specified.",
            "Не указана ссылка веб-почты.");

    public static string BridgeOpenWebmailSpecifyUrl(string? language = null) =>
        Pick(language,
            "Specify a webmail URL (https://...).",
            "Укажите ссылку веб-почты (https://...).");

    public static string BridgeInvalidGlobalSettings(string? language = null) =>
        Pick(language,
            "Invalid general settings.",
            "Некорректные общие настройки.");

    // MainForm fallback screens
    public static string FallbackMissingDistTitle(string? language = null) =>
        Pick(language,
            "Application UI is not embedded in this build",
            "Интерфейс приложения не встроен в сборку");

    public static string FallbackMissingDistDescription(string? language = null) =>
        Pick(language,
            "The built frontend (src/MailChecker.Web/dist) is missing from MailChecker.exe resources. " +
            "Run \"npm run build\" in src/MailChecker.Web, then rebuild the project.\n\n" +
            "Background mail checking in the system tray is still running.",
            "В ресурсах MailChecker.exe отсутствует собранный фронтенд (src/MailChecker.Web/dist). " +
            "Соберите веб-интерфейс командой «npm run build» в src/MailChecker.Web, затем пересоберите проект.\n\n" +
            "Фоновая проверка почты в системном трее продолжает работать.");

    public static string FallbackRuntimeNotFoundTitle(string? language = null) =>
        Pick(language,
            "Microsoft Edge WebView2 Runtime required",
            "Требуется Microsoft Edge WebView2 Runtime");

    public static string FallbackRuntimeNotFoundDescription(string? language = null) =>
        Pick(language,
            "The mailbox settings window requires Microsoft Edge WebView2 Runtime (Evergreen), " +
            "which is usually preinstalled on Windows 10/11.\n\n" +
            "Install it from the official Microsoft website and click \"Retry\". " +
            "Background mail checking and the tray icon continue working.",
            "Для отображения окна настройки ящиков требуется компонент Microsoft Edge WebView2 Runtime (Evergreen), " +
            "который обычно встроен в Windows 10/11.\n\n" +
            "Установите его с официального сайта Microsoft и нажмите «Повторить». " +
            "Фоновая проверка почты и иконка в трее продолжают работать.");

    public static string FallbackInitFailedTitle(string? language = null) =>
        Pick(language,
            "Failed to load the interface window",
            "Не удалось загрузить окно интерфейса");

    public static string FallbackInitFailedDescription(string? language = null) =>
        Pick(language,
            "An error occurred while starting WebView2. Check that Microsoft Edge WebView2 Runtime is installed " +
            "and that the user profile folder in LocalAppData is accessible.\n\n" +
            "Background mail checking in the system tray is still running.",
            "Произошла ошибка запуска компонента WebView2. Проверьте наличие Microsoft Edge WebView2 Runtime " +
            "и права доступа к папке профиля пользователя в LocalAppData.\n\n" +
            "Фоновая проверка почты в системном трее продолжает работать.");

    public static string FallbackProcessExitedTitle(string? language = null) =>
        Pick(language,
            "WebView2 process exited unexpectedly",
            "Процесс WebView2 завершился неожиданно");

    public static string FallbackProcessExitedDescription(string? language = null) =>
        Pick(language,
            "Click \"Retry\" to reopen settings. Mail checking continues in the system tray.",
            "Нажмите «Повторить», чтобы открыть настройки. Проверка почты продолжается в трее.");

    public static string FallbackDownloadRuntimeButton(string? language = null) =>
        Pick(language,
            "Download WebView2 Runtime",
            "Скачать WebView2 Runtime");

    public static string FallbackRetryButton(string? language = null) =>
        Pick(language,
            "Retry",
            "Повторить");

    // Linux GTK fallback screens
    public static string LinuxFallbackWebKitMissingTitle(string? language = null) =>
        Pick(language,
            "WebKitGTK runtime library required",
            "Требуется библиотека WebKitGTK");

    public static string LinuxFallbackWebKitMissingDescription(string? language = null) =>
        Pick(language,
            "The mailbox settings window requires WebKit2GTK (libwebkit2gtk-4.1.so.0 or libwebkit2gtk-4.0.so.37). " +
            "Install the distribution package (for example libwebkit2gtk-4.1-0 on Debian/Ubuntu, webkit2gtk4.1 on Fedora, libwebkit2gtk-4_1-0 on openSUSE, or webkit2gtk-4.1 on Arch) and click \"Retry\".\n\n" +
            "Background mail checking and the system tray continue working.",
            "Для отображения окна настроек требуется библиотека WebKit2GTK (libwebkit2gtk-4.1.so.0 или libwebkit2gtk-4.0.so.37). " +
            "Установите пакет вашего дистрибутива (например, libwebkit2gtk-4.1-0 в Debian/Ubuntu, webkit2gtk4.1 в Fedora, libwebkit2gtk-4_1-0 в openSUSE или webkit2gtk-4.1 в Arch) и нажмите «Повторить».\n\n" +
            "Фоновая проверка почты и системный трей продолжают работать.");

    public static string LinuxStartupMissingLibsTitle(string? language = null) =>
        Pick(language,
            "Mail Checker cannot start: missing system libraries",
            "Не удалось запустить Mail Checker: отсутствуют системные библиотеки");

    public static string LinuxStartupMissingLibsBody(string missingList, string installHint, string? language = null) =>
        Pick(language,
            $"Mail Checker requires the following Linux desktop libraries that are not installed on this system:\n{missingList}\n\n" +
            $"Install the missing packages using your distribution's package manager:\n{installHint}\n\n" +
            "Alternatively, install the native .deb (Debian/Ubuntu) or .rpm (Fedora/openSUSE) package so system dependencies are resolved automatically.",
            $"Для запуска Mail Checker требуются следующие системные библиотеки Linux, которые не найдены в системе:\n{missingList}\n\n" +
            $"Установите недостающие пакеты через пакетный менеджер вашего дистрибутива:\n{installHint}\n\n" +
            "Также можно установить пакет .deb (Debian/Ubuntu) или .rpm (Fedora/openSUSE) — системные зависимости установятся автоматически.");

    public static string LinuxStartupNoDisplayTitle(string? language = null) =>
        Pick(language,
            "Mail Checker requires a graphical desktop session",
            "Для Mail Checker требуется графическая сессия");

    public static string LinuxStartupNoDisplayBody(string? language = null) =>
        Pick(language,
            "Mail Checker requires an active graphical desktop session (X11 or Wayland). Check DISPLAY / WAYLAND_DISPLAY and GTK 3 runtime libraries.",
            "Для запуска Mail Checker требуется активная графическая сессия (X11 или Wayland). Проверьте переменные DISPLAY / WAYLAND_DISPLAY и установленные библиотеки GTK 3.");

    public static string LinuxFallbackMissingDistDescription(string? language = null) =>
        Pick(language,
            "The built frontend (src/MailChecker.Web/dist) is missing from the application resources. " +
            "Run \"npm run build\" in src/MailChecker.Web (or scripts/linux-build.sh), then rebuild.\n\n" +
            "Background mail checking continues running.",
            "В ресурсах приложения отсутствует собранный фронтенд (src/MailChecker.Web/dist). " +
            "Соберите интерфейс командой «npm run build» в src/MailChecker.Web (или scripts/linux-build.sh), затем пересоберите проект.\n\n" +
            "Фоновая проверка почты продолжает работать.");

    public static string LinuxFallbackInitFailedDescription(string? language = null) =>
        Pick(language,
            "Failed to initialize the WebKitGTK view. Check your GTK 3 and WebKit2GTK runtime packages.\n\n" +
            "Background mail checking continues running.",
            "Не удалось инициализировать компонент WebKitGTK. Проверьте установленные библиотеки GTK 3 и WebKit2GTK.\n\n" +
            "Фоновая проверка почты продолжает работать.");

    public static string LinuxFallbackProcessExitedTitle(string? language = null) =>
        Pick(language,
            "WebKitGTK process exited unexpectedly",
            "Процесс WebKitGTK завершился неожиданно");

    public static string LinuxFallbackProcessExitedDescription(string? language = null) =>
        Pick(language,
            "Click \"Retry\" to reload settings. Background mail checking continues running.",
            "Нажмите «Повторить», чтобы перезагрузить настройки. Проверка почты продолжает работать в фоне.");

    public static string LinuxFallbackQuitButton(string? language = null) =>
        Pick(language,
            "Exit Mail Checker",
            "Выйти из приложения");

    // macOS platform & native menu / fallback strings
    public static string KeychainUnavailable(string? language = null) =>
        Pick(language,
            "macOS Keychain is unavailable. Unlock your login keychain and try again. Plaintext password storage is disabled.",
            "Связка ключей macOS недоступна. Разблокируйте связку ключей входа и повторите попытку. Хранение паролей в открытом виде отключено.");

    public static string KeychainSaveFailed(string? details = null, string? language = null) =>
        string.IsNullOrWhiteSpace(details)
            ? Pick(language,
                "Failed to save password in macOS Keychain. Check that your login keychain is unlocked.",
                "Не удалось сохранить пароль в Связке ключей macOS. Проверьте, что связка ключей входа разблокирована.")
            : Pick(language,
                $"Failed to save password in macOS Keychain: {details}",
                $"Не удалось сохранить пароль в Связке ключей macOS: {details}");

    public static string KeychainReadFailed(string? details = null, string? language = null) =>
        string.IsNullOrWhiteSpace(details)
            ? Pick(language,
                "Failed to read password from macOS Keychain. Check that your login keychain is unlocked and access is allowed.",
                "Не удалось прочитать пароль из Связки ключей macOS. Проверьте, что связка ключей входа разблокирована и доступ разрешён.")
            : Pick(language,
                $"Failed to read password from macOS Keychain: {details}",
                $"Не удалось прочитать пароль из Связки ключей macOS: {details}");

    public static string KeychainDeleteFailed(string? details = null, string? language = null) =>
        string.IsNullOrWhiteSpace(details)
            ? Pick(language,
                "Failed to delete password from macOS Keychain.",
                "Не удалось удалить пароль из Связки ключей macOS.")
            : Pick(language,
                $"Failed to delete password from macOS Keychain: {details}",
                $"Не удалось удалить пароль из Связки ключей macOS: {details}");

    public static string MacAutoStartFailed(string? details = null, string? language = null) =>
        string.IsNullOrWhiteSpace(details)
            ? Pick(language,
                "Failed to update the macOS LaunchAgent login item.",
                "Не удалось обновить файл автозапуска LaunchAgent для macOS.")
            : Pick(language,
                $"Failed to update the macOS LaunchAgent login item: {details}",
                $"Не удалось обновить файл автозапуска LaunchAgent для macOS: {details}");

    public static string MacNotificationBundleRequired(string? language = null) =>
        Pick(language,
            "macOS system notifications require launching Mail Checker from its .app bundle.",
            "Системные уведомления macOS доступны при запуске Mail Checker из пакета .app.");

    public static string MacNotificationPermissionDenied(string? language = null) =>
        Pick(language,
            "Notifications are disabled for Mail Checker in macOS System Settings → Notifications.",
            "Уведомления для Mail Checker отключены в Системных настройках macOS → Уведомления.");

    public static string MacFallbackMissingDistDescription(string? language = null) =>
        Pick(language,
            "The built frontend (src/MailChecker.Web/dist) is missing from the application bundle resources. " +
            "Run \"npm run build\" in src/MailChecker.Web (or scripts/macos-build.sh), then rebuild.\n\n" +
            "Background mail checking in the menu bar continues running.",
            "В ресурсах приложения отсутствует собранный фронтенд (src/MailChecker.Web/dist). " +
            "Соберите интерфейс командой «npm run build» в src/MailChecker.Web (или scripts/macos-build.sh), затем пересоберите проект.\n\n" +
            "Фоновая проверка почты в строке меню продолжает работать.");

    public static string MacFallbackInitFailedDescription(string? language = null) =>
        Pick(language,
            "Failed to initialize the WKWebView settings interface.\n\n" +
            "Background mail checking in the menu bar continues running.",
            "Не удалось инициализировать интерфейс настроек WKWebView.\n\n" +
            "Фоновая проверка почты в строке меню продолжает работать.");

    public static string MacFallbackProcessExitedTitle(string? language = null) =>
        Pick(language,
            "WebKit view exited unexpectedly",
            "Процесс WebKit завершился неожиданно");

    public static string MacFallbackProcessExitedDescription(string? language = null) =>
        Pick(language,
            "Click \"Retry\" to reload settings. Background mail checking continues in the menu bar.",
            "Нажмите «Повторить», чтобы перезагрузить настройки. Проверка почты продолжается в строке меню.");

    public static string MacMenuSettings(string? language = null) =>
        Pick(language, "Settings…", "Настройки…");

    public static string MacMenuHide(string? language = null) =>
        Pick(language, "Hide Mail Checker", "Скрыть");

    public static string MacMenuEdit(string? language = null) =>
        Pick(language, "Edit", "Правка");

    public static string MacMenuUndo(string? language = null) =>
        Pick(language, "Undo", "Отменить");

    public static string MacMenuRedo(string? language = null) =>
        Pick(language, "Redo", "Повторить");

    public static string MacMenuCut(string? language = null) =>
        Pick(language, "Cut", "Вырезать");

    public static string MacMenuCopy(string? language = null) =>
        Pick(language, "Copy", "Скопировать");

    public static string MacMenuPaste(string? language = null) =>
        Pick(language, "Paste", "Вставить");

    public static string MacMenuSelectAll(string? language = null) =>
        Pick(language, "Select All", "Выбрать всё");

    public static string MacMenuWindow(string? language = null) =>
        Pick(language, "Window", "Окно");

    public static string MacMenuMinimize(string? language = null) =>
        Pick(language, "Minimize", "Свернуть");

    public static string MacMenuClose(string? language = null) =>
        Pick(language, "Close Window", "Закрыть окно");
}
