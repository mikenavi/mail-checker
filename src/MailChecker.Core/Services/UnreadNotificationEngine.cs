using System.Text;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;

namespace MailChecker.Core.Services;

/// <summary>
/// Управляет снимками состояния ящиков, подсчётом общего числа непрочитанных,
/// дельтой для уведомлений и форматированием текста для трея (с учётом лимита 127 символов).
/// </summary>
public sealed class UnreadNotificationEngine
{
    public const int MaxTrayTooltipLength = 127;

    private readonly object _sync = new();
    private readonly List<string> _orderedIds = new();
    private readonly Dictionary<string, MailboxEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    private bool _soundEnabled = true;
    private bool _systemNotificationsEnabled = true;
    private string _language = AppLanguages.Default;

    private sealed class MailboxEntry
    {
        public required MailboxConfig Config { get; set; }
        public MailboxConnectionState State { get; set; } = MailboxConnectionState.Pending;
        public int? LastKnownUnreadCount { get; set; }
        public DateTimeOffset? LastCheckedUtc { get; set; }
        public string? LastError { get; set; }
        public ImapErrorCode? LastErrorCode { get; set; }
        public string? LastErrorArgument { get; set; }
        public bool UsingIdle { get; set; }
    }

    public void Configure(
        IReadOnlyList<MailboxConfig> mailboxes,
        bool soundEnabled,
        bool systemNotificationsEnabled,
        string? language = null)
    {
        ArgumentNullException.ThrowIfNull(mailboxes);

        lock (_sync)
        {
            _soundEnabled = soundEnabled;
            _systemNotificationsEnabled = systemNotificationsEnabled;
            if (language is not null)
            {
                _language = AppLanguages.Normalize(language);
            }

            var validIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _orderedIds.Clear();

            foreach (var config in mailboxes)
            {
                var copy = config.Clone();
                validIds.Add(copy.Id);
                _orderedIds.Add(copy.Id);

                if (_entries.TryGetValue(copy.Id, out var existing))
                {
                    existing.Config = copy;
                    if (!copy.Enabled)
                    {
                        existing.State = MailboxConnectionState.Disabled;
                        existing.LastError = null;
                        existing.LastErrorCode = null;
                        existing.LastErrorArgument = null;
                        existing.UsingIdle = false;
                    }
                    else if (existing.State == MailboxConnectionState.Disabled)
                    {
                        existing.State = MailboxConnectionState.Pending;
                    }
                }
                else
                {
                    _entries[copy.Id] = new MailboxEntry
                    {
                        Config = copy,
                        State = copy.Enabled ? MailboxConnectionState.Pending : MailboxConnectionState.Disabled
                    };
                }
            }

            var removedIds = _entries.Keys.Where(id => !validIds.Contains(id)).ToList();
            foreach (var removedId in removedIds)
            {
                _entries.Remove(removedId);
            }
        }
    }

    public void SetLanguage(string? language)
    {
        lock (_sync)
        {
            _language = AppLanguages.Normalize(language);
        }
    }

    /// <summary>
    /// Сбрасывает базовое значение непрочитанных (например, при смене сервера, логина или папки).
    /// </summary>
    public void ResetBaseline(string mailboxId)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(mailboxId, out var entry))
            {
                entry.LastKnownUnreadCount = null;
                entry.LastError = null;
                entry.LastErrorCode = null;
                entry.LastErrorArgument = null;
                entry.LastCheckedUtc = null;
                entry.State = entry.Config.Enabled
                    ? MailboxConnectionState.Pending
                    : MailboxConnectionState.Disabled;
            }
        }
    }

    public AggregatedMailState MarkReconnecting(string mailboxId)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(mailboxId, out var entry) && entry.Config.Enabled)
            {
                entry.State = MailboxConnectionState.Reconnecting;
                entry.UsingIdle = false;
                entry.LastError = null;
                entry.LastErrorCode = null;
                entry.LastErrorArgument = null;
            }

            return BuildAggregatedStateUnsafe();
        }
    }

    public AggregatedMailState MarkChecking(string mailboxId)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(mailboxId, out var entry) && entry.Config.Enabled)
            {
                entry.State = MailboxConnectionState.Checking;
            }

            return BuildAggregatedStateUnsafe();
        }
    }

    /// <summary>
    /// Фиксирует успешную проверку ящика и при росте непрочитанных (после первичной инициализации)
    /// возвращает событие уведомления с учётом глобальных и индивидуальных настроек.
    /// </summary>
    public (AggregatedMailState State, MailIncreaseNotification? Notification) RecordSuccess(
        string mailboxId,
        int unreadCount,
        bool usingIdle,
        DateTimeOffset checkedUtc)
    {
        var normalizedCount = Math.Max(0, unreadCount);

        lock (_sync)
        {
            MailIncreaseNotification? notification = null;

            if (_entries.TryGetValue(mailboxId, out var entry) && entry.Config.Enabled)
            {
                var previous = entry.LastKnownUnreadCount;
                entry.LastKnownUnreadCount = normalizedCount;
                entry.LastCheckedUtc = checkedUtc;
                entry.LastError = null;
                entry.LastErrorCode = null;
                entry.LastErrorArgument = null;
                entry.UsingIdle = usingIdle;
                entry.State = usingIdle
                    ? MailboxConnectionState.IdleListening
                    : MailboxConnectionState.PollingReady;

                // На первом замере фиксируем базовый уровень без ложного всплеска уведомлений.
                if (previous.HasValue && normalizedCount > previous.Value)
                {
                    var delta = normalizedCount - previous.Value;
                    var allowForMailbox = entry.Config.NotificationsEnabled;
                    var showSystem = allowForMailbox && _systemNotificationsEnabled;
                    var playSound = allowForMailbox && _soundEnabled;

                    if (showSystem || playSound)
                    {
                        notification = new MailIncreaseNotification(
                            MailboxId: entry.Config.Id,
                            DisplayName: entry.Config.GetEffectiveDisplayName(_language),
                            WebmailUrl: entry.Config.WebmailUrl,
                            PreviousCount: previous.Value,
                            CurrentCount: normalizedCount,
                            Delta: delta,
                            ShouldShowSystemNotification: showSystem,
                            ShouldPlaySound: playSound);
                    }
                }
            }

            return (BuildAggregatedStateUnsafe(), notification);
        }
    }

    /// <summary>
    /// Фиксирует ошибку конкретного ящика, сохраняя прошлое базовое число непрочитанных
    /// во избежание ложных уведомлений после восстановления связи.
    /// </summary>
    public AggregatedMailState RecordError(
        string mailboxId,
        string errorMessage,
        bool isAuthError,
        DateTimeOffset errorUtc)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(mailboxId, out var entry) && entry.Config.Enabled)
            {
                entry.State = isAuthError ? MailboxConnectionState.AuthError : MailboxConnectionState.Error;
                if (string.IsNullOrWhiteSpace(errorMessage))
                {
                    entry.LastErrorCode = ImapErrorCode.DefaultCheckError;
                    entry.LastErrorArgument = null;
                    entry.LastError = null;
                }
                else
                {
                    entry.LastErrorCode = null;
                    entry.LastErrorArgument = null;
                    entry.LastError = errorMessage.Trim();
                }

                entry.LastCheckedUtc = errorUtc;
                entry.UsingIdle = false;
            }

            return BuildAggregatedStateUnsafe();
        }
    }

    public AggregatedMailState RecordError(
        string mailboxId,
        ImapErrorCode errorCode,
        string? errorArgument,
        bool isAuthError,
        DateTimeOffset errorUtc)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(mailboxId, out var entry) && entry.Config.Enabled)
            {
                entry.State = isAuthError ? MailboxConnectionState.AuthError : MailboxConnectionState.Error;
                entry.LastErrorCode = errorCode;
                entry.LastErrorArgument = errorArgument;
                entry.LastError = null;
                entry.LastCheckedUtc = errorUtc;
                entry.UsingIdle = false;
            }

            return BuildAggregatedStateUnsafe();
        }
    }

    public AggregatedMailState GetSnapshot()
    {
        lock (_sync)
        {
            return BuildAggregatedStateUnsafe();
        }
    }

    private AggregatedMailState BuildAggregatedStateUnsafe()
    {
        var snapshots = new List<MailboxSnapshot>(_orderedIds.Count);
        var totalUnread = 0;
        var errorCount = 0;
        var activeCount = 0;
        var anyChecking = false;

        foreach (var id in _orderedIds)
        {
            if (!_entries.TryGetValue(id, out var entry))
            {
                continue;
            }

            if (entry.Config.Enabled)
            {
                activeCount++;
                if (entry.LastKnownUnreadCount.HasValue)
                {
                    totalUnread += entry.LastKnownUnreadCount.Value;
                }

                if (entry.State is MailboxConnectionState.Error or MailboxConnectionState.AuthError)
                {
                    errorCount++;
                }

                if (entry.State == MailboxConnectionState.Checking)
                {
                    anyChecking = true;
                }
            }

            var resolvedError = entry.LastErrorCode.HasValue
                ? AppStrings.FormatImapError(entry.LastErrorCode.Value, entry.LastErrorArgument, _language)
                : entry.LastError;

            snapshots.Add(new MailboxSnapshot(
                MailboxId: entry.Config.Id,
                DisplayName: entry.Config.GetEffectiveDisplayName(_language),
                Username: entry.Config.Username,
                PresetId: entry.Config.PresetId,
                WebmailUrl: entry.Config.WebmailUrl,
                Enabled: entry.Config.Enabled,
                NotificationsEnabled: entry.Config.NotificationsEnabled,
                State: entry.State,
                UnreadCount: entry.Config.Enabled ? entry.LastKnownUnreadCount : null,
                LastCheckedUtc: entry.LastCheckedUtc,
                LastError: resolvedError,
                UsingIdle: entry.UsingIdle));
        }

        return new AggregatedMailState(
            TotalUnread: totalUnread,
            ErrorCount: errorCount,
            ActiveMailboxCount: activeCount,
            IsAnyChecking: anyChecking,
            Mailboxes: snapshots);
    }

    public static string FormatTrayTooltip(AggregatedMailState state, string? language = null)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (state.ActiveMailboxCount == 0)
        {
            return AppStrings.TrayTooltipNoMailboxes(language);
        }

        var sb = new StringBuilder();
        sb.Append(AppStrings.TrayTooltipPrefix(language));
        if (state.TotalUnread == 0)
        {
            sb.Append(AppStrings.TrayTooltipNoNewMail(language));
        }
        else
        {
            sb.Append(AppStrings.TrayTooltipUnreadCount(state.TotalUnread, language));
        }

        if (state.ErrorCount > 0)
        {
            sb.Append(" · ")
              .Append(AppStrings.TrayTooltipErrorCount(state.ErrorCount, language));
        }

        if (state.Mailboxes.Any(m => m.State == MailboxConnectionState.Reconnecting))
        {
            sb.Append(" · ").Append(AppStrings.TrayReconnecting(language));
        }

        var unreadAccounts = state.Mailboxes
            .Where(m => m.Enabled && (m.UnreadCount ?? 0) > 0)
            .OrderByDescending(m => m.UnreadCount)
            .Take(3)
            .ToList();

        if (unreadAccounts.Count > 0)
        {
            sb.AppendLine();
            for (var i = 0; i < unreadAccounts.Count; i++)
            {
                var account = unreadAccounts[i];
                if (i > 0)
                {
                    sb.Append(", ");
                }

                sb.Append(account.DisplayName).Append(": ").Append(account.UnreadCount);
            }
        }

        var text = sb.ToString();
        if (text.Length <= MaxTrayTooltipLength)
        {
            return text;
        }

        return text[..(MaxTrayTooltipLength - 1)] + "…";
    }

    public static (string Title, string Body) FormatNotificationText(MailIncreaseNotification notification, string? language = null)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var title = notification.DisplayName;
        var body = AppStrings.NotificationBody(
            notification.Delta,
            notification.CurrentCount,
            !string.IsNullOrWhiteSpace(notification.WebmailUrl),
            language);

        return (title, body);
    }

    public static string Pluralize(int number, string formOne, string formFew, string formMany)
    {
        var n = Math.Abs(number) % 100;
        if (n is >= 11 and <= 19)
        {
            return formMany;
        }

        return (n % 10) switch
        {
            1 => formOne,
            2 or 3 or 4 => formFew,
            _ => formMany
        };
    }
}
