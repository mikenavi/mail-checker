using System.Globalization;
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
    public const int MaxHistoryEventsPerMailbox = 25;
    private const int MaxCustomReasonLength = 240;

    private readonly object _sync = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<string> _orderedIds = new();
    private readonly Dictionary<string, MailboxEntry> _entries = new(StringComparer.OrdinalIgnoreCase);

    private bool _soundEnabled = true;
    private bool _systemNotificationsEnabled = true;
    private DateTimeOffset? _notificationsPausedUntilUtc;
    private string _language = AppLanguages.Default;
    private long _nextEventId;

    public UnreadNotificationEngine(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    private sealed record StoredMailboxEvent(
        long Id,
        DateTimeOffset TimestampUtc,
        MailboxEventKind Kind,
        MailboxEventReasonCode ReasonCode,
        ImapErrorCode? ErrorCode,
        string? ErrorArgument,
        string? CustomReason,
        MailboxEventOutcomeCode OutcomeCode);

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
        public bool HasUnrecoveredIssue { get; set; }
        public List<StoredMailboxEvent> Events { get; } = new();
    }

    public void Configure(
        IReadOnlyList<MailboxConfig> mailboxes,
        bool soundEnabled,
        bool systemNotificationsEnabled,
        string? language = null,
        DateTimeOffset? notificationsPausedUntilUtc = null)
    {
        ArgumentNullException.ThrowIfNull(mailboxes);

        lock (_sync)
        {
            _soundEnabled = soundEnabled;
            _systemNotificationsEnabled = systemNotificationsEnabled;
            _notificationsPausedUntilUtc = notificationsPausedUntilUtc?.ToUniversalTime();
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
                    var identityChanged = !existing.Config.HasSameMonitoringIdentity(copy);
                    existing.Config = copy;
                    if (identityChanged)
                    {
                        existing.LastKnownUnreadCount = null;
                        existing.LastCheckedUtc = null;
                        existing.LastError = null;
                        existing.LastErrorCode = null;
                        existing.LastErrorArgument = null;
                        existing.UsingIdle = false;
                        existing.HasUnrecoveredIssue = false;
                        existing.Events.Clear();
                        existing.State = copy.Enabled
                            ? MailboxConnectionState.Pending
                            : MailboxConnectionState.Disabled;
                    }
                    else if (!copy.Enabled)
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

    public void SetNotificationsPausedUntil(DateTimeOffset? pausedUntilUtc)
    {
        lock (_sync)
        {
            _notificationsPausedUntilUtc = pausedUntilUtc?.ToUniversalTime();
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
                entry.HasUnrecoveredIssue = false;
                entry.Events.Clear();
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
                entry.HasUnrecoveredIssue = true;
            }

            return BuildAggregatedStateUnsafe();
        }
    }

    public AggregatedMailState MarkReconnecting(
        string mailboxId,
        DateTimeOffset timestampUtc,
        ImapErrorCode? errorCode,
        string? errorArgument,
        string? customReason,
        MailboxEventOutcomeCode outcomeCode)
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
                entry.HasUnrecoveredIssue = true;

                var sanitizedCustom = SanitizeCustomReason(customReason);
                var reasonCode = errorCode.HasValue
                    ? MailboxEventReasonCode.ImapError
                    : (sanitizedCustom is not null ? MailboxEventReasonCode.Custom : MailboxEventReasonCode.ImapError);

                AppendEventUnsafe(
                    entry,
                    timestampUtc,
                    MailboxEventKind.Reconnect,
                    reasonCode,
                    errorCode ?? (sanitizedCustom is null ? ImapErrorCode.TemporaryCheckError : null),
                    errorArgument,
                    sanitizedCustom,
                    outcomeCode);
            }

            return BuildAggregatedStateUnsafe(timestampUtc);
        }
    }

    public (AggregatedMailState State, MailIncreaseNotification? Notification) RecordIdleFallback(
        string mailboxId,
        int unreadCount,
        DateTimeOffset timestampUtc,
        MailboxEventReasonCode reasonCode)
    {
        var normalizedCount = Math.Max(0, unreadCount);

        lock (_sync)
        {
            MailIncreaseNotification? notification = null;

            if (_entries.TryGetValue(mailboxId, out var entry) && entry.Config.Enabled)
            {
                var previous = entry.LastKnownUnreadCount;
                entry.LastKnownUnreadCount = normalizedCount;
                entry.LastCheckedUtc = timestampUtc;
                entry.LastError = null;
                entry.LastErrorCode = null;
                entry.LastErrorArgument = null;
                entry.UsingIdle = false;
                entry.HasUnrecoveredIssue = false;
                entry.State = MailboxConnectionState.PollingReady;

                AppendEventUnsafe(
                    entry,
                    timestampUtc,
                    MailboxEventKind.Reconnect,
                    reasonCode,
                    errorCode: null,
                    errorArgument: null,
                    customReason: null,
                    MailboxEventOutcomeCode.FallbackToPolling);

                notification = TryCreateIncreaseNotificationUnsafe(entry, previous, normalizedCount, timestampUtc);
            }

            return (BuildAggregatedStateUnsafe(timestampUtc), notification);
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
                var wasUnrecovered = entry.HasUnrecoveredIssue ||
                                     entry.State is MailboxConnectionState.Error
                                         or MailboxConnectionState.AuthError
                                         or MailboxConnectionState.Reconnecting;

                var previous = entry.LastKnownUnreadCount;
                entry.LastKnownUnreadCount = normalizedCount;
                entry.LastCheckedUtc = checkedUtc;
                entry.LastError = null;
                entry.LastErrorCode = null;
                entry.LastErrorArgument = null;
                entry.UsingIdle = usingIdle;
                entry.HasUnrecoveredIssue = false;
                entry.State = usingIdle
                    ? MailboxConnectionState.IdleListening
                    : MailboxConnectionState.PollingReady;

                if (wasUnrecovered)
                {
                    AppendEventUnsafe(
                        entry,
                        checkedUtc,
                        MailboxEventKind.Recovered,
                        MailboxEventReasonCode.ConnectionRestored,
                        errorCode: null,
                        errorArgument: null,
                        customReason: null,
                        usingIdle ? MailboxEventOutcomeCode.MonitoringIdle : MailboxEventOutcomeCode.MonitoringPolling);
                }

                notification = TryCreateIncreaseNotificationUnsafe(entry, previous, normalizedCount, checkedUtc);
            }

            return (BuildAggregatedStateUnsafe(checkedUtc), notification);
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
                entry.HasUnrecoveredIssue = true;
                var outcome = isAuthError
                    ? MailboxEventOutcomeCode.AuthRequired
                    : MailboxEventOutcomeCode.ErrorShownRetrying;

                if (string.IsNullOrWhiteSpace(errorMessage))
                {
                    entry.LastErrorCode = ImapErrorCode.DefaultCheckError;
                    entry.LastErrorArgument = null;
                    entry.LastError = null;
                    AppendEventUnsafe(
                        entry,
                        errorUtc,
                        MailboxEventKind.Error,
                        MailboxEventReasonCode.ImapError,
                        ImapErrorCode.DefaultCheckError,
                        errorArgument: null,
                        customReason: null,
                        outcome);
                }
                else
                {
                    var trimmed = errorMessage.Trim();
                    entry.LastErrorCode = null;
                    entry.LastErrorArgument = null;
                    entry.LastError = trimmed;
                    AppendEventUnsafe(
                        entry,
                        errorUtc,
                        MailboxEventKind.Error,
                        MailboxEventReasonCode.Custom,
                        errorCode: null,
                        errorArgument: null,
                        SanitizeCustomReason(trimmed),
                        outcome);
                }

                entry.LastCheckedUtc = errorUtc;
                entry.UsingIdle = false;
            }

            return BuildAggregatedStateUnsafe(errorUtc);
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
                entry.HasUnrecoveredIssue = true;

                AppendEventUnsafe(
                    entry,
                    errorUtc,
                    MailboxEventKind.Error,
                    MailboxEventReasonCode.ImapError,
                    errorCode,
                    errorArgument,
                    customReason: null,
                    isAuthError ? MailboxEventOutcomeCode.AuthRequired : MailboxEventOutcomeCode.ErrorShownRetrying);
            }

            return BuildAggregatedStateUnsafe(errorUtc);
        }
    }

    public AggregatedMailState GetSnapshot()
    {
        lock (_sync)
        {
            return BuildAggregatedStateUnsafe();
        }
    }

    private MailIncreaseNotification? TryCreateIncreaseNotificationUnsafe(
        MailboxEntry entry,
        int? previous,
        int normalizedCount,
        DateTimeOffset checkedUtc)
    {
        // На первом замере фиксируем базовый уровень без ложного всплеска уведомлений.
        if (!previous.HasValue || normalizedCount <= previous.Value)
        {
            return null;
        }

        // При временной паузе обновляем базовый счётчик, но подавляем звук и системные уведомления,
        // чтобы после окончания паузы не было пачки старых уведомлений.
        if (NotificationPauseSchedule.IsActive(_notificationsPausedUntilUtc, checkedUtc))
        {
            return null;
        }

        var delta = normalizedCount - previous.Value;
        var allowForMailbox = entry.Config.NotificationsEnabled;
        var showSystem = allowForMailbox && _systemNotificationsEnabled;
        var playSound = allowForMailbox && _soundEnabled;

        if (!showSystem && !playSound)
        {
            return null;
        }

        return new MailIncreaseNotification(
            MailboxId: entry.Config.Id,
            DisplayName: entry.Config.GetEffectiveDisplayName(_language),
            WebmailUrl: entry.Config.WebmailUrl,
            PreviousCount: previous.Value,
            CurrentCount: normalizedCount,
            Delta: delta,
            ShouldShowSystemNotification: showSystem,
            ShouldPlaySound: playSound);
    }

    private void AppendEventUnsafe(
        MailboxEntry entry,
        DateTimeOffset timestampUtc,
        MailboxEventKind kind,
        MailboxEventReasonCode reasonCode,
        ImapErrorCode? errorCode,
        string? errorArgument,
        string? customReason,
        MailboxEventOutcomeCode outcomeCode)
    {
        var ev = new StoredMailboxEvent(
            Id: ++_nextEventId,
            TimestampUtc: timestampUtc.ToUniversalTime(),
            Kind: kind,
            ReasonCode: reasonCode,
            ErrorCode: errorCode,
            ErrorArgument: errorArgument,
            CustomReason: customReason,
            OutcomeCode: outcomeCode);

        entry.Events.Add(ev);
        if (entry.Events.Count > MaxHistoryEventsPerMailbox)
        {
            entry.Events.RemoveRange(0, entry.Events.Count - MaxHistoryEventsPerMailbox);
        }
    }

    private static string? SanitizeCustomReason(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var singleLine = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (singleLine.Length == 0)
        {
            return null;
        }

        return singleLine.Length <= MaxCustomReasonLength
            ? singleLine
            : singleLine[..(MaxCustomReasonLength - 1)].TrimEnd() + "…";
    }

    private AggregatedMailState BuildAggregatedStateUnsafe(DateTimeOffset? referenceNowUtc = null)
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

            IReadOnlyList<MailboxEventSnapshot> recentEvents;
            if (entry.Events.Count == 0)
            {
                recentEvents = Array.Empty<MailboxEventSnapshot>();
            }
            else
            {
                var list = new List<MailboxEventSnapshot>(entry.Events.Count);
                for (var i = entry.Events.Count - 1; i >= 0; i--)
                {
                    var ev = entry.Events[i];
                    list.Add(new MailboxEventSnapshot(
                        Id: ev.Id,
                        TimestampUtc: ev.TimestampUtc,
                        Kind: ev.Kind,
                        Reason: AppStrings.FormatMailboxEventReason(
                            ev.ReasonCode,
                            ev.ErrorCode,
                            ev.ErrorArgument,
                            ev.CustomReason,
                            _language),
                        Outcome: AppStrings.FormatMailboxEventOutcome(ev.OutcomeCode, _language)));
                }

                recentEvents = list;
            }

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
                UsingIdle: entry.UsingIdle,
                RecentEvents: recentEvents));
        }

        var nowUtc = referenceNowUtc ?? _clock();
        var activePauseUntil = NotificationPauseSchedule.NormalizeActive(_notificationsPausedUntilUtc, nowUtc);

        return new AggregatedMailState(
            TotalUnread: totalUnread,
            ErrorCount: errorCount,
            ActiveMailboxCount: activeCount,
            IsAnyChecking: anyChecking,
            Mailboxes: snapshots,
            NotificationsPausedUntilUtc: activePauseUntil);
    }

    public static string FormatTrayTooltip(
        AggregatedMailState state,
        string? language = null,
        DateTimeOffset? nowUtc = null,
        TimeZoneInfo? localTimeZone = null,
        SystemTimeFormatInfo? timeFormat = null)
    {
        ArgumentNullException.ThrowIfNull(state);

        if (state.ActiveMailboxCount == 0)
        {
            return TruncateTooltip(AppStrings.TrayTooltipNoMailboxes(language), MaxTrayTooltipLength);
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

        var effectiveNow = nowUtc ?? DateTimeOffset.UtcNow;
        if (NotificationPauseSchedule.IsActive(state.NotificationsPausedUntilUtc, effectiveNow))
        {
            var untilText = NotificationPauseSchedule.FormatUntil(
                state.NotificationsPausedUntilUtc!.Value,
                effectiveNow,
                language,
                localTimeZone,
                timeFormat);
            sb.Append(" · ").Append(AppStrings.TrayTooltipPausedUntil(untilText, language));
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

        return TruncateTooltip(sb.ToString(), MaxTrayTooltipLength);
    }

    private static string TruncateTooltip(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        var limit = maxLength - 1;
        if (limit <= 0)
        {
            return maxLength <= 0 ? string.Empty : "…";
        }

        var cut = 0;
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();
            var nextEnd = enumerator.ElementIndex + element.Length;
            if (nextEnd > limit)
            {
                break;
            }

            cut = nextEnd;
        }

        while (cut > 0 && text[cut - 1] is '\r' or '\n')
        {
            cut--;
        }

        if (cut > 0 && char.IsHighSurrogate(text[cut - 1]))
        {
            cut--;
        }

        return text[..cut] + "…";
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
