namespace MailChecker.Core.Models;

public enum MailboxConnectionState
{
    Pending = 0,
    Disabled = 1,
    Checking = 2,
    IdleListening = 3,
    PollingReady = 4,
    AuthError = 5,
    Error = 6,
    Reconnecting = 7
}

public enum MailboxEventKind
{
    Error = 0,
    Reconnect = 1,
    Recovered = 2
}

/// <summary>
/// Запись истории ошибок, переподключений и восстановления для одного ящика (хранится только в памяти за сессию).
/// </summary>
public sealed record MailboxEventSnapshot(
    long Id,
    DateTimeOffset TimestampUtc,
    MailboxEventKind Kind,
    string Reason,
    string Outcome);

/// <summary>
/// Неизменяемый снимок состояния проверки одного ящика.
/// </summary>
public sealed record MailboxSnapshot(
    string MailboxId,
    string DisplayName,
    string Username,
    string PresetId,
    string WebmailUrl,
    bool Enabled,
    bool NotificationsEnabled,
    MailboxConnectionState State,
    int? UnreadCount,
    DateTimeOffset? LastCheckedUtc,
    string? LastError,
    bool UsingIdle,
    IReadOnlyList<MailboxEventSnapshot>? RecentEvents = null)
{
    public bool HasError => State is MailboxConnectionState.Error or MailboxConnectionState.AuthError;
    public IReadOnlyList<MailboxEventSnapshot> Events => RecentEvents ?? Array.Empty<MailboxEventSnapshot>();
}

/// <summary>
/// Уведомление об увеличении числа непрочитанных писем по конкретному ящику.
/// </summary>
public sealed record MailIncreaseNotification(
    string MailboxId,
    string DisplayName,
    string WebmailUrl,
    int PreviousCount,
    int CurrentCount,
    int Delta,
    bool ShouldShowSystemNotification,
    bool ShouldPlaySound);

/// <summary>
/// Агрегированное состояние всех ящиков для иконки и меню в трее.
/// </summary>
public sealed record AggregatedMailState(
    int TotalUnread,
    int ErrorCount,
    int ActiveMailboxCount,
    bool IsAnyChecking,
    IReadOnlyList<MailboxSnapshot> Mailboxes,
    DateTimeOffset? NotificationsPausedUntilUtc = null);
