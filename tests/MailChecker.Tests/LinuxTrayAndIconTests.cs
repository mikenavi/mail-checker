using System.Buffers.Binary;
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
            LightTheme = true,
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
        Assert.Contains(gnomeRoot.Children, n => n.ActionKind == TrayMenuActionKind.ToggleLightTheme && n.IsChecked);
        Assert.Contains(gnomeRoot.Children, n => n.ActionKind == TrayMenuActionKind.Exit);

        // KDE/XFCE layout: Mailboxes submenu fallback + top-level service actions.
        var kdeRoot = TrayMenuModelBuilder.BuildDbusMenuRoot(settings, state, embedMailboxesAtTop: false);
        Assert.NotNull(kdeRoot.Children);
        var mailboxesSubmenu = kdeRoot.Children![0];
        Assert.NotNull(mailboxesSubmenu.Children);
        Assert.Equal(4, mailboxesSubmenu.Children!.Count);
        Assert.Contains("Ящики (5)", mailboxesSubmenu.Label, StringComparison.Ordinal);

        var indexed = TrayMenuModelBuilder.IndexNodes(kdeRoot);
        Assert.Contains(indexed.Values, n => n.ActionKind == TrayMenuActionKind.SetMenuSize && n.ActionArg == TrayMenuSizes.Medium && n.IsChecked);
        Assert.Contains(indexed.Values, n => n.ActionKind == TrayMenuActionKind.SetLanguage && n.ActionArg == AppLanguages.Russian && n.IsChecked);
    }

    [Fact]
    public void LinuxIconRenderer_RendersUnreadBadgeErrorDotArgbAndValidPng()
    {
        var idleRgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 0, hasErrors: false, isChecking: false, size: 32);
        var unreadRgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 12, hasErrors: false, isChecking: false, size: 32);
        var errorRgba = LinuxIconRenderer.RenderTrayIconRgba(totalUnread: 0, hasErrors: true, isChecking: false, size: 32);

        Assert.Equal(32 * 32 * 4, idleRgba.Length);
        Assert.Equal(32 * 32 * 4, unreadRgba.Length);
        Assert.Equal(32 * 32 * 4, errorRgba.Length);

        // Unread icon must contain prominent red badge pixels (#DC2626), idle must not.
        Assert.False(ContainsColorNear(idleRgba, 220, 38, 38, tolerance: 25));
        Assert.True(ContainsColorNear(unreadRgba, 220, 38, 38, tolerance: 25));

        // Error icon without unread count must contain amber warning dot pixels (#F59E0B).
        Assert.True(ContainsColorNear(errorRgba, 245, 158, 11, tolerance: 25));

        // ARGB network-byte-order conversion swaps [R, G, B, A] -> [A, R, G, B].
        var sampleRgba = new byte[] { 10, 20, 30, 255, 100, 150, 200, 128 };
        var argb = LinuxIconRenderer.RgbaToArgbNetworkOrder(sampleRgba);
        Assert.Equal(new byte[] { 255, 10, 20, 30, 128, 100, 150, 200 }, argb);

        // PNG encoder writes valid signature, IHDR with exact dimensions, and IEND trailer.
        var dotRgba = LinuxIconRenderer.RenderMenuDotRgba("#D93025", enabled: true, isError: false, size: 16);
        var png = LinuxIconRenderer.EncodePng(dotRgba, 16, 16);
        Assert.True(png.Length > 45);
        Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, png[..8]);
        Assert.Equal("IHDR", System.Text.Encoding.ASCII.GetString(png, 12, 4));
        Assert.Equal(16, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16, 4)));
        Assert.Equal(16, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20, 4)));
        Assert.Equal("IEND", System.Text.Encoding.ASCII.GetString(png, png.Length - 8, 4));
    }

    private static bool ContainsColorNear(byte[] rgba, byte targetR, byte targetG, byte targetB, int tolerance)
    {
        for (var i = 0; i < rgba.Length; i += 4)
        {
            if (rgba[i + 3] < 200)
            {
                continue;
            }

            if (Math.Abs(rgba[i] - targetR) <= tolerance &&
                Math.Abs(rgba[i + 1] - targetG) <= tolerance &&
                Math.Abs(rgba[i + 2] - targetB) <= tolerance)
            {
                return true;
            }
        }

        return false;
    }
}
