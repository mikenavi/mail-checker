using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;
using Xunit;

namespace MailChecker.Tests;

public sealed class SettingsAndSecurityTests
{
    [Fact]
    public void JsonSettingsStore_SavesAndLoadsMultipleAccounts_WithZeroSecretsInJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerTests_" + Guid.NewGuid().ToString("N"));
        var settingsFile = Path.Combine(tempDir, "settings.json");

        try
        {
            var store = new JsonSettingsStore(settingsFile);
            var settings = new AppSettings
            {
                PollIntervalSeconds = 120,
                SoundEnabled = true,
                SystemNotificationsEnabled = false,
                LaunchOnStartup = true,
                Mailboxes =
                [
                    new MailboxConfig
                    {
                        Id = "gmail-work",
                        DisplayName = "Gmail рабочий",
                        PresetId = ProviderPresets.GmailId,
                        ImapHost = "imap.gmail.com",
                        ImapPort = 993,
                        SecurityMode = ImapSecurityMode.SslOnConnect,
                        Username = "work@example.test",
                        WebmailUrl = "https://mail.google.com/mail/u/0/",
                        NotificationsEnabled = true,
                        UseIdle = true,
                        Enabled = true
                    },
                    new MailboxConfig
                    {
                        Id = "yandex-personal",
                        DisplayName = "Яндекс личный",
                        PresetId = ProviderPresets.YandexId,
                        ImapHost = "imap.yandex.ru",
                        ImapPort = 993,
                        SecurityMode = ImapSecurityMode.SslOnConnect,
                        Username = "personal@yandex.test",
                        WebmailUrl = "https://mail.yandex.ru/",
                        NotificationsEnabled = false,
                        UseIdle = true,
                        Enabled = true
                    }
                ]
            };

            store.Save(settings);

            var rawJson = File.ReadAllText(settingsFile);
            Assert.DoesNotContain("password", rawJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", rawJson, StringComparison.OrdinalIgnoreCase);

            var loaded = store.Load();
            Assert.Equal(120, loaded.PollIntervalSeconds);
            Assert.False(loaded.SystemNotificationsEnabled);
            Assert.Equal(2, loaded.Mailboxes.Count);
            Assert.Equal("Gmail рабочий", loaded.Mailboxes[0].DisplayName);
            Assert.Equal("https://mail.google.com/mail/u/0/", loaded.Mailboxes[0].WebmailUrl);
            Assert.False(loaded.Mailboxes[1].NotificationsEnabled);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonSettingsStore_RecoversFromCorruptedFile_AndCreatesBackup()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerTests_" + Guid.NewGuid().ToString("N"));
        var settingsFile = Path.Combine(tempDir, "settings.json");

        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(settingsFile, "{ broken json !!!");

            var store = new JsonSettingsStore(settingsFile);
            var loaded = store.Load();

            Assert.Empty(loaded.Mailboxes);
            Assert.Equal(AppSettings.DefaultPollIntervalSeconds, loaded.PollIntervalSeconds);
            Assert.Single(Directory.GetFiles(tempDir, "settings.json.corrupt.*.bak"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void SecretRedactor_ScrubsRegisteredPasswordsAndImapAuthStrings()
    {
        var redactor = new SecretRedactor();
        redactor.RegisterSecret("app-pass-1234-5678");

        var raw = "C: A001 LOGIN user@example.test app-pass-1234-5678 | password=anotherSecretValue | AUTHENTICATE PLAIN dGVzdA==";
        var safe = redactor.Redact(raw);

        Assert.DoesNotContain("app-pass-1234-5678", safe, StringComparison.Ordinal);
        Assert.DoesNotContain("anotherSecretValue", safe, StringComparison.Ordinal);
        Assert.DoesNotContain("dGVzdA==", safe, StringComparison.Ordinal);
        Assert.Contains("[REDACTED]", safe, StringComparison.Ordinal);
    }

    [Fact]
    public void RedactingFileLogger_NeverWritesRegisteredSecretsToDisk()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerLogs_" + Guid.NewGuid().ToString("N"));
        var logFile = Path.Combine(tempDir, "mailchecker.log");

        try
        {
            var logger = new RedactingFileLogger(logFile);
            logger.RegisterSecret("super-secret-app-pwd");
            logger.Error("Ошибка подключения с паролем super-secret-app-pwd", new InvalidOperationException("LOGIN test super-secret-app-pwd"));

            var logText = File.ReadAllText(logFile);
            Assert.DoesNotContain("super-secret-app-pwd", logText, StringComparison.Ordinal);
            Assert.Contains("[REDACTED]", logText, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("https://mail.google.com/mail/u/1/", true)]
    [InlineData("https://mail.google.com/mail/?authuser=user@gmail.com", true)]
    [InlineData("https://mail.yandex.ru/", true)]
    [InlineData("https://e.mail.ru/inbox/", true)]
    [InlineData("http://webmail.internal.local/", true)]
    [InlineData("file:///C:/Windows/System32/cmd.exe", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("cmd.exe /c calc", false)]
    [InlineData("mailto:user@example.com", false)]
    [InlineData("", false)]
    public void WebUrlValidator_AllowsOnlyHttpAndHttps(string url, bool expectedValid)
    {
        var ok = WebUrlValidator.TryValidate(url, out var uri, out _);
        Assert.Equal(expectedValid, ok);
        Assert.Equal(expectedValid, uri is not null);
    }

    [Fact]
    public void ProviderPresets_ContainGmailYandexMailRuAndCustom_AndBuildGmailAuthUserUrl()
    {
        var gmail = ProviderPresets.GetById(ProviderPresets.GmailId);
        var yandex = ProviderPresets.GetById(ProviderPresets.YandexId);
        var mailru = ProviderPresets.GetById(ProviderPresets.MailRuId);
        var custom = ProviderPresets.GetById(ProviderPresets.CustomId);

        Assert.Equal("imap.gmail.com", gmail.ImapHost);
        Assert.Equal(993, gmail.ImapPort);
        Assert.Equal("imap.yandex.ru", yandex.ImapHost);
        Assert.Equal("imap.mail.ru", mailru.ImapHost);
        Assert.Equal(string.Empty, custom.ImapHost);

        Assert.Equal(
            "https://mail.google.com/mail/?authuser=second%2Bwork%40gmail.com",
            ProviderPresets.BuildGmailAuthUserUrl("second+work@gmail.com"));
    }

    [Fact]
    public void MailboxValidator_AllowsBlankPasswordWhenAlreadyStored_AndRejectsMissingFields()
    {
        var validConfig = new MailboxConfig
        {
            DisplayName = "Яндекс 2",
            ImapHost = "imap.yandex.ru",
            ImapPort = 993,
            Username = "second@yandex.test",
            WebmailUrl = "https://mail.yandex.ru/"
        };

        Assert.True(MailboxValidator.Validate(validConfig, newPassword: "", hasStoredPassword: true).IsValid);
        Assert.False(MailboxValidator.Validate(validConfig, newPassword: "", hasStoredPassword: false).IsValid);

        validConfig.WebmailUrl = "file:///etc/passwd";
        Assert.False(MailboxValidator.Validate(validConfig, newPassword: "app-password", hasStoredPassword: false).IsValid);
    }

    [Fact]
    public void ReconnectBackoffPolicy_ScalesExponentiallyAndCaps_WithSeparateAuthDelay()
    {
        var policy = new ReconnectBackoffPolicy(
            initialDelay: TimeSpan.FromSeconds(5),
            maxDelay: TimeSpan.FromSeconds(60),
            authErrorDelay: TimeSpan.FromMinutes(5));

        Assert.Equal(TimeSpan.FromSeconds(5), policy.GetDelay(1, isAuthError: false));
        Assert.Equal(TimeSpan.FromSeconds(10), policy.GetDelay(2, isAuthError: false));
        Assert.Equal(TimeSpan.FromSeconds(20), policy.GetDelay(3, isAuthError: false));
        Assert.Equal(TimeSpan.FromSeconds(40), policy.GetDelay(4, isAuthError: false));
        Assert.Equal(TimeSpan.FromSeconds(60), policy.GetDelay(5, isAuthError: false));
        Assert.Equal(TimeSpan.FromSeconds(60), policy.GetDelay(10, isAuthError: false));
        Assert.Equal(TimeSpan.FromMinutes(5), policy.GetDelay(1, isAuthError: true));
    }

    [Theory]
    [InlineData(null, "en")]
    [InlineData("", "en")]
    [InlineData("   ", "en")]
    [InlineData("en", "en")]
    [InlineData("EN-US", "en")]
    [InlineData("fr", "en")]
    [InlineData("ru", "ru")]
    [InlineData("RU", "ru")]
    [InlineData("ru-RU", "ru")]
    public void AppLanguages_Normalize_DefaultsToEnglishAndSupportsRussian(string? input, string expected)
    {
        Assert.Equal(expected, AppLanguages.Normalize(input));
    }

    [Fact]
    public void JsonSettingsStore_LegacyConfigWithoutLanguage_DefaultsToEnglish_AndPersistsSelectedLanguage()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerLangTests_" + Guid.NewGuid().ToString("N"));
        var settingsFile = Path.Combine(tempDir, "settings.json");

        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(
                settingsFile,
                """
                {
                  "schemaVersion": 1,
                  "pollIntervalSeconds": 90,
                  "soundEnabled": false,
                  "systemNotificationsEnabled": true,
                  "launchOnStartup": false,
                  "mailboxes": [
                    {
                      "id": "m1",
                      "displayName": "Рабочий Gmail",
                      "presetId": "gmail",
                      "imapHost": "imap.gmail.com",
                      "imapPort": 993,
                      "securityMode": "sslOnConnect",
                      "username": "work@example.test",
                      "folderName": "INBOX",
                      "webmailUrl": "https://mail.google.com/mail/u/0/",
                      "notificationsEnabled": true,
                      "useIdle": true,
                      "enabled": true
                    }
                  ]
                }
                """);

            var store = new JsonSettingsStore(settingsFile);
            var loadedLegacy = store.Load();

            Assert.Equal(AppLanguages.English, loadedLegacy.Language);
            Assert.Equal(90, loadedLegacy.PollIntervalSeconds);
            Assert.False(loadedLegacy.SoundEnabled);
            Assert.Single(loadedLegacy.Mailboxes);
            Assert.Equal("Рабочий Gmail", loadedLegacy.Mailboxes[0].DisplayName);

            loadedLegacy.Language = AppLanguages.Russian;
            store.Save(loadedLegacy);

            var rawJson = File.ReadAllText(settingsFile);
            Assert.Contains("\"language\": \"ru\"", rawJson, StringComparison.Ordinal);

            var reloaded = store.Load();
            Assert.Equal(AppLanguages.Russian, reloaded.Language);
            Assert.Equal("Рабочий Gmail", reloaded.Mailboxes[0].DisplayName);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Localization_PresetsValidationAndUrlErrors_RespectEnglishDefaultAndRussian()
    {
        var enYandex = ProviderPresets.GetById(ProviderPresets.YandexId, AppLanguages.English);
        var ruYandex = ProviderPresets.GetById(ProviderPresets.YandexId, AppLanguages.Russian);
        Assert.Equal("Yandex", enYandex.Name);
        Assert.Equal("Яндекс", ruYandex.Name);
        Assert.Equal(enYandex.ImapHost, ruYandex.ImapHost);
        Assert.Equal(enYandex.DefaultWebmailUrl, ruYandex.DefaultWebmailUrl);

        var enCustom = ProviderPresets.GetById(ProviderPresets.CustomId, AppLanguages.English);
        var ruCustom = ProviderPresets.GetById(ProviderPresets.CustomId, AppLanguages.Russian);
        Assert.Equal("Other IMAP", enCustom.Name);
        Assert.Equal("Другой IMAP", ruCustom.Name);

        var invalidConfig = new MailboxConfig
        {
            DisplayName = "",
            ImapHost = "",
            ImapPort = 0,
            Username = "",
            WebmailUrl = "ftp://example.test"
        };

        var enValidation = MailboxValidator.Validate(invalidConfig, newPassword: null, hasStoredPassword: false, AppLanguages.English);
        var ruValidation = MailboxValidator.Validate(invalidConfig, newPassword: null, hasStoredPassword: false, AppLanguages.Russian);

        Assert.False(enValidation.IsValid);
        Assert.False(ruValidation.IsValid);
        Assert.Equal(enValidation.Errors.Count, ruValidation.Errors.Count);
        Assert.Contains(enValidation.Errors, e => e.Contains("mailbox name", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(enValidation.Errors, e => e.Contains("http:// and https://", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(ruValidation.Errors, e => e.Contains("название ящика", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(ruValidation.Errors, e => e.Contains("веб-ссылки http:// и https://", StringComparison.OrdinalIgnoreCase));

        Assert.False(WebUrlValidator.TryValidate("", out _, out var enUrlErr, AppLanguages.English));
        Assert.False(WebUrlValidator.TryValidate("", out _, out var ruUrlErr, AppLanguages.Russian));
        Assert.Equal("Webmail URL is not specified.", enUrlErr);
        Assert.Equal("Ссылка веб-почты не указана.", ruUrlErr);
    }

    [Theory]
    [InlineData(null, "small")]
    [InlineData("", "small")]
    [InlineData("   ", "small")]
    [InlineData("small", "small")]
    [InlineData("SMALL", "small")]
    [InlineData("medium", "medium")]
    [InlineData(" Medium ", "medium")]
    [InlineData("large", "large")]
    [InlineData("LARGE", "large")]
    [InlineData("huge", "small")]
    public void TrayMenuSizes_Normalize_DefaultsToSmallAndSupportsMediumAndLarge(string? input, string expected)
    {
        Assert.Equal(expected, TrayMenuSizes.Normalize(input));
    }

    [Fact]
    public void TrayMenuSizes_Specs_MatchMediumBaselineAndScaleMonotonically()
    {
        Assert.Equal(TrayMenuSizes.Small, TrayMenuSizes.Default);

        var small = TrayMenuSizes.GetSpec(TrayMenuSizes.Small);
        var medium = TrayMenuSizes.GetSpec(TrayMenuSizes.Medium);
        var large = TrayMenuSizes.GetSpec(TrayMenuSizes.Large);

        Assert.Equal(10f, medium.FontSizePt);
        Assert.Equal(5, medium.ItemVerticalPadding96);
        Assert.Equal(4, medium.MenuVerticalPadding96);
        Assert.Equal(16, medium.IconSize96);

        Assert.True(small.FontSizePt < medium.FontSizePt && medium.FontSizePt < large.FontSizePt);
        Assert.True(small.ItemVerticalPadding96 < medium.ItemVerticalPadding96 && medium.ItemVerticalPadding96 < large.ItemVerticalPadding96);
        Assert.True(small.MenuVerticalPadding96 < medium.MenuVerticalPadding96 && medium.MenuVerticalPadding96 < large.MenuVerticalPadding96);
        Assert.True(small.IconSize96 < medium.IconSize96 && medium.IconSize96 < large.IconSize96);

        Assert.Equal(small, TrayMenuSizes.GetSpec(null));
        Assert.Equal(small, TrayMenuSizes.GetSpec("unknown"));
    }

    [Fact]
    public void JsonSettingsStore_LegacyConfigWithoutTrayMenuSize_DefaultsToSmall_AndPersistsAcrossOtherEdits()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerMenuSizeTests_" + Guid.NewGuid().ToString("N"));
        var settingsFile = Path.Combine(tempDir, "settings.json");

        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(
                settingsFile,
                """
                {
                  "schemaVersion": 1,
                  "language": "ru",
                  "pollIntervalSeconds": 60,
                  "soundEnabled": true,
                  "systemNotificationsEnabled": true,
                  "launchOnStartup": false,
                  "mailboxes": [
                    {
                      "id": "m1",
                      "displayName": "Work Gmail",
                      "presetId": "gmail",
                      "imapHost": "imap.gmail.com",
                      "imapPort": 993,
                      "securityMode": "sslOnConnect",
                      "username": "work@example.test",
                      "folderName": "INBOX",
                      "webmailUrl": "https://mail.google.com/mail/u/0/",
                      "notificationsEnabled": true,
                      "useIdle": true,
                      "enabled": true
                    }
                  ]
                }
                """);

            var store = new JsonSettingsStore(settingsFile);
            var loadedLegacy = store.Load();

            Assert.Equal(TrayMenuSizes.Small, loadedLegacy.TrayMenuSize);
            Assert.Equal(AppLanguages.Russian, loadedLegacy.Language);
            Assert.Single(loadedLegacy.Mailboxes);

            loadedLegacy.TrayMenuSize = TrayMenuSizes.Large;
            store.Save(loadedLegacy);

            var rawJson = File.ReadAllText(settingsFile);
            Assert.Contains("\"trayMenuSize\": \"large\"", rawJson, StringComparison.Ordinal);

            var afterMenuSizeSave = store.Load();
            Assert.Equal(TrayMenuSizes.Large, afterMenuSizeSave.TrayMenuSize);

            var editedOtherSettings = afterMenuSizeSave.Clone();
            editedOtherSettings.PollIntervalSeconds = 180;
            editedOtherSettings.SoundEnabled = false;
            editedOtherSettings.Language = AppLanguages.English;
            store.Save(editedOtherSettings);

            var reloaded = store.Load();
            Assert.Equal(TrayMenuSizes.Large, reloaded.TrayMenuSize);
            Assert.Equal(180, reloaded.PollIntervalSeconds);
            Assert.False(reloaded.SoundEnabled);
            Assert.Equal(AppLanguages.English, reloaded.Language);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonSettingsStore_InvalidTrayMenuSize_FallsBackToSmallWithoutCorruptingConfig()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerMenuSizeInvalidTests_" + Guid.NewGuid().ToString("N"));
        var settingsFile = Path.Combine(tempDir, "settings.json");

        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(
                settingsFile,
                """
                {
                  "schemaVersion": 1,
                  "language": "en",
                  "trayMenuSize": "extra-huge",
                  "pollIntervalSeconds": 90,
                  "soundEnabled": true,
                  "systemNotificationsEnabled": true,
                  "launchOnStartup": false,
                  "mailboxes": [
                    {
                      "id": "m1",
                      "displayName": "Personal",
                      "presetId": "gmail",
                      "imapHost": "imap.gmail.com",
                      "imapPort": 993,
                      "securityMode": "sslOnConnect",
                      "username": "personal@example.test",
                      "folderName": "INBOX",
                      "webmailUrl": "https://mail.google.com/mail/u/0/",
                      "notificationsEnabled": true,
                      "useIdle": true,
                      "enabled": true
                    }
                  ]
                }
                """);

            var store = new JsonSettingsStore(settingsFile);
            var loaded = store.Load();

            Assert.Equal(TrayMenuSizes.Small, loaded.TrayMenuSize);
            Assert.Single(loaded.Mailboxes);
            Assert.Equal("Personal", loaded.Mailboxes[0].DisplayName);
            Assert.Empty(Directory.GetFiles(tempDir, "settings.json.corrupt.*.bak"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonSettingsStore_UnknownEnumValues_FallBackToDefaultsWithoutCorruptingConfig()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerEnumFallback_" + Guid.NewGuid().ToString("N"));
        var settingsFile = Path.Combine(tempDir, "settings.json");

        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(
                settingsFile,
                """
                {
                  "schemaVersion": 1,
                  "skin": "future-theme",
                  "language": "ru",
                  "pollIntervalSeconds": 120,
                  "mailboxes": [
                    {
                      "id": "m1",
                      "displayName": "Work",
                      "presetId": "gmail",
                      "imapHost": "imap.gmail.com",
                      "imapPort": 993,
                      "securityMode": "futureTlsMode",
                      "username": "work@example.test",
                      "folderName": "INBOX",
                      "enabled": true
                    }
                  ]
                }
                """);

            var store = new JsonSettingsStore(settingsFile);
            var loaded = store.Load();

            Assert.Equal(AppSkin.Black, loaded.Skin);
            Assert.Equal(AppLanguages.Russian, loaded.Language);
            Assert.Equal(120, loaded.PollIntervalSeconds);
            Assert.Single(loaded.Mailboxes);
            Assert.Equal("Work", loaded.Mailboxes[0].DisplayName);
            Assert.Equal(ImapSecurityMode.SslOnConnect, loaded.Mailboxes[0].SecurityMode);
            Assert.Empty(Directory.GetFiles(tempDir, "settings.json.corrupt.*.bak"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonSettingsStore_LockedSettingsFile_ThrowsIoExceptionWithoutCorruptBackupOrEmptyFallback()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerLockedLoad_" + Guid.NewGuid().ToString("N"));
        var settingsFile = Path.Combine(tempDir, "settings.json");

        try
        {
            var store = new JsonSettingsStore(settingsFile);
            store.Save(new AppSettings
            {
                Mailboxes =
                [
                    new MailboxConfig
                    {
                        Id = "keep-me",
                        DisplayName = "Keep Me",
                        ImapHost = "imap.gmail.com",
                        Username = "keep@example.test"
                    }
                ]
            });

            var originalJson = File.ReadAllText(settingsFile);

            using (var exclusiveLock = new FileStream(settingsFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<IOException>(() => store.Load());
            }

            Assert.Empty(Directory.GetFiles(tempDir, "settings.json.corrupt.*.bak"));
            Assert.Equal(originalJson, File.ReadAllText(settingsFile));

            var loadedAfterUnlock = store.Load();
            Assert.Single(loadedAfterUnlock.Mailboxes);
            Assert.Equal("keep-me", loadedAfterUnlock.Mailboxes[0].Id);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonSettingsStore_AndRedactingFileLogger_CreateOwnerOnlyPermissionsOnLinux()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerPerms_" + Guid.NewGuid().ToString("N"));
        var configDir = Path.Combine(tempDir, "config");
        var settingsFile = Path.Combine(configDir, "settings.json");
        var logsDir = Path.Combine(tempDir, "logs");
        var logFile = Path.Combine(logsDir, "mailchecker.log");

        try
        {
            var store = new JsonSettingsStore(settingsFile);
            store.Save(new AppSettings());

            var logger = new RedactingFileLogger(logFile);
            logger.Info("permissions check");

            const UnixFileMode expectedFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            const UnixFileMode expectedDirMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

            Assert.Equal(expectedDirMode, File.GetUnixFileMode(configDir));
            Assert.Equal(expectedFileMode, File.GetUnixFileMode(settingsFile));
            Assert.Equal(expectedDirMode, File.GetUnixFileMode(logsDir));
            Assert.Equal(expectedFileMode, File.GetUnixFileMode(logFile));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void SecretRedactor_OverlappingAndPlaceholderSubstringSecrets_NeverLeakFragments()
    {
        var redactor = new SecretRedactor();
        redactor.RegisterSecret("abc");
        redactor.RegisterSecret("abcdef");
        redactor.RegisterSecret("pass123");
        redactor.RegisterSecret("123secret");
        redactor.RegisterSecret("aba");
        redactor.RegisterSecret("RED");

        var redacted = redactor.Redact("one=abcdef two=pass123secret three=ababa ok=visible");

        Assert.DoesNotContain("abc", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("def", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("pass123", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("secret", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("aba", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("[[REDACTED]", redacted, StringComparison.Ordinal);
        Assert.Equal("one=[REDACTED] two=[REDACTED] three=[REDACTED] ok=visible", redacted);
    }

    [Fact]
    public void AppSettings_ToggleGlobalNotificationsFromTray_PreservesIndividualChannelsAcrossOffOnAndPersistence()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerNotifToggle_" + Guid.NewGuid().ToString("N"));
        var settingsFile = Path.Combine(tempDir, "settings.json");

        try
        {
            var store = new JsonSettingsStore(settingsFile);

            // Case 1: Only system notifications enabled -> off -> persist/reload -> on restores (false, true).
            var settings = new AppSettings { SoundEnabled = false, SystemNotificationsEnabled = true };
            settings.ToggleGlobalNotificationsFromTray();
            Assert.False(settings.SoundEnabled);
            Assert.False(settings.SystemNotificationsEnabled);

            store.Save(settings);
            var reloadedMuted = store.Load();
            reloadedMuted.ToggleGlobalNotificationsFromTray();
            Assert.False(reloadedMuted.SoundEnabled);
            Assert.True(reloadedMuted.SystemNotificationsEnabled);
            Assert.Null(reloadedMuted.RestoreSoundEnabled);
            Assert.Null(reloadedMuted.RestoreSystemNotificationsEnabled);

            // Case 2: Only sound enabled -> off -> on restores (true, false).
            var soundOnly = new AppSettings { SoundEnabled = true, SystemNotificationsEnabled = false };
            soundOnly.ToggleGlobalNotificationsFromTray();
            Assert.False(soundOnly.SoundEnabled);
            Assert.False(soundOnly.SystemNotificationsEnabled);
            soundOnly.ToggleGlobalNotificationsFromTray();
            Assert.True(soundOnly.SoundEnabled);
            Assert.False(soundOnly.SystemNotificationsEnabled);

            // Case 3: Both manually off with no prior tray mute -> turning on enables both.
            var bothOff = new AppSettings { SoundEnabled = false, SystemNotificationsEnabled = false };
            bothOff.ToggleGlobalNotificationsFromTray();
            Assert.True(bothOff.SoundEnabled);
            Assert.True(bothOff.SystemNotificationsEnabled);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void JsonSettingsStore_PersistsTemporaryNotificationPauseAcrossRestart_AndBackupExcludesIt()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "MailCheckerPausePersist_" + Guid.NewGuid().ToString("N"));
        var settingsFile = Path.Combine(tempDir, "settings.json");
        var backupFile = Path.Combine(tempDir, "backup.json");

        try
        {
            var store = new JsonSettingsStore(settingsFile);
            var pauseUntil = new DateTimeOffset(2026, 12, 24, 15, 0, 0, TimeSpan.Zero);
            var settings = new AppSettings
            {
                SoundEnabled = false,
                SystemNotificationsEnabled = true,
                NotificationsPausedUntilUtc = pauseUntil,
                Mailboxes =
                [
                    new MailboxConfig
                    {
                        Id = "m1",
                        DisplayName = "Work",
                        PresetId = ProviderPresets.GmailId,
                        ImapHost = "imap.gmail.com",
                        Username = "work@example.test",
                        NotificationsEnabled = true
                    }
                ]
            };

            store.Save(settings);

            var reloaded = store.Load();
            Assert.Equal(pauseUntil, reloaded.NotificationsPausedUntilUtc);
            Assert.False(reloaded.SoundEnabled);
            Assert.True(reloaded.SystemNotificationsEnabled);
            Assert.True(reloaded.Mailboxes.Single().NotificationsEnabled);

            SettingsBackup.Export(backupFile, reloaded);
            var backupJson = File.ReadAllText(backupFile);
            Assert.DoesNotContain("notificationsPausedUntilUtc", backupJson, StringComparison.OrdinalIgnoreCase);

            var imported = SettingsBackup.Read(backupFile, reloaded);
            Assert.Null(imported.NotificationsPausedUntilUtc);
            Assert.False(imported.SoundEnabled);
            Assert.True(imported.SystemNotificationsEnabled);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
}
