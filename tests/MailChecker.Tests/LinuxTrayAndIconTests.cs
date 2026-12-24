using System.Buffers.Binary;
using MailChecker.Core.Icons;
using System.Globalization;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Linux.UI;
using Xunit;

namespace MailChecker.Tests;

public sealed class LinuxTrayAndIconTests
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

    [Theory]
    [InlineData("ubuntu:GNOME", true)]
    [InlineData("GNOME", true)]
    [InlineData("Unity", true)]
    [InlineData("Budgie:GNOME", true)]
    [InlineData("Pantheon", true)]
    [InlineData("KDE", false)]
    [InlineData("XFCE", false)]
    [InlineData("sway", false)]
    [InlineData("Hyprland", false)]
    [InlineData(null, false)]
    public void TrayMenuModelBuilder_AdaptsDbusMenuLayoutToDesktopEnvironment(string? desktop, bool expectTopMailboxes)
    {
        Assert.Equal(expectTopMailboxes, TrayMenuModelBuilder.ShouldEmbedMailboxesAtTopOfDbusMenu(desktop));
    }

    [Theory]
    [InlineData(14)]
    [InlineData(16)]
    [InlineData(18)]
    [InlineData(36)]
    public void MenuLogos_AreDistinctAndDimWhenDisabled(int size)
    {
        var logos = new HashSet<string>();
        foreach (var preset in ProviderPresets.GetAll(null))
        {
            var logo = ProviderMenuIcon.ReadRgba(preset.Id, true, size);
            var disabled = ProviderMenuIcon.ReadRgba(preset.Id, false, size);
            Assert.Equal(size * size * 4, logo.Length);
            Assert.True(logos.Add(Convert.ToHexString(logo)));
            Assert.True(logo.Where((_, i) => i % 4 == 3).Sum(a => a) >
                        disabled.Where((_, i) => i % 4 == 3).Sum(a => a));
        }
    }

    [Fact]
    public void TrayMenuModelBuilder_MiddleClickSelectsFirstEnabledUnreadMailboxWithWebmailUrl()
    {
        var state = CreateSampleState();
        var target = TrayMenuModelBuilder.FindMiddleClickMailbox(state);

        Assert.NotNull(target);
        Assert.Equal("m-target", target!.MailboxId);
        Assert.Equal("https://mail.yandex.ru/?uid=12345#inbox", target.WebmailUrl);

        var allRead = state with
        {
            TotalUnread = 0,
            Mailboxes = state.Mailboxes.Select(m => m with { UnreadCount = 0 }).ToList()
        };
        Assert.Null(TrayMenuModelBuilder.FindMiddleClickMailbox(allRead));
    }

    [Fact]
    public void TrayMenuModelBuilder_BuildsGnomeAndKdeDbusMenusWithAllActions()
    {
        var settings = new AppSettings
        {
            Language = AppLanguages.Russian,
            Skin = AppSkin.White,
            TrayMenuSize = TrayMenuSizes.Medium,
            SoundEnabled = true,
            SystemNotificationsEnabled = false,
            LaunchOnStartup = true
        };
        var state = CreateSampleState();

        // GNOME layout: mailboxes directly at top, then separator, then service actions.
        var gnomeRoot = TrayMenuModelBuilder.BuildDbusMenuRoot(settings, state, embedMailboxesAtTop: true);
        Assert.NotNull(gnomeRoot.Children);
        Assert.Equal(TrayMenuActionKind.OpenMailbox, gnomeRoot.Children![0].ActionKind);
        Assert.Equal("m-zero", gnomeRoot.Children[0].ActionArg);
        Assert.Contains(gnomeRoot.Children, n => n.ActionKind == TrayMenuActionKind.CheckNow && n.Enabled);
        Assert.Contains(gnomeRoot.Children, n => n.ActionKind == TrayMenuActionKind.ManageMailboxes);
        Assert.Contains(gnomeRoot.Children, n => n.ActionKind == TrayMenuActionKind.ToggleNotifications && n.IsChecked);
        Assert.Contains(gnomeRoot.Children, n => n.ActionKind == TrayMenuActionKind.ToggleAutoStart && n.IsChecked);
        var themes = gnomeRoot.Children.Single(n => n.Label == "Тема").Children!;
        Assert.Equal(new[] { "Чёрная", "Белая", "Тёмная" }, themes.Select(n => n.Label));
        Assert.Equal("White", Assert.Single(themes, n => n.IsChecked).ActionArg);
        Assert.Contains(gnomeRoot.Children, n => n.ActionKind == TrayMenuActionKind.Exit);

        // KDE/XFCE layout: Mailboxes submenu fallback + top-level service actions.
        var kdeRoot = TrayMenuModelBuilder.BuildDbusMenuRoot(settings, state, embedMailboxesAtTop: false);
        Assert.NotNull(kdeRoot.Children);
        var mailboxesSubmenu = kdeRoot.Children![0];
        Assert.NotNull(mailboxesSubmenu.Children);
        Assert.Equal(4, mailboxesSubmenu.Children!.Count);
        Assert.Contains("Ящики (5)", mailboxesSubmenu.Label, StringComparison.Ordinal);

        var indexed = TrayMenuModelBuilder.IndexNodes(kdeRoot);
        Assert.Contains(indexed.Values, n => n.ActionKind == TrayMenuActionKind.SetLanguage && n.ActionArg == AppLanguages.Russian && n.IsChecked);
    }

    [Fact]
    public void TrayMenuModelBuilder_IncludesPauseSubmenuAndResumeItemWhenPaused_InEnAndRu()
    {
        var tz = TimeZoneInfo.CreateCustomTimeZone("TestUtc", TimeSpan.Zero, "UTC", "UTC");
        var format24 = SystemTimeFormat.FromCulture(CultureInfo.GetCultureInfo("ru-RU"));
        var now = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var state = CreateSampleState();

        var unpausedSettings = new AppSettings { Language = AppLanguages.English };
        var unpausedItems = TrayMenuModelBuilder.BuildServiceMenuItems(unpausedSettings, state, now, tz, format24);
        Assert.DoesNotContain(unpausedItems, n => n.ActionKind == TrayMenuActionKind.ResumeNotifications);
        var pauseSubmenu = Assert.Single(unpausedItems, n => n.Label == AppStrings.TrayMenuPauseAlerts(AppLanguages.English));
        Assert.NotNull(pauseSubmenu.Children);
        Assert.Contains(pauseSubmenu.Children!, c => c.ActionKind == TrayMenuActionKind.PauseNotificationsOneHour);
        Assert.Contains(pauseSubmenu.Children!, c => c.ActionKind == TrayMenuActionKind.PauseNotificationsUntilMorning);

        var pausedEn = new AppSettings
        {
            Language = AppLanguages.English,
            NotificationsPausedUntilUtc = now.AddHours(1)
        };
        var pausedEnItems = TrayMenuModelBuilder.BuildServiceMenuItems(pausedEn, state, now, tz, format24);
        var resumeEn = Assert.Single(pausedEnItems, n => n.ActionKind == TrayMenuActionKind.ResumeNotifications);
        Assert.Contains("11:00", resumeEn.Label, StringComparison.Ordinal);

        var pausedRu = new AppSettings
        {
            Language = AppLanguages.Russian,
            NotificationsPausedUntilUtc = new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.Zero)
        };
        var pausedRuItems = TrayMenuModelBuilder.BuildServiceMenuItems(pausedRu, state, now, tz, format24);
        var resumeRu = Assert.Single(pausedRuItems, n => n.ActionKind == TrayMenuActionKind.ResumeNotifications);
        Assert.Contains("завтра 08:00", resumeRu.Label, StringComparison.Ordinal);

        // Expired pause does not show the Resume item.
        var expiredItems = TrayMenuModelBuilder.BuildServiceMenuItems(pausedEn, state, now.AddHours(2), tz, format24);
        Assert.DoesNotContain(expiredItems, n => n.ActionKind == TrayMenuActionKind.ResumeNotifications);
    }

    [Fact]
    public void LinuxIconRenderer_RendersTransparentBirdErrorAndUnreadDotsIndependently()
    {
        var idleRgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 0, hasErrors: false, isChecking: false, size: 32);
        var unread1Rgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 1, hasErrors: false, isChecking: false, size: 32);
        var unread9Rgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 9, hasErrors: false, isChecking: false, size: 32);
        var unread10Rgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 10, hasErrors: false, isChecking: false, size: 32);
        var unread42Rgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 42, hasErrors: false, isChecking: false, size: 32);
        var errorOnlyRgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 0, hasErrors: true, isChecking: false, size: 32);
        var errorOrangeDotRgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 5, hasErrors: true, isChecking: false, size: 32);
        var errorRedDotRgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 12, hasErrors: true, isChecking: false, size: 32);
        var checkingUnreadRgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 3, hasErrors: false, isChecking: true, size: 32);

        Assert.Equal(32 * 32 * 4, idleRgba.Length);
        Assert.Equal(BirdIcon.RenderTrayRgba(0, hasErrors: false, isChecking: false, size: 32), idleRgba);

        // No digits on the tray icon: counts within the same dot tier produce identical pixels.
        Assert.Equal(unread1Rgba, unread9Rgba);
        Assert.Equal(unread10Rgba, unread42Rgba);

        // Transparent canvas background and transparent gaps between origami folds.
        Assert.Equal(0, GetPixel(idleRgba, 32, 0, 0).A);
        Assert.Equal(0, GetPixel(idleRgba, 32, 18, 8).A);

        // Idle: white bird, no dot in bottom-right corner, no orange or red pixels.
        Assert.Equal((255, 255, 255, 255), GetPixel(idleRgba, 32, 10, 10));
        Assert.False(HasOpaquePixelInRegion(idleRgba, 32, 21, 21, 31, 31));
        Assert.False(ContainsColor(idleRgba, 251, 140, 0));
        Assert.False(ContainsColor(idleRgba, 239, 68, 68));

        // 1–9 unread without error: white bird + orange bottom-right dot, no red pixels.
        Assert.Equal((255, 255, 255, 255), GetPixel(unread1Rgba, 32, 10, 10));
        Assert.Equal((251, 140, 0, 255), GetPixel(unread1Rgba, 32, 26, 26));
        Assert.False(ContainsColor(unread1Rgba, 239, 68, 68));

        // 10+ unread without error: white bird + red bottom-right dot, no orange pixels.
        Assert.Equal((255, 255, 255, 255), GetPixel(unread10Rgba, 32, 10, 10));
        Assert.Equal((239, 68, 68, 255), GetPixel(unread10Rgba, 32, 26, 26));
        Assert.False(ContainsColor(unread10Rgba, 251, 140, 0));

        // Error without unread: red bird, no dot, no white or orange pixels.
        Assert.Equal((239, 68, 68, 255), GetPixel(errorOnlyRgba, 32, 10, 10));
        Assert.False(HasOpaquePixelInRegion(errorOnlyRgba, 32, 21, 21, 31, 31));
        Assert.False(ContainsColor(errorOnlyRgba, 255, 255, 255));
        Assert.False(ContainsColor(errorOnlyRgba, 251, 140, 0));

        // Error is independent of the unread dot: red bird + orange dot (1–9) and red bird + red dot (10+).
        Assert.Equal((239, 68, 68, 255), GetPixel(errorOrangeDotRgba, 32, 10, 10));
        Assert.Equal((251, 140, 0, 255), GetPixel(errorOrangeDotRgba, 32, 26, 26));
        Assert.Equal((239, 68, 68, 255), GetPixel(errorRedDotRgba, 32, 10, 10));
        Assert.Equal((239, 68, 68, 255), GetPixel(errorRedDotRgba, 32, 26, 26));

        // Checking state dims the white bird softly while keeping the dot full opacity.
        var checkingBird = GetPixel(checkingUnreadRgba, 32, 10, 10);
        Assert.Equal((255, 255, 255), (checkingBird.R, checkingBird.G, checkingBird.B));
        Assert.InRange(checkingBird.A, 150, 220);
        Assert.Equal((251, 140, 0, 255), GetPixel(checkingUnreadRgba, 32, 26, 26));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(22)]
    [InlineData(24)]
    [InlineData(32)]
    [InlineData(40)]
    [InlineData(48)]
    [InlineData(64)]
    public void BirdIcon_RendersAllTraySizesWithTransparentBackground(int size)
    {
        var rgba = BirdIcon.RenderTrayRgba(totalUnread: 4, hasErrors: false, isChecking: false, size: size);

        Assert.Equal(size * size * 4, rgba.Length);
        Assert.Equal(0, GetPixel(rgba, size, 0, 0).A);
        Assert.True(ContainsColor(rgba, 255, 255, 255));
        Assert.True(ContainsColor(rgba, 251, 140, 0));
    }

    [Fact]
    public void LinuxIconRenderer_ProvidesAppIconArgbConversionAndValidPng()
    {
        var appIconRgba = LinuxIconRenderer.RenderAppIconRgba();
        Assert.Equal(BirdIcon.AppIconSize * BirdIcon.AppIconSize * 4, appIconRgba.Length);
        Assert.Equal(BirdIcon.ReadAppIconRgba(), appIconRgba);
        Assert.Equal(0, GetPixel(appIconRgba, BirdIcon.AppIconSize, 0, 0).A);
        Assert.Equal((0, 0, 0, 255), GetPixel(appIconRgba, BirdIcon.AppIconSize, 10, 10));

        // ARGB network-byte-order conversion swaps [R, G, B, A] -> [A, R, G, B].
        var sampleRgba = new byte[] { 10, 20, 30, 255, 100, 150, 200, 128 };
        var argb = LinuxIconRenderer.RgbaToArgbNetworkOrder(sampleRgba);
        Assert.Equal(new byte[] { 255, 10, 20, 30, 128, 100, 150, 200 }, argb);

        // PNG encoder writes valid signature, IHDR with exact dimensions, and IEND trailer.
        var logoRgba = ProviderMenuIcon.ReadRgba("gmail", enabled: true, size: 16);
        var png = LinuxIconRenderer.EncodePng(logoRgba, 16, 16);
        Assert.True(png.Length > 45);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, png[..8]);
        Assert.Equal("IHDR", System.Text.Encoding.ASCII.GetString(png, 12, 4));
        Assert.Equal(16, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal(16, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
        Assert.Equal("IEND", System.Text.Encoding.ASCII.GetString(png, png.Length - 8, 4));
    }

    [Fact]
    public void StatusNotifierRegistrationState_WatcherBeforeNameAcquired_RegistersOnceAndRequiresRealHost()
    {
        var state = new StatusNotifierRegistrationState("org.kde.StatusNotifierItem-42-1", "/StatusNotifierItem");

        // Watcher appears before bus name ownership resolves -> must NOT register yet and must NOT claim available.
        var (arg1, gen1, avail1) = state.OnWatcherAppeared();
        Assert.Null(arg1);
        Assert.Null(avail1);
        Assert.False(state.IsAvailable);

        // Bus name acquired -> sends a SINGLE registration using the well-known service name.
        var (arg2, gen2) = state.OnBusNameAcquired();
        Assert.Equal("org.kde.StatusNotifierItem-42-1", arg2);
        Assert.Equal(gen1, gen2);
        Assert.False(state.IsAvailable);

        // Registration fails -> never claims tray available.
        var (queryOnFail, availOnFail) = state.OnRegisterCompleted(gen2, succeeded: false);
        Assert.False(queryOnFail);
        Assert.Null(availOnFail);
        Assert.False(state.IsAvailable);

        // Watcher restarts -> single new registration with incremented generation.
        Assert.Null(state.OnWatcherVanished());
        var (arg3, gen3, _) = state.OnWatcherAppeared();
        Assert.Equal("org.kde.StatusNotifierItem-42-1", arg3);
        Assert.True(gen3 > gen2);

        // Stale reply from old generation is ignored.
        var (staleQuery, staleAvail) = state.OnRegisterCompleted(gen2, succeeded: true);
        Assert.False(staleQuery);
        Assert.Null(staleAvail);

        // Current registration succeeds, but watcher reports IsStatusNotifierHostRegistered == false.
        var (shouldQuery, availBeforeHost) = state.OnRegisterCompleted(gen3, succeeded: true);
        Assert.True(shouldQuery);
        Assert.Null(availBeforeHost);
        Assert.Null(state.OnHostRegisteredPropertyResult(gen3, isHostRegistered: false));
        Assert.False(state.IsAvailable);

        // Host later attaches -> flips to available.
        Assert.Equal(true, state.OnHostRegisteredSignal());
        Assert.True(state.IsAvailable);

        // Watcher vanishes -> flips back to unavailable.
        Assert.Equal(false, state.OnWatcherVanished());
        Assert.False(state.IsAvailable);
    }

    [Fact]
    public void StatusNotifierRegistrationState_NameLostFallsBackToObjectPath_AndMinimalWatcherFallsBackToAvailable()
    {
        var state = new StatusNotifierRegistrationState("org.kde.StatusNotifierItem-42-1", "/StatusNotifierItem");

        var (argBefore, _, _) = state.OnWatcherAppeared();
        Assert.Null(argBefore);

        var (argAfterLost, gen) = state.OnBusNameLost();
        Assert.Equal("/StatusNotifierItem", argAfterLost);

        var (shouldQuery, _) = state.OnRegisterCompleted(gen, succeeded: true);
        Assert.True(shouldQuery);

        // Properties.Get failure (null) falls back to trusting successful registration.
        Assert.Equal(true, state.OnHostRegisteredPropertyResult(gen, isHostRegistered: null));
        Assert.True(state.IsAvailable);
    }

    private static (int R, int G, int B, int A) GetPixel(byte[] rgba, int size, int x, int y)
    {
        var i = (y * size + x) * 4;
        return (rgba[i], rgba[i + 1], rgba[i + 2], rgba[i + 3]);
    }

    private static bool HasOpaquePixelInRegion(byte[] rgba, int size, int x0, int y0, int x1, int y1)
    {
        for (var y = y0; y <= y1; y++)
        {
            for (var x = x0; x <= x1; x++)
            {
                if (GetPixel(rgba, size, x, y).A > 0)
                {
                    return true;
                }
            }
        }

        return false;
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
