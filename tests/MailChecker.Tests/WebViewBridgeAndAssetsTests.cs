using System.Text.Json;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.WebView;
using MailChecker.Linux.UI;
using MailChecker.Tests.Fakes;
using Xunit;

namespace MailChecker.Tests;

public sealed class WebViewBridgeAndAssetsTests
{
    private sealed class CapturingWebLauncher : IWebLauncher
    {
        public string? LastOpenedUrl { get; private set; }

        public bool TryOpen(string? url, out string? errorMessage)
        {
            if (!WebUrlValidator.TryValidate(url, out var uri, out errorMessage) || uri is null)
            {
                return false;
            }

            LastOpenedUrl = uri.AbsoluteUri;
            errorMessage = null;
            return true;
        }
    }

    [Fact]
    public async Task Backup_ReplacesOnlyAfterConfirmationAndReusesOnlyMatchingCredentials()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.json");
        var a = new MailboxConfig { DisplayName = "First", Username = "a", ImapHost = "imap.example.test" };
        var b = new MailboxConfig { DisplayName = "Second", Username = "b", ImapHost = "imap.example.test" };
        var settings = new AppSettings { Mailboxes = [a, b], TrayMenuSize = "medium" };
        var creds = new InMemoryCredentialStore();
        creds.SavePassword(a.Id, "a", "secret-a");
        creds.SavePassword(b.Id, "b", "secret-b");
        var messages = new List<string>();
        await using var coordinator = new MailMonitorCoordinator(new SyntheticImapClientFactory(), creds);
        using var bridge = new WebViewBridge(settings, coordinator.CurrentState, creds, new CapturingWebLauncher(),
            coordinator, new CapturingTestLogger(), (next, _, _) => settings = next.Clone(), () => { }, messages.Add,
            chooseBackupFile: _ => Task.FromResult<string?>(path));
        try
        {
            await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
            await bridge.HandleIncomingMessageAsync("""{"type":"exportSettings","requestId":"export"}""");
            var json = File.ReadAllText(path);
            Assert.DoesNotContain("secret-", json);
            Assert.DoesNotContain(a.Id, json);
            var copy = MailChecker.Core.Storage.SettingsBackup.Read(path, settings);
            copy.Mailboxes.Reverse();
            copy.Mailboxes[0].Username = "B";
            copy.Skin = AppSkin.White;
            MailChecker.Core.Storage.SettingsBackup.Export(path, copy);
            await bridge.HandleIncomingMessageAsync("""{"type":"previewImport","requestId":"preview"}""");
            var preview = JsonDocument.Parse(messages.Last()).RootElement.GetProperty("data");
            Assert.Equal(1, preview.GetProperty("missing").GetInt32());
            Assert.Equal(1, preview.GetProperty("removed").GetInt32());
            Assert.True(creds.HasPassword(b.Id));
            Assert.Equal(AppSkin.Black, settings.Skin);
            var token = preview.GetProperty("token").GetString();
            await bridge.HandleIncomingMessageAsync("""{"type":"replaceSettings","requestId":"wrong","payload":{"token":"stale"}}""");
            Assert.True(creds.HasPassword(b.Id));
            Assert.Equal(AppSkin.Black, settings.Skin);
            File.WriteAllText(path, "{}");
            await bridge.HandleIncomingMessageAsync(JsonSerializer.Serialize(new { type = "replaceSettings", requestId = "apply", payload = new { token } }));
            Assert.Equal(AppSkin.White, settings.Skin);
            Assert.Equal("medium", settings.TrayMenuSize);
            Assert.Equal("B", settings.Mailboxes[0].Username);
            Assert.False(settings.Mailboxes[0].Enabled);
            Assert.NotEqual(b.Id, settings.Mailboxes[0].Id);
            Assert.Equal(a.Id, settings.Mailboxes[1].Id);
            Assert.True(creds.HasPassword(a.Id));
            Assert.False(creds.HasPassword(b.Id));
            await bridge.HandleIncomingMessageAsync("""{"type":"previewImport","requestId":"bad"}""");
            Assert.False(JsonDocument.Parse(messages.Last()).RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(2, settings.Mailboxes.Count);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(false, false, AppSkin.Black)]
    [InlineData(false, true, AppSkin.Dark)]
    [InlineData(true, false, AppSkin.White)]
    [InlineData(true, true, AppSkin.White)]
    public void LegacyAppearance_LoadsAsOneSkin(bool lightTheme, bool useT3Palette, AppSkin expected)
    {
        var json = JsonSerializer.Serialize(new { lightTheme, useT3Palette });
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var settings = JsonSerializer.Deserialize<AppSettings>(json, options)!;
        Assert.Equal(expected, settings.Skin);
        var saved = JsonSerializer.Serialize(settings, options);
        Assert.DoesNotContain("lightTheme", saved);
        Assert.DoesNotContain("useT3Palette", saved);
    }

    [Fact]
    public async Task SkinAndTraySize_PersistThroughBridge()
    {
        var settings = new AppSettings();
        var creds = new InMemoryCredentialStore();
        await using var coordinator = new MailMonitorCoordinator(new SyntheticImapClientFactory(), creds);
        using var bridge = new WebViewBridge(settings, coordinator.CurrentState, creds, new CapturingWebLauncher(),
            coordinator, new CapturingTestLogger(), (next, _, _) => settings = next.Clone(), () => { }, _ => { });
        await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
        await bridge.HandleIncomingMessageAsync("""{"type":"updateGlobalSettings","requestId":"1","payload":{"skin":"dark","trayMenuSize":"large"}}""");
        Assert.Equal(AppSkin.Dark, settings.Skin);
        await bridge.HandleIncomingMessageAsync("""{"type":"updateGlobalSettings","requestId":"2","payload":{"skin":"white"}}""");
        Assert.Equal(AppSkin.White, settings.Skin);
        Assert.Equal(TrayMenuSizes.Large, settings.TrayMenuSize);
    }

    [Fact]
    public async Task MoveMailbox_PersistsOrderAndUpdatesTrayWithoutChangingCredentials()
    {
        var settings = new AppSettings
        {
            Mailboxes = new[] { "a", "b", "c" }.Select(id => new MailboxConfig
            {
                Id = id, Username = id + "@example.test", Enabled = false
            }).ToList()
        };
        var creds = new InMemoryCredentialStore();
        var logger = new CapturingTestLogger();
        await using var coordinator = new MailMonitorCoordinator(new SyntheticImapClientFactory(), creds);
        coordinator.ApplySettings(settings);
        var saves = 0;
        using var bridge = new WebViewBridge(settings, coordinator.CurrentState, creds, new CapturingWebLauncher(),
            coordinator, logger, (next, id, password) =>
            {
                Assert.Null(id);
                Assert.Null(password);
                settings = next;
                saves++;
                coordinator.ApplySettings(next);
            }, () => { }, _ => { });
        await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
        await bridge.HandleIncomingMessageAsync("""{"type":"moveMailbox","requestId":"1","payload":{"mailboxId":"c","targetId":"a"}}""");
        Assert.Equal(new[] { "c", "a", "b" }, settings.Mailboxes.Select(m => m.Id));
        await bridge.HandleIncomingMessageAsync("""{"type":"moveMailbox","requestId":"2","payload":{"mailboxId":"a","targetId":"b"}}""");
        await bridge.HandleIncomingMessageAsync("""{"type":"moveMailbox","requestId":"3","payload":{"mailboxId":"a","targetId":"gone"}}""");
        Assert.Equal(2, saves);
        Assert.Equal(new[] { "c", "b", "a" }, coordinator.CurrentState.Mailboxes.Select(m => m.MailboxId));
    }

    [Theory]
    [InlineData("https://app.mailchecker.local/", "https", true)]
    [InlineData("https://app.mailchecker.local/index.html", "https", true)]
    [InlineData("mailchecker://app.mailchecker.local/", "mailchecker", true)]
    [InlineData("mailchecker://app.mailchecker.local/index.html", "mailchecker", true)]
    [InlineData("https://app.mailchecker.local/index.html", "mailchecker", false)]
    [InlineData("mailchecker://app.mailchecker.local/index.html", "https", false)]
    [InlineData("https://evil.example/index.html", "https", false)]
    [InlineData("mailchecker://evil.example/index.html", "mailchecker", false)]
    [InlineData("mailchecker://app.mailchecker.local:8443/index.html", "mailchecker", false)]
    [InlineData("mailchecker://user@app.mailchecker.local/index.html", "mailchecker", false)]
    [InlineData("mailchecker://app.mailchecker.local/other.html", "mailchecker", false)]
    [InlineData("file:///etc/passwd", "mailchecker", false)]
    [InlineData("javascript:alert(1)", "mailchecker", false)]
    public void EmbeddedWebAssets_EnforcesStrictOriginAndNavigationPerScheme(
        string rawUri,
        string expectedScheme,
        bool expectedAllowed)
    {
        Assert.Equal(expectedAllowed, EmbeddedWebAssets.IsAllowedDocumentNavigation(rawUri, expectedScheme));
        Assert.Equal(expectedAllowed, EmbeddedWebAssets.IsTrustedIpcSource(rawUri, expectedScheme));
    }

    [Fact]
    public void EmbeddedWebAssets_RejectsPathTraversal_AndBuildsStrictCspHeaders()
    {
        var assets = new EmbeddedWebAssets(
            assembly: typeof(EmbeddedWebAssets).Assembly,
            resourcePrefix: EmbeddedWebAssets.LinuxResourcePrefix,
            allowedScheme: EmbeddedWebAssets.LinuxScheme);

        Assert.False(assets.TryOpenAsset(new Uri("mailchecker://app.mailchecker.local/../secrets.txt"), out _, out _));
        Assert.False(assets.TryOpenAsset(new Uri("mailchecker://app.mailchecker.local/%2e%2e/index.html"), out _, out _));
        Assert.False(assets.TryOpenAsset(new Uri("mailchecker://app.mailchecker.local/assets/..%5cindex.html"), out _, out _));

        var headers = EmbeddedWebAssets.BuildResponseHeaders("text/html; charset=utf-8");
        Assert.Contains("default-src 'none'", headers, StringComparison.Ordinal);
        Assert.Contains("connect-src 'none'", headers, StringComparison.Ordinal);
        Assert.Contains("frame-ancestors 'none'", headers, StringComparison.Ordinal);
        Assert.Contains("X-Content-Type-Options: nosniff", headers, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WebViewBridge_NeverExposesStoredPasswords_AndEnforcesReauthOnIdentityChange()
    {
        const string storedSecret = "ultra-secret-app-password-9999";

        var creds = new InMemoryCredentialStore();
        var mailbox = new MailboxConfig
        {
            Id = "mb-1",
            DisplayName = "Work Gmail",
            PresetId = ProviderPresets.GmailId,
            ImapHost = "imap.gmail.com",
            ImapPort = 993,
            SecurityMode = ImapSecurityMode.SslOnConnect,
            Username = "work@example.test",
            FolderName = "INBOX",
            WebmailUrl = "https://mail.google.com/mail/u/0/",
            Enabled = true
        };
        creds.SavePassword(mailbox.Id, mailbox.Username, storedSecret);

        var settings = new AppSettings
        {
            Language = AppLanguages.English,
            Mailboxes = [mailbox]
        };

        var factory = new SyntheticImapClientFactory();
        factory.Register(mailbox.Id, new SyntheticMailboxBehavior(initialUnread: 2) { ExpectedPassword = storedSecret });

        var logger = new CapturingTestLogger();
        var launcher = new CapturingWebLauncher();
        await using var coordinator = new MailMonitorCoordinator(factory, creds, logger: logger, idleEventDebounce: TimeSpan.Zero);
        coordinator.ApplySettings(settings);

        var outgoingMessages = new List<string>();
        var quitCalls = 0;

        using var bridge = new WebViewBridge(
            initialSettings: settings,
            initialState: coordinator.CurrentState,
            credentialStore: creds,
            webLauncher: launcher,
            coordinator: coordinator,
            logger: logger,
            onSettingsCommitted: (next, mbId, pwd) =>
            {
                if (mbId is not null && !string.IsNullOrEmpty(pwd))
                {
                    var target = next.Mailboxes.Single(m => m.Id == mbId);
                    creds.SavePassword(mbId, target.Username, pwd);
                }
            },
            onHideWindow: () => { },
            postJsonToUi: outgoingMessages.Add,
            hostCapabilities: new WebViewHostCapabilities("linux", TrayAvailable: false, CanExitFromWindow: true),
            onQuitApplication: () => quitCalls++);

        // 1. Bootstrap reports host capabilities and hasStoredPassword, never the password itself.
        await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
        Assert.Single(outgoingMessages);
        Assert.DoesNotContain(storedSecret, outgoingMessages[0], StringComparison.Ordinal);

        using (var doc = JsonDocument.Parse(outgoingMessages[0]))
        {
            Assert.Equal("bootstrap", doc.RootElement.GetProperty("type").GetString());
            var payload = doc.RootElement.GetProperty("payload");
            Assert.Equal("linux", payload.GetProperty("host").GetProperty("platform").GetString());
            Assert.False(payload.GetProperty("host").GetProperty("trayAvailable").GetBoolean());
            Assert.True(payload.GetProperty("host").GetProperty("canExitFromWindow").GetBoolean());
            Assert.True(payload.GetProperty("mailboxes")[0].GetProperty("hasStoredPassword").GetBoolean());
        }

        // 2. Changing username without supplying a new password must be rejected (cannot steal stored secret).
        outgoingMessages.Clear();
        await bridge.HandleIncomingMessageAsync("""
            {
              "type": "testConnection",
              "requestId": "req-1",
              "payload": {
                "isNew": false,
                "password": null,
                "config": {
                  "id": "mb-1",
                  "displayName": "Work Gmail",
                  "presetId": "gmail",
                  "imapHost": "imap.gmail.com",
                  "imapPort": 993,
                  "securityMode": "sslOnConnect",
                  "username": "attacker@example.test",
                  "folderName": "INBOX",
                  "webmailUrl": "https://mail.google.com/mail/u/0/",
                  "notificationsEnabled": true,
                  "useIdle": true,
                  "enabled": true
                }
              }
            }
            """);

        Assert.Single(outgoingMessages);
        using (var resp = JsonDocument.Parse(outgoingMessages[0]))
        {
            Assert.False(resp.RootElement.GetProperty("ok").GetBoolean());
        }

        // 3. openWebmail rejects file:// URLs and allows https:// URLs.
        outgoingMessages.Clear();
        await bridge.HandleIncomingMessageAsync("""{"type":"openWebmail","requestId":"req-2","payload":{"url":"file:///etc/passwd"}}""");
        Assert.Null(launcher.LastOpenedUrl);
        using (var resp = JsonDocument.Parse(outgoingMessages[0]))
        {
            Assert.False(resp.RootElement.GetProperty("ok").GetBoolean());
        }

        outgoingMessages.Clear();
        await bridge.HandleIncomingMessageAsync("""{"type":"openWebmail","requestId":"req-3","payload":{"url":"https://mail.yandex.ru/"}}""");
        Assert.Equal("https://mail.yandex.ru/", launcher.LastOpenedUrl);

        // 4. Dynamic hostStateChanged event & quitApplication command.
        outgoingMessages.Clear();
        bridge.UpdateHostCapabilities(new WebViewHostCapabilities("linux", TrayAvailable: true, CanExitFromWindow: true));
        Assert.Single(outgoingMessages);
        using (var evt = JsonDocument.Parse(outgoingMessages[0]))
        {
            Assert.Equal("hostStateChanged", evt.RootElement.GetProperty("type").GetString());
            Assert.True(evt.RootElement.GetProperty("payload").GetProperty("trayAvailable").GetBoolean());
        }

        await bridge.HandleIncomingMessageAsync("""{"type":"quitApplication"}""");
        Assert.Equal(1, quitCalls);

        // 5. Oversized message and malformed JSON are safely ignored.
        outgoingMessages.Clear();
        await bridge.HandleIncomingMessageAsync(new string('A', WebViewBridge.MaxMessageCharacters + 10));
        await bridge.HandleIncomingMessageAsync("{broken json");
        Assert.Empty(outgoingMessages);
    }

    [Fact]
    public async Task WebViewBridge_SurfacesSafeSecretStoreError_WhenSecretServiceUnavailable()
    {
        var creds = new UnavailableCredentialStore();
        var factory = new SyntheticImapClientFactory();
        await using var coordinator = new MailMonitorCoordinator(factory, creds, idleEventDebounce: TimeSpan.Zero);

        var outgoing = new List<string>();
        using var bridge = new WebViewBridge(
            initialSettings: new AppSettings { Language = AppLanguages.English },
            initialState: coordinator.CurrentState,
            credentialStore: creds,
            webLauncher: new CapturingWebLauncher(),
            coordinator: coordinator,
            logger: NullAppLogger.Instance,
            onSettingsCommitted: (next, mbId, pwd) =>
            {
                if (mbId is not null && !string.IsNullOrEmpty(pwd))
                {
                    creds.SavePassword(mbId, "user@example.test", pwd);
                }
            },
            onHideWindow: () => { },
            postJsonToUi: outgoing.Add,
            hostCapabilities: new WebViewHostCapabilities("linux", TrayAvailable: true, CanExitFromWindow: true));

        await bridge.HandleIncomingMessageAsync("""
            {
              "type": "saveMailbox",
              "requestId": "req-save",
              "payload": {
                "isNew": true,
                "password": "my-super-secret-password",
                "config": {
                  "id": "",
                  "displayName": "Personal",
                  "presetId": "gmail",
                  "imapHost": "imap.gmail.com",
                  "imapPort": 993,
                  "securityMode": "sslOnConnect",
                  "username": "user@example.test",
                  "folderName": "INBOX",
                  "webmailUrl": "https://mail.google.com/mail/u/0/",
                  "notificationsEnabled": true,
                  "useIdle": true,
                  "enabled": true
                }
              }
            }
            """);

        Assert.Single(outgoing);
        Assert.DoesNotContain("my-super-secret-password", outgoing[0], StringComparison.Ordinal);

        using var doc = JsonDocument.Parse(outgoing[0]);
        Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
        var errorText = doc.RootElement.GetProperty("error").GetString();
        Assert.NotNull(errorText);
        Assert.Contains("Secret Service", errorText!, StringComparison.Ordinal);
    }

    [Fact]
    public void LinuxMainWindow_BuildReceiveScript_SafelyEscapesJsonAndHtmlTerminators()
    {
        var rawJson = "{\"type\":\"stateChanged\",\"text\":\"line1\\n</script>\u2028\u2029'\\\"\\\\\"}";
        var script = LinuxMainWindow.BuildReceiveScript(rawJson);

        Assert.StartsWith("window.__mailCheckerReceive?.(\"", script, StringComparison.Ordinal);
        Assert.EndsWith("\");", script, StringComparison.Ordinal);
        Assert.DoesNotContain("</script>", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2028", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2029", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WebViewBridge_UsernameCaseChange_RejectsPasswordReuseInSaveAndTestConnection()
    {
        const string storedSecret = "case-check-secret-1234";

        var creds = new InMemoryCredentialStore();
        var mailbox = new MailboxConfig
        {
            Id = "mb-case",
            DisplayName = "Work",
            PresetId = ProviderPresets.GmailId,
            ImapHost = "imap.gmail.com",
            ImapPort = 993,
            SecurityMode = ImapSecurityMode.SslOnConnect,
            Username = "alice@example.test",
            FolderName = "INBOX",
            WebmailUrl = "https://mail.google.com/mail/u/0/",
            Enabled = true
        };
        creds.SavePassword(mailbox.Id, mailbox.Username, storedSecret);

        var settings = new AppSettings { Language = AppLanguages.English, Mailboxes = [mailbox] };
        var factory = new SyntheticImapClientFactory();
        factory.Register(mailbox.Id, new SyntheticMailboxBehavior(initialUnread: 1) { ExpectedPassword = storedSecret });

        await using var coordinator = new MailMonitorCoordinator(factory, creds, idleEventDebounce: TimeSpan.Zero);
        var outgoing = new List<string>();
        using var bridge = new WebViewBridge(
            settings,
            coordinator.CurrentState,
            creds,
            new CapturingWebLauncher(),
            coordinator,
            NullAppLogger.Instance,
            (next, _, _) => settings = next.Clone(),
            () => { },
            outgoing.Add);

        const string changedCasePayload = """
            {
              "isNew": false,
              "password": null,
              "config": {
                "id": "mb-case",
                "displayName": "Work",
                "presetId": "gmail",
                "imapHost": "imap.gmail.com",
                "imapPort": 993,
                "securityMode": "sslOnConnect",
                "username": "Alice@example.test",
                "folderName": "INBOX",
                "webmailUrl": "https://mail.google.com/mail/u/0/",
                "notificationsEnabled": true,
                "useIdle": true,
                "enabled": true
              }
            }
            """;

        await bridge.HandleIncomingMessageAsync($$"""{"type":"saveMailbox","requestId":"save-1","payload":{{changedCasePayload}}}""");
        using (var saveResp = JsonDocument.Parse(Assert.Single(outgoing)))
        {
            Assert.False(saveResp.RootElement.GetProperty("ok").GetBoolean());
        }

        outgoing.Clear();
        await bridge.HandleIncomingMessageAsync($$"""{"type":"testConnection","requestId":"test-1","payload":{{changedCasePayload}}}""");
        using (var testResp = JsonDocument.Parse(Assert.Single(outgoing)))
        {
            Assert.False(testResp.RootElement.GetProperty("ok").GetBoolean());
        }
    }

    [Fact]
    public async Task WebViewBridge_DeleteMailbox_PublishesUpdatedStateSnapshotWhenPasswordDeletionFails()
    {
        var creds = new DeleteFailingCredentialStore();
        var mailbox = new MailboxConfig
        {
            Id = "mb-del",
            DisplayName = "Temp Box",
            PresetId = ProviderPresets.GmailId,
            ImapHost = "imap.gmail.com",
            ImapPort = 993,
            Username = "temp@example.test",
            Enabled = false
        };
        var settings = new AppSettings { Language = AppLanguages.English, Mailboxes = [mailbox] };

        await using var coordinator = new MailMonitorCoordinator(new SyntheticImapClientFactory(), creds, idleEventDebounce: TimeSpan.Zero);
        coordinator.ApplySettings(settings);

        var outgoing = new List<string>();
        using var bridge = new WebViewBridge(
            settings,
            coordinator.CurrentState,
            creds,
            new CapturingWebLauncher(),
            coordinator,
            NullAppLogger.Instance,
            (next, _, _) =>
            {
                settings = next.Clone();
                coordinator.ApplySettings(settings);
            },
            () => { },
            outgoing.Add);

        await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
        outgoing.Clear();

        await bridge.HandleIncomingMessageAsync("""{"type":"deleteMailbox","requestId":"del-1","payload":{"mailboxId":"mb-del"}}""");

        var parsedTypes = outgoing.Select(json => JsonDocument.Parse(json).RootElement.GetProperty("type").GetString()).ToList();
        Assert.Contains("settingsChanged", parsedTypes);
        Assert.Contains("stateChanged", parsedTypes);
        Assert.Contains("response", parsedTypes);

        var stateMsg = outgoing.First(json => JsonDocument.Parse(json).RootElement.GetProperty("type").GetString() == "stateChanged");
        using (var stateDoc = JsonDocument.Parse(stateMsg))
        {
            Assert.Empty(stateDoc.RootElement.GetProperty("payload").GetProperty("mailboxes").EnumerateArray());
        }

        var responseMsg = outgoing.First(json => JsonDocument.Parse(json).RootElement.GetProperty("type").GetString() == "response");
        using (var respDoc = JsonDocument.Parse(responseMsg))
        {
            Assert.False(respDoc.RootElement.GetProperty("ok").GetBoolean());
        }
    }

    [Fact]
    public async Task WebViewBridge_ReadyProbesPasswordsOffCallerThread_AndSyncMethodsUseCache()
    {
        var callerThreadId = Environment.CurrentManagedThreadId;
        var creds = new CountingCredentialStore();
        var mailbox = new MailboxConfig
        {
            Id = "mb-cache",
            DisplayName = "Cached",
            ImapHost = "imap.gmail.com",
            Username = "cached@example.test",
            Enabled = false
        };
        var settings = new AppSettings { Mailboxes = [mailbox] };
        await using var coordinator = new MailMonitorCoordinator(new SyntheticImapClientFactory(), creds, idleEventDebounce: TimeSpan.Zero);

        using var bridge = new WebViewBridge(
            settings,
            coordinator.CurrentState,
            creds,
            new CapturingWebLauncher(),
            coordinator,
            NullAppLogger.Instance,
            (next, _, _) => settings = next.Clone(),
            () => { },
            _ => { });

        await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
        Assert.Equal(1, creds.HasPasswordCalls);
        Assert.NotEqual(callerThreadId, creds.LastHasPasswordThreadId);

        bridge.SyncTheme(AppSkin.Dark);
        bridge.SyncLanguage(AppLanguages.Russian);
        bridge.SyncAutoStartToggle(true);
        bridge.SyncGlobalNotificationToggles(false, false, restoreSoundEnabled: false, restoreSystemNotificationsEnabled: true);

        // None of the Sync* UI updates may block calling ICredentialStore.HasPassword again.
        Assert.Equal(1, creds.HasPasswordCalls);
    }

    [Fact]
    public async Task WebViewBridge_SupportsPauseUpdateCheckTrustedReleaseUrlTestNotificationAndHistory()
    {
        var fixedNow = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var tz = TimeZoneInfo.CreateCustomTimeZone("TestUtc", TimeSpan.Zero, "UTC", "UTC");
        var creds = new InMemoryCredentialStore();
        var mailbox = new MailboxConfig
        {
            Id = "mb-feat",
            DisplayName = "Work",
            PresetId = ProviderPresets.GmailId,
            ImapHost = "imap.gmail.com",
            Username = "work@example.test",
            Enabled = true,
            NotificationsEnabled = true
        };
        creds.SavePassword(mailbox.Id, mailbox.Username, "pwd-feat");

        var settings = new AppSettings
        {
            Language = AppLanguages.English,
            SoundEnabled = false,
            SystemNotificationsEnabled = true,
            Mailboxes = [mailbox]
        };

        var engine = new UnreadNotificationEngine(() => fixedNow);
        engine.Configure(settings.Mailboxes, settings.SoundEnabled, settings.SystemNotificationsEnabled, settings.Language);
        engine.RecordSuccess(mailbox.Id, unreadCount: 3, usingIdle: true, fixedNow);
        engine.MarkReconnecting(mailbox.Id, fixedNow.AddSeconds(10), ImapErrorCode.IdleInterrupted, null, null, MailboxEventOutcomeCode.ReopeningIdle);
        engine.RecordSuccess(mailbox.Id, unreadCount: 3, usingIdle: true, fixedNow.AddSeconds(15));

        var launcher = new CapturingWebLauncher();
        await using var coordinator = new MailMonitorCoordinator(
            new SyntheticImapClientFactory(),
            creds,
            engine: engine,
            idleEventDebounce: TimeSpan.Zero,
            clock: () => fixedNow);

        var testCalls = 0;
        var settingsSaves = 0;
        var outgoing = new List<string>();
        var fakeChecker = new StubUpdateChecker(new UpdateCheckResult(
            UpdateCheckStatus.UpdateAvailable,
            CurrentVersion: "1.2.0",
            LatestVersion: "1.3.0",
            ReleaseUrl: "https://github.com/mikenavi/mail-checker/releases/tag/v1.3.0",
            PublishedAtUtc: fixedNow.AddDays(-1),
            CheckedAtUtc: fixedNow,
            Message: "Version v1.3.0 is available on GitHub Releases."));

        using var bridge = new WebViewBridge(
            initialSettings: settings,
            initialState: coordinator.CurrentState,
            credentialStore: creds,
            webLauncher: launcher,
            coordinator: coordinator,
            logger: NullAppLogger.Instance,
            onSettingsCommitted: (next, _, _) =>
            {
                settingsSaves++;
                settings = next.Clone();
                engine.SetNotificationsPausedUntil(settings.NotificationsPausedUntilUtc);
            },
            onHideWindow: () => { },
            postJsonToUi: outgoing.Add,
            updateChecker: fakeChecker,
            sendTestNotificationAsync: _ =>
            {
                testCalls++;
                return Task.FromResult(new TestNotificationResult(true));
            },
            clock: () => fixedNow,
            localTimeZone: tz);

        // 1. Bootstrap carries appVersion and recentEvents history.
        await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
        using (var boot = JsonDocument.Parse(Assert.Single(outgoing)))
        {
            var payload = boot.RootElement.GetProperty("payload");
            Assert.Equal("1.2.0", payload.GetProperty("appVersion").GetString());
            var events = payload.GetProperty("state").GetProperty("mailboxes")[0].GetProperty("recentEvents");
            Assert.Equal(2, events.GetArrayLength());
            Assert.Equal("recovered", events[0].GetProperty("kind").GetString());
            Assert.Equal("reconnect", events[1].GetProperty("kind").GetString());
        }

        // 2. Temporary pause (1 hour) preserves channel flags & persists; resume clears it.
        outgoing.Clear();
        await bridge.HandleIncomingMessageAsync("""{"type":"setNotificationPause","requestId":"p1","payload":{"preset":"oneHour"}}""");
        Assert.Equal(fixedNow.AddHours(1), settings.NotificationsPausedUntilUtc);
        Assert.False(settings.SoundEnabled);
        Assert.True(settings.SystemNotificationsEnabled);

        outgoing.Clear();
        await bridge.HandleIncomingMessageAsync("""{"type":"setNotificationPause","requestId":"p2","payload":{"preset":"resume"}}""");
        Assert.Null(settings.NotificationsPausedUntilUtc);
        Assert.False(settings.SoundEnabled);
        Assert.True(settings.SystemNotificationsEnabled);

        // 3. Manual update check returns latest stable version and trusted link.
        outgoing.Clear();
        await bridge.HandleIncomingMessageAsync("""{"type":"checkForUpdates","requestId":"u1"}""");
        using (var upd = JsonDocument.Parse(Assert.Single(outgoing)))
        {
            Assert.True(upd.RootElement.GetProperty("ok").GetBoolean());
            var data = upd.RootElement.GetProperty("data");
            Assert.Equal("updateAvailable", data.GetProperty("status").GetString());
            Assert.Equal("1.3.0", data.GetProperty("latestVersion").GetString());
        }

        // 4. openReleaseUrl rejects untrusted links and opens only trusted mikenavi/mail-checker release links.
        outgoing.Clear();
        await bridge.HandleIncomingMessageAsync("""{"type":"openReleaseUrl","requestId":"r1","payload":{"url":"https://evil.example/releases/tag/v1.3.0"}}""");
        Assert.Null(launcher.LastOpenedUrl);
        using (var badRel = JsonDocument.Parse(Assert.Single(outgoing)))
        {
            Assert.False(badRel.RootElement.GetProperty("ok").GetBoolean());
        }

        outgoing.Clear();
        await bridge.HandleIncomingMessageAsync("""{"type":"openReleaseUrl","requestId":"r2","payload":{"url":"https://github.com/mikenavi/mail-checker/releases/tag/v1.3.0"}}""");
        Assert.Equal("https://github.com/mikenavi/mail-checker/releases/tag/v1.3.0", launcher.LastOpenedUrl);
        using (var okRel = JsonDocument.Parse(Assert.Single(outgoing)))
        {
            Assert.True(okRel.RootElement.GetProperty("ok").GetBoolean());
        }

        // 5. sendTestNotification invokes host callback without mutating settings or unread counters.
        var savesBeforeTest = settingsSaves;
        var unreadBeforeTest = coordinator.CurrentState.TotalUnread;
        outgoing.Clear();
        await bridge.HandleIncomingMessageAsync("""{"type":"sendTestNotification","requestId":"t1"}""");
        Assert.Equal(1, testCalls);
        Assert.Equal(savesBeforeTest, settingsSaves);
        Assert.Equal(unreadBeforeTest, coordinator.CurrentState.TotalUnread);
        Assert.False(settings.SoundEnabled);
        Assert.True(settings.SystemNotificationsEnabled);
        using (var testResp = JsonDocument.Parse(Assert.Single(outgoing)))
        {
            Assert.True(testResp.RootElement.GetProperty("ok").GetBoolean());
        }
    }

    private sealed class StubUpdateChecker(UpdateCheckResult result) : IUpdateChecker
    {
        public string CurrentVersion => result.CurrentVersion;
        public Task<UpdateCheckResult> CheckForUpdatesAsync(string? language, CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }

    private sealed class DeleteFailingCredentialStore : ICredentialStore
    {
        public void SavePassword(string mailboxId, string username, string password) { }
        public bool TryGetPassword(string mailboxId, out string? password) { password = "pwd"; return true; }
        public bool HasPassword(string mailboxId) => true;
        public void DeletePassword(string mailboxId) => throw new SecretStoreException("keyring locked");
    }

    private sealed class CountingCredentialStore : ICredentialStore
    {
        private int _hasPasswordCalls;
        private int _lastThreadId;

        public int HasPasswordCalls => Volatile.Read(ref _hasPasswordCalls);
        public int LastHasPasswordThreadId => Volatile.Read(ref _lastThreadId);

        public void SavePassword(string mailboxId, string username, string password) { }
        public bool TryGetPassword(string mailboxId, out string? password) { password = "pwd"; return true; }

        public bool HasPassword(string mailboxId)
        {
            Interlocked.Increment(ref _hasPasswordCalls);
            Volatile.Write(ref _lastThreadId, Environment.CurrentManagedThreadId);
            return true;
        }

        public void DeletePassword(string mailboxId) { }
    }
}
