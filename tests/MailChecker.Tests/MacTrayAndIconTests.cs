using System.Globalization;
using System.Text.Json;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.WebView;
using MailChecker.Mac.UI;
using MailChecker.Tests.Fakes;
using Xunit;

namespace MailChecker.Tests;

public sealed class MacTrayAndIconTests
{
    private static AggregatedMailState CreateSampleState() => new(
        TotalUnread: 5,
        ErrorCount: 1,
        ActiveMailboxCount: 3,
        IsAnyChecking: false,
        Mailboxes:
        [
            new MailboxSnapshot(
                MailboxId: "m-zero",
                DisplayName: "Empty Gmail",
                Username: "empty@example.test",
                PresetId: ProviderPresets.GmailId,
                WebmailUrl: "https://mail.google.com/mail/u/0/",
                Enabled: true,
                NotificationsEnabled: true,
                State: MailboxConnectionState.IdleListening,
                UnreadCount: 0,
                LastCheckedUtc: DateTimeOffset.UtcNow,
                LastError: null,
                UsingIdle: true),
            new MailboxSnapshot(
                MailboxId: "m-nourl",
                DisplayName: "No URL Box",
                Username: "nourl@example.test",
                PresetId: ProviderPresets.CustomId,
                WebmailUrl: "",
                Enabled: true,
                NotificationsEnabled: true,
                State: MailboxConnectionState.PollingReady,
                UnreadCount: 2,
                LastCheckedUtc: DateTimeOffset.UtcNow,
                LastError: null,
                UsingIdle: false),
            new MailboxSnapshot(
                MailboxId: "m-target",
                DisplayName: "Work Yandex",
                Username: "work@yandex.test",
                PresetId: ProviderPresets.YandexId,
                WebmailUrl: "https://mail.yandex.ru/?uid=12345#inbox",
                Enabled: true,
                NotificationsEnabled: false,
                State: MailboxConnectionState.IdleListening,
                UnreadCount: 3,
                LastCheckedUtc: DateTimeOffset.UtcNow,
                LastError: null,
                UsingIdle: true),
            new MailboxSnapshot(
                MailboxId: "m-disabled",
                DisplayName: "Paused Mail.ru",
                Username: "paused@mail.test",
                PresetId: ProviderPresets.MailRuId,
                WebmailUrl: "https://e.mail.ru/inbox/",
                Enabled: false,
                NotificationsEnabled: true,
                State: MailboxConnectionState.Disabled,
                UnreadCount: null,
                LastCheckedUtc: null,
                LastError: null,
                UsingIdle: false)
        ]);

    [Fact]
    public void MacIconRenderer_IdleUsesTemplateMode_AndColoredStatesAdaptContrastForDarkAndLightMenuBars()
    {
        var idleDark = MacIconRenderer.RenderMenuBarIcon(totalUnread: 0, hasErrors: false, isChecking: false, isDarkMenuBar: true);
        var idleLight = MacIconRenderer.RenderMenuBarIcon(totalUnread: 0, hasErrors: false, isChecking: false, isDarkMenuBar: false);

        Assert.True(idleDark.IsTemplate);
        Assert.True(idleLight.IsTemplate);
        Assert.Equal(MacIconRenderer.MenuBarBackingPixels, idleDark.SizePx);
        Assert.Equal(MacIconRenderer.MenuBarPointSize, idleDark.PointSize);
        Assert.Equal(idleDark.Rgba, idleLight.Rgba);
        Assert.Equal(0, GetPixel(idleDark.Rgba, idleDark.SizePx, 0, 0).A);

        var unreadDark = MacIconRenderer.RenderMenuBarIcon(totalUnread: 3, hasErrors: false, isChecking: false, isDarkMenuBar: true);
        var unreadLight = MacIconRenderer.RenderMenuBarIcon(totalUnread: 3, hasErrors: false, isChecking: false, isDarkMenuBar: false);

        Assert.False(unreadDark.IsTemplate);
        Assert.False(unreadLight.IsTemplate);
        // Dark menu bar renders white bird + orange dot; light menu bar renders dark charcoal bird + orange dot.
        Assert.True(ContainsColor(unreadDark.Rgba, 255, 255, 255));
        Assert.True(ContainsColor(unreadDark.Rgba, 251, 140, 0));
        Assert.True(ContainsColor(unreadLight.Rgba, 24, 24, 27));
        Assert.True(ContainsColor(unreadLight.Rgba, 251, 140, 0));

        // 10+ unread uses red dot; error uses red bird independently of unread dot.
        var highUnreadDark = MacIconRenderer.RenderMenuBarIcon(totalUnread: 14, hasErrors: false, isChecking: false, isDarkMenuBar: true);
        Assert.True(ContainsColor(highUnreadDark.Rgba, 255, 255, 255));
        Assert.True(ContainsColor(highUnreadDark.Rgba, 239, 68, 68));
        Assert.False(ContainsColor(highUnreadDark.Rgba, 251, 140, 0));

        var errorWithOrangeDot = MacIconRenderer.RenderMenuBarIcon(totalUnread: 5, hasErrors: true, isChecking: false, isDarkMenuBar: true);
        Assert.True(ContainsColor(errorWithOrangeDot.Rgba, 239, 68, 68));
        Assert.True(ContainsColor(errorWithOrangeDot.Rgba, 251, 140, 0));
        Assert.False(ContainsColor(errorWithOrangeDot.Rgba, 255, 255, 255));
    }

    [Fact]
    public void MacTrayMenuModelBuilder_MiddleClickSelectsFirstEnabledUnreadMailboxWithWebmailUrl()
    {
        var state = CreateSampleState();
        var target = MacTrayMenuModelBuilder.FindMiddleClickMailbox(state);

        Assert.NotNull(target);
        Assert.Equal("m-target", target!.MailboxId);
        Assert.Equal("https://mail.yandex.ru/?uid=12345#inbox", target.WebmailUrl);
    }

    [Fact]
    public void MacTrayMenuModelBuilder_BuildsMailboxAndUtilityMenusWithAllActionsPauseResumeAndScaling()
    {
        var tz = TimeZoneInfo.CreateCustomTimeZone("TestUtc", TimeSpan.Zero, "UTC", "UTC");
        var now = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var state = CreateSampleState();

        var emptyState = new AggregatedMailState(0, 0, 0, false, Array.Empty<MailboxSnapshot>());
        var emptyPopup = MacTrayMenuModelBuilder.BuildMailboxPopupItems(emptyState, AppLanguages.English);
        Assert.Single(emptyPopup);
        Assert.Equal(MacMenuActionKind.AddFirstMailbox, emptyPopup[0].ActionKind);

        var popup = MacTrayMenuModelBuilder.BuildMailboxPopupItems(state, AppLanguages.English);
        Assert.Equal(4, popup.Count);
        Assert.Equal("m-zero", popup[0].ActionArg);
        Assert.False(popup[0].IsUnreadHighlight);
        Assert.True(popup[2].IsUnreadHighlight);
        Assert.Contains("(muted)", popup[2].Label, StringComparison.Ordinal);
        Assert.Equal("3", popup[2].CountBadge);
        Assert.Equal("off", popup[3].CountBadge);

        var settings = new AppSettings
        {
            Language = AppLanguages.Russian,
            Skin = AppSkin.Dark,
            SoundEnabled = true,
            SystemNotificationsEnabled = false,
            LaunchOnStartup = true,
            NotificationsPausedUntilUtc = now.AddHours(1)
        };

        var format24 = SystemTimeFormat.FromCulture(CultureInfo.GetCultureInfo("ru-RU"));
        var utility = MacTrayMenuModelBuilder.BuildUtilityMenuItems(settings, state, now, tz, format24);
        Assert.Contains("Ящики (5)", utility[0].Label, StringComparison.Ordinal);
        Assert.NotNull(utility[0].Children);
        Assert.Equal(4, utility[0].Children!.Count);

        var indexed = MacTrayMenuModelBuilder.IndexNodes(utility);
        Assert.Contains(indexed.Values, n => n.ActionKind == MacMenuActionKind.CheckNow && n.Enabled);
        Assert.Contains(indexed.Values, n => n.ActionKind == MacMenuActionKind.ManageMailboxes);
        Assert.Contains(indexed.Values, n => n.ActionKind == MacMenuActionKind.ToggleNotifications && n.IsChecked);
        Assert.Contains(indexed.Values, n => n.ActionKind == MacMenuActionKind.ResumeNotifications && n.Label.Contains("11:00", StringComparison.Ordinal));
        Assert.Contains(indexed.Values, n => n.ActionKind == MacMenuActionKind.PauseNotificationsOneHour);
        Assert.Contains(indexed.Values, n => n.ActionKind == MacMenuActionKind.PauseNotificationsUntilMorning);
        Assert.Contains(indexed.Values, n => n.ActionKind == MacMenuActionKind.ToggleAutoStart && n.IsChecked);
        Assert.Contains(indexed.Values, n => n.ActionKind == MacMenuActionKind.SetLanguage && n.ActionArg == AppLanguages.Russian && n.IsChecked);
        Assert.Contains(indexed.Values, n => n.ActionKind == MacMenuActionKind.SetSkin && n.ActionArg == nameof(AppSkin.Dark) && n.IsChecked);
        Assert.Contains(indexed.Values, n => n.ActionKind == MacMenuActionKind.Exit);

        // Expired pause hides Resume alerts item.
        var expiredUtility = MacTrayMenuModelBuilder.BuildUtilityMenuItems(settings, state, now.AddHours(2), tz);
        Assert.DoesNotContain(MacTrayMenuModelBuilder.IndexNodes(expiredUtility).Values, n => n.ActionKind == MacMenuActionKind.ResumeNotifications);

        // Menu metrics scale monotonically across Small < Medium < Large.
        var small = MacTrayMenuModelBuilder.GetMenuMetrics(TrayMenuSizes.Small);
        var medium = MacTrayMenuModelBuilder.GetMenuMetrics(TrayMenuSizes.Medium);
        var large = MacTrayMenuModelBuilder.GetMenuMetrics(TrayMenuSizes.Large);
        Assert.True(small.FontSizePt < medium.FontSizePt && medium.FontSizePt < large.FontSizePt);
        Assert.True(small.IconPointSize < medium.IconPointSize && medium.IconPointSize < large.IconPointSize);
    }

    [Fact]
    public void MacMainWindow_BuildReceiveScript_SafelyEscapesJsonAndHtmlTerminators()
    {
        var rawJson = "{\"type\":\"stateChanged\",\"text\":\"line1\\n</script>\u2028\u2029'\\\"\\\\\"}";
        var script = MacMainWindow.BuildReceiveScript(rawJson);

        Assert.StartsWith("window.__mailCheckerReceive?.(\"", script, StringComparison.Ordinal);
        Assert.EndsWith("\");", script, StringComparison.Ordinal);
        Assert.DoesNotContain("</script>", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2028", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\u2029", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WebViewBridge_ReportsMacOsCapabilitiesAndEnforcesMacSchemeOrigin()
    {
        Assert.True(EmbeddedWebAssets.IsAllowedDocumentNavigation(EmbeddedWebAssets.MacEntryUrl, EmbeddedWebAssets.MacScheme));
        Assert.True(EmbeddedWebAssets.IsTrustedIpcSource(EmbeddedWebAssets.MacEntryUrl, EmbeddedWebAssets.MacScheme));
        Assert.False(EmbeddedWebAssets.IsTrustedIpcSource("https://app.mailchecker.local/index.html", EmbeddedWebAssets.MacScheme));
        Assert.False(EmbeddedWebAssets.IsTrustedIpcSource("file:///Applications/Mail%20Checker.app", EmbeddedWebAssets.MacScheme));

        var creds = new InMemoryCredentialStore();
        var settings = new AppSettings { Language = AppLanguages.English };
        await using var coordinator = new MailMonitorCoordinator(new SyntheticImapClientFactory(), creds, idleEventDebounce: TimeSpan.Zero);

        var outgoing = new List<string>();
        var quitCalls = 0;
        using var bridge = new WebViewBridge(
            initialSettings: settings,
            initialState: coordinator.CurrentState,
            credentialStore: creds,
            webLauncher: new StubWebLauncher(),
            coordinator: coordinator,
            logger: NullAppLogger.Instance,
            onSettingsCommitted: (next, _, _) => settings = next.Clone(),
            onHideWindow: () => { },
            postJsonToUi: outgoing.Add,
            hostCapabilities: new WebViewHostCapabilities("macos", TrayAvailable: true, CanExitFromWindow: true),
            onQuitApplication: () => quitCalls++);

        await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
        using var boot = JsonDocument.Parse(Assert.Single(outgoing));
        var host = boot.RootElement.GetProperty("payload").GetProperty("host");
        Assert.Equal("macos", host.GetProperty("platform").GetString());
        Assert.True(host.GetProperty("trayAvailable").GetBoolean());
        Assert.True(host.GetProperty("canExitFromWindow").GetBoolean());

        await bridge.HandleIncomingMessageAsync("""{"type":"quitApplication"}""");
        Assert.Equal(1, quitCalls);
    }

    private sealed class StubWebLauncher : IWebLauncher
    {
        public bool TryOpen(string? url, out string? errorMessage)
        {
            errorMessage = null;
            return true;
        }
    }

    private static (int R, int G, int B, int A) GetPixel(byte[] rgba, int size, int x, int y)
    {
        var i = (y * size + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]);
    }

    private static bool ContainsColor(byte[] rgba, byte targetR, byte targetG, byte targetB)
    {
        for (var i = 0; i < rgba.Length; i += 4)
        {
            if (rgba[i + 3] < 200)
            {
                continue;
            }

            if (rgba[i] == targetR && rgba[i + 1] == targetG && rgba[i + 2] == targetB)
            {
                return true;
            }
        }

        return false;
    }
}
