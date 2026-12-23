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
    public async Task SkinSelection_PersistsThroughBridge()
    {
        var settings = new AppSettings();
        var creds = new InMemoryCredentialStore();
        await using var coordinator = new MailMonitorCoordinator(new SyntheticImapClientFactory(), creds);
        using var bridge = new WebViewBridge(settings, coordinator.CurrentState, creds, new CapturingWebLauncher(),
            coordinator, new CapturingTestLogger(), (next, _, _) => settings = next.Clone(), () => { }, _ => { });
        await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
        await bridge.HandleIncomingMessageAsync("""{"type":"updateGlobalSettings","requestId":"1","payload":{"skin":"dark"}}""");
        Assert.Equal(AppSkin.Dark, settings.Skin);
        await bridge.HandleIncomingMessageAsync("""{"type":"updateGlobalSettings","requestId":"2","payload":{"skin":"white"}}""");
        Assert.Equal(AppSkin.White, settings.Skin);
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
}
