using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Core.Services;
using Xunit;

namespace MailChecker.Tests;

public sealed class UnreadNotificationEngineTests
{
    private static MailboxConfig CreateMailbox(
        string id,
        string name,
        bool notificationsEnabled = true,
        bool enabled = true) => new()
        {
            Id = id,
            DisplayName = name,
            PresetId = ProviderPresets.GmailId,
            ImapHost = "imap.gmail.com",
            ImapPort = 993,
            Username = $"{id}@example.test",
            WebmailUrl = $"https://mail.google.com/mail/?authuser={id}%40example.test",
            NotificationsEnabled = notificationsEnabled,
            Enabled = enabled
        };

    [Fact]
    public void InitialCheck_SetsBaselineWithoutNotificationSpam()
    {
        var engine = new UnreadNotificationEngine();
        engine.Configure([CreateMailbox("g1", "Gmail 1")], soundEnabled: true, systemNotificationsEnabled: true);

        var (state, notification) = engine.RecordSuccess("g1", unreadCount: 14, usingIdle: true, DateTimeOffset.UtcNow);

        Assert.Null(notification);
        Assert.Equal(14, state.TotalUnread);
        Assert.Single(state.Mailboxes);
        Assert.Equal(MailboxConnectionState.IdleListening, state.Mailboxes[0].State);
    }

    [Fact]
    public void SubsequentIncrease_EmitsDeltaNotificationAndSound()
    {
        var engine = new UnreadNotificationEngine();
        engine.Configure([CreateMailbox("g1", "Gmail рабочий")], soundEnabled: true, systemNotificationsEnabled: true);

        engine.RecordSuccess("g1", unreadCount: 3, usingIdle: true, DateTimeOffset.UtcNow);
        var (state, notification) = engine.RecordSuccess("g1", unreadCount: 5, usingIdle: true, DateTimeOffset.UtcNow);

        Assert.Equal(5, state.TotalUnread);
        Assert.NotNull(notification);
        Assert.Equal(3, notification!.PreviousCount);
        Assert.Equal(5, notification.CurrentCount);
        Assert.Equal(2, notification.Delta);
        Assert.True(notification.ShouldShowSystemNotification);
        Assert.True(notification.ShouldPlaySound);
    }

    [Fact]
    public void DecreaseUpdatesBaseline_AndFollowingIncreaseNotifies()
    {
        var engine = new UnreadNotificationEngine();
        engine.Configure([CreateMailbox("y1", "Яндекс")], soundEnabled: true, systemNotificationsEnabled: true);

        engine.RecordSuccess("y1", unreadCount: 5, usingIdle: false, DateTimeOffset.UtcNow);
        var (_, decreaseNote) = engine.RecordSuccess("y1", unreadCount: 2, usingIdle: false, DateTimeOffset.UtcNow);
        var (state, increaseNote) = engine.RecordSuccess("y1", unreadCount: 3, usingIdle: false, DateTimeOffset.UtcNow);

        Assert.Null(decreaseNote);
        Assert.NotNull(increaseNote);
        Assert.Equal(1, increaseNote!.Delta);
        Assert.Equal(3, state.TotalUnread);
    }

    [Fact]
    public void TransientError_PreservesBaselineAcrossRecovery()
    {
        var engine = new UnreadNotificationEngine();
        engine.Configure([CreateMailbox("m1", "Mail.ru")], soundEnabled: true, systemNotificationsEnabled: true);

        engine.RecordSuccess("m1", unreadCount: 4, usingIdle: true, DateTimeOffset.UtcNow);
        var errState = engine.RecordError("m1", "Сбой сети", isAuthError: false, DateTimeOffset.UtcNow);
        Assert.Equal(1, errState.ErrorCount);
        Assert.Equal(4, errState.TotalUnread);

        // Восстановление с тем же числом не вызывает ложного уведомления
        var (_, sameCountNote) = engine.RecordSuccess("m1", unreadCount: 4, usingIdle: true, DateTimeOffset.UtcNow);
        Assert.Null(sameCountNote);

        // Ошибка и восстановление с новыми письмами даёт точную дельту
        engine.RecordError("m1", "Сбой сети", isAuthError: false, DateTimeOffset.UtcNow);
        var (recoveredState, deltaNote) = engine.RecordSuccess("m1", unreadCount: 6, usingIdle: true, DateTimeOffset.UtcNow);
        Assert.Equal(0, recoveredState.ErrorCount);
        Assert.NotNull(deltaNote);
        Assert.Equal(2, deltaNote!.Delta);
    }

    [Fact]
    public void MutedMailbox_SuppressesNotificationsAndSound_ButCountsInTotalUnread()
    {
        var engine = new UnreadNotificationEngine();
        engine.Configure(
            [
                CreateMailbox("g1", "Gmail шумный", notificationsEnabled: false),
                CreateMailbox("g2", "Gmail важный", notificationsEnabled: true)
            ],
            soundEnabled: true,
            systemNotificationsEnabled: true);

        engine.RecordSuccess("g1", 1, true, DateTimeOffset.UtcNow);
        engine.RecordSuccess("g2", 2, true, DateTimeOffset.UtcNow);

        var (state1, mutedNote) = engine.RecordSuccess("g1", 7, true, DateTimeOffset.UtcNow);
        var (state2, loudNote) = engine.RecordSuccess("g2", 3, true, DateTimeOffset.UtcNow);

        Assert.Null(mutedNote);
        Assert.Equal(9, state1.TotalUnread);
        Assert.NotNull(loudNote);
        Assert.Equal("g2", loudNote!.MailboxId);
        Assert.Equal(10, state2.TotalUnread);
    }

    [Fact]
    public void GlobalFlags_ControlSoundAndSystemNotificationIndependently()
    {
        var engine = new UnreadNotificationEngine();
        engine.Configure([CreateMailbox("g1", "Gmail")], soundEnabled: false, systemNotificationsEnabled: true);
        engine.RecordSuccess("g1", 0, true, DateTimeOffset.UtcNow);

        var (_, balloonOnly) = engine.RecordSuccess("g1", 1, true, DateTimeOffset.UtcNow);
        Assert.NotNull(balloonOnly);
        Assert.True(balloonOnly!.ShouldShowSystemNotification);
        Assert.False(balloonOnly.ShouldPlaySound);

        engine.Configure([CreateMailbox("g1", "Gmail")], soundEnabled: false, systemNotificationsEnabled: false);
        var (_, completelyMuted) = engine.RecordSuccess("g1", 2, true, DateTimeOffset.UtcNow);
        Assert.Null(completelyMuted);
    }

    [Fact]
    public void DisabledMailbox_ExcludedFromTotalUnreadAndErrorCount()
    {
        var engine = new UnreadNotificationEngine();
        engine.Configure(
            [
                CreateMailbox("a1", "Активный", enabled: true),
                CreateMailbox("a2", "Отключённый", enabled: false)
            ],
            soundEnabled: true,
            systemNotificationsEnabled: true);

        engine.RecordSuccess("a1", 3, true, DateTimeOffset.UtcNow);
        engine.RecordSuccess("a2", 99, true, DateTimeOffset.UtcNow);
        var state = engine.RecordError("a2", "Не должно учитываться", false, DateTimeOffset.UtcNow);

        Assert.Equal(3, state.TotalUnread);
        Assert.Equal(0, state.ErrorCount);
        Assert.Equal(1, state.ActiveMailboxCount);
    }

    [Fact]
    public void TrayTooltip_DefaultsToEnglish_AndRespectsWindows127CharacterLimit()
    {
        var engine = new UnreadNotificationEngine();
        engine.Configure(
            [
                CreateMailbox("m1", new string('A', 60)),
                CreateMailbox("m2", new string('B', 60)),
                CreateMailbox("m3", new string('C', 60))
            ],
            soundEnabled: true,
            systemNotificationsEnabled: true);

        engine.RecordSuccess("m1", 1, true, DateTimeOffset.UtcNow);
        engine.RecordSuccess("m2", 2, true, DateTimeOffset.UtcNow);
        var (state, _) = engine.RecordSuccess("m3", 5, true, DateTimeOffset.UtcNow);

        var tooltip = UnreadNotificationEngine.FormatTrayTooltip(state);

        Assert.True(tooltip.Length <= UnreadNotificationEngine.MaxTrayTooltipLength);
        Assert.StartsWith("Mail: 8 unread", tooltip);
        Assert.EndsWith("…", tooltip);
    }

    [Fact]
    public void TrayTooltip_RespectsWindows127CharacterLimit_AndPluralizesRussian()
    {
        var engine = new UnreadNotificationEngine();
        engine.Configure(
            [
                CreateMailbox("m1", new string('А', 60)),
                CreateMailbox("m2", new string('Б', 60)),
                CreateMailbox("m3", new string('В', 60))
            ],
            soundEnabled: true,
            systemNotificationsEnabled: true,
            language: AppLanguages.Russian);

        engine.RecordSuccess("m1", 1, true, DateTimeOffset.UtcNow);
        engine.RecordSuccess("m2", 2, true, DateTimeOffset.UtcNow);
        var (state, _) = engine.RecordSuccess("m3", 5, true, DateTimeOffset.UtcNow);

        var tooltip = UnreadNotificationEngine.FormatTrayTooltip(state, AppLanguages.Russian);

        Assert.True(tooltip.Length <= UnreadNotificationEngine.MaxTrayTooltipLength);
        Assert.StartsWith("Почта: 8 непрочитанных", tooltip);
        Assert.EndsWith("…", tooltip);
    }

    [Fact]
    public void FormatNotificationText_AndEmptyTooltip_SupportEnglishAndRussian_WithoutTranslatingMailboxName()
    {
        var emptyState = new UnreadNotificationEngine().GetSnapshot();
        Assert.Equal("Mail Checker: no mailboxes added", UnreadNotificationEngine.FormatTrayTooltip(emptyState, AppLanguages.English));
        Assert.Equal("Почтовая чекалка: ящики не добавлены", UnreadNotificationEngine.FormatTrayTooltip(emptyState, AppLanguages.Russian));

        var note = new MailIncreaseNotification(
            MailboxId: "g1",
            DisplayName: "Личный Gmail",
            WebmailUrl: "https://mail.google.com/mail/u/0/",
            PreviousCount: 2,
            CurrentCount: 3,
            Delta: 1,
            ShouldShowSystemNotification: true,
            ShouldPlaySound: true);

        var (enTitle, enBody) = UnreadNotificationEngine.FormatNotificationText(note, AppLanguages.English);
        Assert.Equal("Личный Gmail", enTitle);
        Assert.Contains("+1 new email (total unread: 3)", enBody);
        Assert.Contains("Click to open mailbox", enBody);

        var (ruTitle, ruBody) = UnreadNotificationEngine.FormatNotificationText(note, AppLanguages.Russian);
        Assert.Equal("Личный Gmail", ruTitle);
        Assert.Contains("+1 новое письмо (всего непрочитанных: 3)", ruBody);
        Assert.Contains("Нажмите, чтобы открыть ящик", ruBody);
    }

    [Fact]
    public void CodedImapError_ReLocalizesImmediatelyOnLanguageChange()
    {
        var engine = new UnreadNotificationEngine();
        engine.Configure([CreateMailbox("g1", "Work Mail")], soundEnabled: true, systemNotificationsEnabled: true, language: AppLanguages.English);

        var enState = engine.RecordError("g1", ImapErrorCode.FolderNotFound, "Archive", isAuthError: false, DateTimeOffset.UtcNow);
        Assert.Equal("Folder \"Archive\" was not found on the server.", enState.Mailboxes.Single().LastError);
        Assert.Equal("Work Mail", enState.Mailboxes.Single().DisplayName);

        engine.SetLanguage(AppLanguages.Russian);
        var ruState = engine.GetSnapshot();
        Assert.Equal("Папка «Archive» не найдена на сервере.", ruState.Mailboxes.Single().LastError);
        Assert.Equal("Work Mail", ruState.Mailboxes.Single().DisplayName);
    }
}
