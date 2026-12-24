using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Services;

namespace MailChecker.Linux.UI;

public enum TrayMenuActionKind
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

public enum TrayMenuToggleType
{
    None = 0,
    Checkmark = 1,
    Radio = 2
}

public sealed record TrayMenuNode(
    int Id,
    string Label,
    bool IsSeparator = false,
    bool Enabled = true,
    TrayMenuToggleType ToggleType = TrayMenuToggleType.None,
    bool IsChecked = false,
    TrayMenuActionKind ActionKind = TrayMenuActionKind.None,
    string? ActionArg = null,
    string? CountBadge = null,
    string? PresetId = null,
    bool IsMailboxEnabled = true,
    bool IsError = false,
    bool IsUnreadHighlight = false,
    IReadOnlyList<TrayMenuNode>? Children = null);

/// <summary>
/// Pure, testable builder for Linux tray menus (mailbox popup, service menu, DBusMenu tree,
/// middle-click target resolution, and GNOME vs KDE/XFCE layout adaptation).
/// </summary>
public static class TrayMenuModelBuilder
{
    public const int RootMenuId = 0;

    /// <summary>
    /// On GNOME/Ubuntu/Unity/Pantheon/Budgie, AppIndicator extensions open the DBusMenu on every click
    /// instead of routing left-click to Activate(). Embedding mailboxes directly at the top of DBusMenu
    /// keeps one-click mailbox access available there.
    /// </summary>
    public static bool ShouldEmbedMailboxesAtTopOfDbusMenu(string? xdgCurrentDesktop)
    {
        if (string.IsNullOrWhiteSpace(xdgCurrentDesktop))
        {
            return false;
        }

        var tokens = xdgCurrentDesktop.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var token in tokens)
        {
            if (token.Contains("GNOME", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("Unity", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("Pantheon", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("Budgie", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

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

    public static IReadOnlyList<TrayMenuNode> BuildMailboxPopupItems(AggregatedMailState state, string language)
    {
        var nextId = 1;
        return BuildMailboxItems(state, language, ref nextId);
    }

    public static IReadOnlyList<TrayMenuNode> BuildServiceMenuItems(
        AppSettings settings,
        AggregatedMailState state,
        DateTimeOffset? nowUtc = null,
        TimeZoneInfo? localTimeZone = null,
        SystemTimeFormatInfo? timeFormat = null)
    {
        var nextId = 100;
        return BuildServiceItems(settings, state, includeMailboxesSubmenu: false, ref nextId, nowUtc, localTimeZone, timeFormat);
    }

    /// <summary>
    /// Builds the full com.canonical.dbusmenu root tree.
    /// When embedMailboxesAtTop is true (GNOME AppIndicator), mailboxes appear at the top followed by service commands.
    /// Otherwise (KDE/XFCE/Waybar where LMB triggers Activate()), service commands appear at top-level with a
    /// Mailboxes submenu as an always-accessible fallback.
    /// </summary>
    public static TrayMenuNode BuildDbusMenuRoot(
        AppSettings settings,
        AggregatedMailState state,
        bool embedMailboxesAtTop,
        DateTimeOffset? nowUtc = null,
        TimeZoneInfo? localTimeZone = null,
        SystemTimeFormatInfo? timeFormat = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(state);

        var nextId = 1;
        var items = new List<TrayMenuNode>();

        if (embedMailboxesAtTop)
        {
            items.AddRange(BuildMailboxItems(state, settings.Language, ref nextId));
            items.Add(new TrayMenuNode(nextId++, string.Empty, IsSeparator: true));
            items.AddRange(BuildServiceItems(settings, state, includeMailboxesSubmenu: false, ref nextId, nowUtc, localTimeZone, timeFormat));
        }
        else
        {
            items.AddRange(BuildServiceItems(settings, state, includeMailboxesSubmenu: true, ref nextId, nowUtc, localTimeZone, timeFormat));
        }

        return new TrayMenuNode(
            Id: RootMenuId,
            Label: string.Empty,
            Children: items);
    }

    public static Dictionary<int, TrayMenuNode> IndexNodes(TrayMenuNode root)
    {
        var index = new Dictionary<int, TrayMenuNode>();
        Visit(root, index);
        return index;

        static void Visit(TrayMenuNode node, Dictionary<int, TrayMenuNode> map)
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

    private static List<TrayMenuNode> BuildMailboxItems(AggregatedMailState state, string language, ref int nextId)
    {
        var items = new List<TrayMenuNode>();

        if (state.Mailboxes.Count == 0)
        {
            items.Add(new TrayMenuNode(
                Id: nextId++,
                Label: AppStrings.TrayAddFirstMailbox(language),
                ActionKind: TrayMenuActionKind.AddFirstMailbox));
            return items;
        }

        foreach (var mailbox in state.Mailboxes)
        {
            var mutedSuffix = mailbox.NotificationsEnabled ? string.Empty : AppStrings.TrayMutedSuffix(language);
            var countLabel = FormatMenuCount(mailbox, language);
            var displayLabel = string.IsNullOrEmpty(countLabel)
                ? $"{mailbox.DisplayName}{mutedSuffix}"
                : $"{mailbox.DisplayName}{mutedSuffix}  ({countLabel})";

            items.Add(new TrayMenuNode(
                Id: nextId++,
                Label: displayLabel,
                ActionKind: TrayMenuActionKind.OpenMailbox,
                ActionArg: mailbox.MailboxId,
                CountBadge: countLabel,
                PresetId: mailbox.PresetId,
                IsMailboxEnabled: mailbox.Enabled,
                IsError: mailbox.HasError,
                IsUnreadHighlight: (mailbox.UnreadCount ?? 0) > 0));
        }

        return items;
    }

    private static List<TrayMenuNode> BuildServiceItems(
        AppSettings settings,
        AggregatedMailState state,
        bool includeMailboxesSubmenu,
        ref int nextId,
        DateTimeOffset? nowUtc = null,
        TimeZoneInfo? localTimeZone = null,
        SystemTimeFormatInfo? timeFormat = null)
    {
        var lang = AppLanguages.Normalize(settings.Language);
        var items = new List<TrayMenuNode>();

        if (includeMailboxesSubmenu)
        {
            var mailboxChildren = BuildMailboxItems(state, lang, ref nextId);
            var mailboxesTitle = state.TotalUnread > 0
                ? $"{AppStrings.TrayMenuMailboxes(lang)} ({state.TotalUnread})"
                : AppStrings.TrayMenuMailboxes(lang);
            items.Add(new TrayMenuNode(
                Id: nextId++,
                Label: mailboxesTitle,
                Children: mailboxChildren));
            items.Add(new TrayMenuNode(nextId++, string.Empty, IsSeparator: true));
        }

        items.Add(new TrayMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuCheckNow(lang),
            Enabled: state.ActiveMailboxCount > 0,
            ActionKind: TrayMenuActionKind.CheckNow));

        items.Add(new TrayMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuManageMailboxes(lang),
            ActionKind: TrayMenuActionKind.ManageMailboxes));

        items.Add(new TrayMenuNode(nextId++, string.Empty, IsSeparator: true));

        items.Add(new TrayMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuSoundAndNotifications(lang),
            ToggleType: TrayMenuToggleType.Checkmark,
            IsChecked: settings.SoundEnabled || settings.SystemNotificationsEnabled,
            ActionKind: TrayMenuActionKind.ToggleNotifications));

        var effectiveNow = nowUtc ?? DateTimeOffset.UtcNow;
        var activePause = NotificationPauseSchedule.NormalizeActive(settings.NotificationsPausedUntilUtc, effectiveNow);
        if (activePause.HasValue)
        {
            var formattedUntil = NotificationPauseSchedule.FormatUntil(activePause.Value, effectiveNow, lang, localTimeZone, timeFormat);
            items.Add(new TrayMenuNode(
                Id: nextId++,
                Label: AppStrings.TrayMenuResumeAlerts(formattedUntil, lang),
                ActionKind: TrayMenuActionKind.ResumeNotifications));
        }

        var pauseChildren = new List<TrayMenuNode>
        {
            new(
                Id: nextId++,
                Label: AppStrings.TrayMenuPauseOneHour(lang),
                ActionKind: TrayMenuActionKind.PauseNotificationsOneHour),
            new(
                Id: nextId++,
                Label: AppStrings.TrayMenuPauseUntilMorning(lang, timeFormat),
                ActionKind: TrayMenuActionKind.PauseNotificationsUntilMorning)
        };
        items.Add(new TrayMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuPauseAlerts(lang),
            Children: pauseChildren));

        items.Add(new TrayMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuLaunchOnStartup(lang),
            ToggleType: TrayMenuToggleType.Checkmark,
            IsChecked: settings.LaunchOnStartup,
            ActionKind: TrayMenuActionKind.ToggleAutoStart));

        var languageChildren = new List<TrayMenuNode>
        {
            new(
                Id: nextId++,
                Label: AppStrings.LanguageNativeName(AppLanguages.English),
                ToggleType: TrayMenuToggleType.Radio,
                IsChecked: string.Equals(lang, AppLanguages.English, StringComparison.OrdinalIgnoreCase),
                ActionKind: TrayMenuActionKind.SetLanguage,
                ActionArg: AppLanguages.English),
            new(
                Id: nextId++,
                Label: AppStrings.LanguageNativeName(AppLanguages.Russian),
                ToggleType: TrayMenuToggleType.Radio,
                IsChecked: string.Equals(lang, AppLanguages.Russian, StringComparison.OrdinalIgnoreCase),
                ActionKind: TrayMenuActionKind.SetLanguage,
                ActionArg: AppLanguages.Russian)
        };
        items.Add(new TrayMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuLanguage(lang),
            Children: languageChildren));

        var skins = new List<TrayMenuNode>();
        foreach (var skin in Enum.GetValues<AppSkin>())
        {
            skins.Add(new TrayMenuNode(
                Id: nextId++,
                Label: AppStrings.SkinName(skin, lang),
                ToggleType: TrayMenuToggleType.Radio,
                IsChecked: settings.Skin == skin,
                ActionKind: TrayMenuActionKind.SetSkin,
                ActionArg: skin.ToString()));
        }
        items.Add(new TrayMenuNode(nextId++, AppStrings.TrayMenuTheme(lang), Children: skins));

        items.Add(new TrayMenuNode(nextId++, string.Empty, IsSeparator: true));

        items.Add(new TrayMenuNode(
            Id: nextId++,
            Label: AppStrings.TrayMenuExit(lang),
            ActionKind: TrayMenuActionKind.Exit));

        return items;
    }
}
