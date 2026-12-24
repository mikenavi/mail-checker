using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Services;

namespace MailChecker.Mac.UI;

public enum MacMenuActionKind
{
    None = 0,
    OpenMailbox = 1,
    AddFirstMailbox = 2,
    CheckNow = 3,
    ManageMailboxes = 4,
    ToggleNotifications = 5,
    ToggleAutoStart = 6,
    SetLanguage = 8,
    SetSkin = 9,
    Exit = 10,
    PauseNotificationsOneHour = 11,
    PauseNotificationsUntilMorning = 12,
    ResumeNotifications = 13
}

public sealed record MacMenuNode(
    int Id,
    string Label,
    bool IsSeparator = false,
    bool Enabled = true,
    bool IsChecked = false,
    MacMenuActionKind ActionKind = MacMenuActionKind.None,
    string? ActionArg = null,
    string? CountBadge = null,
    string? PresetId = null,
    bool IsMailboxEnabled = true,
    bool IsError = false,
    bool IsUnreadHighlight = false,
    IReadOnlyList<MacMenuNode>? Children = null);

public readonly record struct MacMenuVisualMetrics(
    double FontSizePt,
    double IconPointSize);

/// <summary>
/// Pure, testable builder for macOS menu bar menus (left-click mailbox list, right/Ctrl-click
/// utility menu with Mailboxes submenu fallback, middle-click first unread target, and
/// macOS typography/icon scaling for Small / Medium / Large tray menu sizes).
/// </summary>
public static class MacTrayMenuModelBuilder
{
    public static MacMenuVisualMetrics GetMenuMetrics(string? trayMenuSize) =>
        TrayMenuSizes.Normalize(trayMenuSize) switch
        {
            TrayMenuSizes.Medium => new MacMenuVisualMetrics(FontSizePt: 13.0, IconPointSize: 16.0),
            TrayMenuSizes.Large => new MacMenuVisualMetrics(FontSizePt: 14.5, IconPointSize: 18.0),
            _ => new MacMenuVisualMetrics(FontSizePt: 12.0, IconPointSize: 14.0)
        };

    public static MailboxSnapshot? FindMiddleClickMailbox(AggregatedMailState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        return state.Mailboxes.FirstOrDefault(m =>
            m.Enabled &&
            (m.UnreadCount ?? 0) > 0 &&
            !string.IsNullOrWhiteSpace(m.WebmailUrl));
    }

    public static string FormatMenuCount(MailboxSnapshot mailbox, string language)
    {
        if (!mailbox.Enabled)
        {
            return AppStrings.TrayCountOff(language);
        }

        if (mailbox.HasError)
        {
            return mailbox.UnreadCount.HasValue ? $"{mailbox.UnreadCount} (!)" : AppStrings.TrayCountError(language);
        }

        if (mailbox.State == MailboxConnectionState.Reconnecting)
        {
            return mailbox.UnreadCount is > 0 ? $"{mailbox.UnreadCount} …" : "…";
        }

        if (mailbox.State == MailboxConnectionState.Pending)
        {
            return "…";
        }

        return mailbox.UnreadCount is > 0 ? mailbox.UnreadCount.Value.ToString() : string.Empty;
    }

    public static IReadOnlyList<MacMenuNode> BuildMailboxPopupItems(AggregatedMailState state, string language)
    {
        ArgumentNullException.ThrowIfNull(state);
        var nextId = 1;
        return BuildMailboxItems(state, language, ref nextId);
    }

    public static IReadOnlyList<MacMenuNode> BuildUtilityMenuItems(
        AppSettings settings,
        AggregatedMailState state,
        DateTimeOffset? nowUtc = null,
        TimeZoneInfo? localTimeZone = null,
        SystemTimeFormatInfo? timeFormat = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(state);

        var lang = AppLanguages.Normalize(settings.Language);
        var nextId = 100;
        var items = new List<MacMenuNode>();

        // Include a Mailboxes submenu inside the right/Ctrl-click utility menu so single-gesture
        // users can always reach mailboxes from either menu.
        var mailboxChildren = BuildMailboxItems(state, lang, ref nextId);
        var mailboxesTitle = state.TotalUnread > 0
            ? $"{AppStrings.TrayMenuMailboxes(lang)} ({state.TotalUnread})"
            : AppStrings.TrayMenuMailboxes(lang);
        items.Add(new MacMenuNode(
            Id: nextId++,
            Label: mailboxesTitle,
            Children: mailboxChildren));
        items.Add(new MacMenuNode(nextId++, string.Empty, IsSeparator: true));

        items.Add(new MacMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuCheckNow(lang),
            Enabled: state.ActiveMailboxCount > 0,
            ActionKind: MacMenuActionKind.CheckNow));

        items.Add(new MacMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuManageMailboxes(lang),
            ActionKind: MacMenuActionKind.ManageMailboxes));

        items.Add(new MacMenuNode(nextId++, string.Empty, IsSeparator: true));

        items.Add(new MacMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuSoundAndNotifications(lang),
            IsChecked: settings.SoundEnabled || settings.SystemNotificationsEnabled,
            ActionKind: MacMenuActionKind.ToggleNotifications));

        var effectiveNow = nowUtc ?? DateTimeOffset.UtcNow;
        var activePause = NotificationPauseSchedule.NormalizeActive(settings.NotificationsPausedUntilUtc, effectiveNow);
        if (activePause.HasValue)
        {
            var formattedUntil = NotificationPauseSchedule.FormatUntil(activePause.Value, effectiveNow, lang, localTimeZone, timeFormat);
            items.Add(new MacMenuNode(
                Id: nextId++,
                Label: AppStrings.TrayMenuResumeAlerts(formattedUntil, lang),
                ActionKind: MacMenuActionKind.ResumeNotifications));
        }

        items.Add(new MacMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuPauseAlerts(lang),
            Children:
            [
                new MacMenuNode(
                    Id: nextId++,
                    Label: AppStrings.TrayMenuPauseOneHour(lang),
                    ActionKind: MacMenuActionKind.PauseNotificationsOneHour),
                new MacMenuNode(
                    Id: nextId++,
                    Label: AppStrings.TrayMenuPauseUntilMorning(lang, timeFormat),
                    ActionKind: MacMenuActionKind.PauseNotificationsUntilMorning)
            ]));

        items.Add(new MacMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuLaunchOnStartup(lang),
            IsChecked: settings.LaunchOnStartup,
            ActionKind: MacMenuActionKind.ToggleAutoStart));

        items.Add(new MacMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuLanguage(lang),
            Children:
            [
                new MacMenuNode(
                    Id: nextId++,
                    Label: AppStrings.LanguageNativeName(AppLanguages.English),
                    IsChecked: string.Equals(lang, AppLanguages.English, StringComparison.OrdinalIgnoreCase),
                    ActionKind: MacMenuActionKind.SetLanguage,
                    ActionArg: AppLanguages.English),
                new MacMenuNode(
                    Id: nextId++,
                    Label: AppStrings.LanguageNativeName(AppLanguages.Russian),
                    IsChecked: string.Equals(lang, AppLanguages.Russian, StringComparison.OrdinalIgnoreCase),
                    ActionKind: MacMenuActionKind.SetLanguage,
                    ActionArg: AppLanguages.Russian)
            ]));

        var skins = new List<MacMenuNode>();
        foreach (var skin in Enum.GetValues<AppSkin>())
        {
            skins.Add(new MacMenuNode(
                Id: nextId++,
                Label: AppStrings.SkinName(skin, lang),
                IsChecked: settings.Skin == skin,
                ActionKind: MacMenuActionKind.SetSkin,
                ActionArg: skin.ToString()));
        }
        items.Add(new MacMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuTheme(lang),
            Children: skins));

        items.Add(new MacMenuNode(nextId++, string.Empty, IsSeparator: true));

        items.Add(new MacMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuExit(lang),
            ActionKind: MacMenuActionKind.Exit));

        return items;
    }

    public static Dictionary<int, MacMenuNode> IndexNodes(IEnumerable<MacMenuNode> roots)
    {
        var index = new Dictionary<int, MacMenuNode>();
        foreach (var node in roots)
        {
            Visit(node, index);
        }

        return index;

        static void Visit(MacMenuNode node, Dictionary<int, MacMenuNode> map)
        {
            map[node.Id] = node;
            if (node.Children is null)
            {
                return;
            }

            foreach (var child in node.Children)
            {
                Visit(child, map);
            }
        }
    }

    private static List<MacMenuNode> BuildMailboxItems(AggregatedMailState state, string language, ref int nextId)
    {
        var items = new List<MacMenuNode>();

        if (state.Mailboxes.Count == 0)
        {
            items.Add(new MacMenuNode(
                Id: nextId++,
                Label: AppStrings.TrayAddFirstMailbox(language),
                ActionKind: MacMenuActionKind.AddFirstMailbox));
            return items;
        }

        foreach (var mailbox in state.Mailboxes)
        {
            var mutedSuffix = mailbox.NotificationsEnabled ? string.Empty : AppStrings.TrayMutedSuffix(language);
            var countBadge = FormatMenuCount(mailbox, language);
            items.Add(new MacMenuNode(
                Id: nextId++,
                Label: $"{mailbox.DisplayName}{mutedSuffix}",
                ActionKind: MacMenuActionKind.OpenMailbox,
                ActionArg: mailbox.MailboxId,
                CountBadge: string.IsNullOrEmpty(countBadge) ? null : countBadge,
                PresetId: mailbox.PresetId,
                IsMailboxEnabled: mailbox.Enabled,
                IsError: mailbox.HasError,
                IsUnreadHighlight: (mailbox.UnreadCount ?? 0) > 0));
        }

        return items;
    }
}
