using System.Globalization;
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
        Assert.Equal("Mail Checker: ящики не добавлены", UnreadNotificationEngine.FormatTrayTooltip(emptyState, AppLanguages.Russian));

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

    [Fact]
    public void TrayTooltip_TruncatesWithoutSplittingSurrogatePairsOrLeavingTrailingCr()
    {
        for (var pad = 0; pad < 10; pad++)
        {
            var engine = new UnreadNotificationEngine();
            var emojiName = new string('X', 95 + pad) + "📬🔥📬🔥📬🔥📬🔥📬🔥";
            engine.Configure([CreateMailbox("e1", emojiName)], soundEnabled: true, systemNotificationsEnabled: true);
            var (state, _) = engine.RecordSuccess("e1", unreadCount: 3, usingIdle: true, DateTimeOffset.UtcNow);

            var tooltip = UnreadNotificationEngine.FormatTrayTooltip(state, AppLanguages.English);

            Assert.True(tooltip.Length <= UnreadNotificationEngine.MaxTrayTooltipLength);
            Assert.EndsWith("…", tooltip);
            Assert.DoesNotContain("\r…", tooltip, StringComparison.Ordinal);

            // Ensure no lone UTF-16 surrogates remain (round-tripping UTF-8 must be lossless).
            for (var i = 0; i < tooltip.Length; i++)
            {
                if (char.IsHighSurrogate(tooltip[i]))
                {
                    Assert.True(i + 1 < tooltip.Length && char.IsLowSurrogate(tooltip[i + 1]));
                    i++;
                }
                else
                {
                    Assert.False(char.IsLowSurrogate(tooltip[i]));
                }
            }

            var utf8 = System.Text.Encoding.UTF8.GetBytes(tooltip);
            Assert.Equal(tooltip, System.Text.Encoding.UTF8.GetString(utf8));
        }
    }

    [Fact]
    public void TemporaryPause_SuppressesAlertsWhileUpdatingCounters_AndEmitsNoBurstAfterExpiryOrResume()
    {
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
        var pauseUntil = now.AddHours(1);
        var engine = new UnreadNotificationEngine(() => now);
        var mailbox = CreateMailbox("g1", "Work Gmail", notificationsEnabled: true);

        engine.Configure([mailbox], soundEnabled: false, systemNotificationsEnabled: true, AppLanguages.English, pauseUntil);

        // Baseline check during pause
        var (s0, n0) = engine.RecordSuccess("g1", unreadCount: 2, usingIdle: true, now);
        Assert.Null(n0);
        Assert.Equal(2, s0.TotalUnread);
        Assert.Equal(pauseUntil, s0.NotificationsPausedUntilUtc);

        // New mail arrives while paused: counter updates, but sound & system notifications stay suppressed
        now = now.AddMinutes(15);
        var (s1, n1) = engine.RecordSuccess("g1", unreadCount: 6, usingIdle: true, now);
        Assert.Null(n1);
        Assert.Equal(6, s1.TotalUnread);

        // Pause expires: check with same count emits NO burst of old notifications
        now = pauseUntil.AddSeconds(5);
        var (s2, n2) = engine.RecordSuccess("g1", unreadCount: 6, usingIdle: true, now);
        Assert.Null(n2);
        Assert.Equal(6, s2.TotalUnread);
        Assert.Null(s2.NotificationsPausedUntilUtc);

        // Only a subsequent new email emits a notification — preserving original channel flags (sound=false, system=true)
        now = now.AddMinutes(1);
        var (s3, n3) = engine.RecordSuccess("g1", unreadCount: 7, usingIdle: true, now);
        Assert.Equal(7, s3.TotalUnread);
        Assert.NotNull(n3);
        Assert.Equal(1, n3!.Delta);
        Assert.True(n3.ShouldShowSystemNotification);
        Assert.False(n3.ShouldPlaySound);
    }

    [Fact]
    public void NotificationPauseSchedule_CalculatesOneHourAndNextMorning_AndFormatsEnRu()
    {
        var tz = TimeZoneInfo.CreateCustomTimeZone("TestPlus3", TimeSpan.FromHours(3), "UTC+3", "UTC+3");
        var format24 = SystemTimeFormat.FromCulture(CultureInfo.GetCultureInfo("ru-RU"));
        var format12 = SystemTimeFormat.FromCulture(CultureInfo.GetCultureInfo("en-US"));

        // Local 01:30 (+03:00) -> same day 08:00 (+03:00)
        var earlyLocal = new DateTimeOffset(2026, 12, 24, 1, 30, 0, TimeSpan.FromHours(3));
        var morningSameDay = NotificationPauseSchedule.CalculatePauseUntilUtc(
            NotificationPausePreset.UntilMorning, earlyLocal, tz);
        Assert.Equal(new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.FromHours(3)).ToUniversalTime(), morningSameDay);
        Assert.Equal("08:00", NotificationPauseSchedule.FormatUntil(morningSameDay!.Value, earlyLocal, AppLanguages.English, tz, format24));
        Assert.Equal("08:00", NotificationPauseSchedule.FormatUntil(morningSameDay.Value, earlyLocal, AppLanguages.Russian, tz, format24));
        Assert.Equal("8:00 AM", NotificationPauseSchedule.FormatUntil(morningSameDay.Value, earlyLocal, AppLanguages.English, tz, format12));
        Assert.Equal("8:00 AM", NotificationPauseSchedule.FormatUntil(morningSameDay.Value, earlyLocal, AppLanguages.Russian, tz, format12));

        // Local 08:00 (+03:00) -> next day 08:00 (+03:00)
        var atEightLocal = new DateTimeOffset(2026, 12, 24, 8, 0, 0, TimeSpan.FromHours(3));
        var morningNextDay = NotificationPauseSchedule.CalculatePauseUntilUtc(
            NotificationPausePreset.UntilMorning, atEightLocal, tz);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 8, 0, 0, TimeSpan.FromHours(3)).ToUniversalTime(), morningNextDay);
        Assert.Equal("tomorrow 08:00", NotificationPauseSchedule.FormatUntil(morningNextDay!.Value, atEightLocal, AppLanguages.English, tz, format24));
        Assert.Equal("завтра 08:00", NotificationPauseSchedule.FormatUntil(morningNextDay.Value, atEightLocal, AppLanguages.Russian, tz, format24));
        Assert.Equal("tomorrow 8:00 AM", NotificationPauseSchedule.FormatUntil(morningNextDay.Value, atEightLocal, AppLanguages.English, tz, format12));
        Assert.Equal("завтра 8:00 AM", NotificationPauseSchedule.FormatUntil(morningNextDay.Value, atEightLocal, AppLanguages.Russian, tz, format12));

        // 1 hour preset & resume preset
        var oneHour = NotificationPauseSchedule.CalculatePauseUntilUtc(NotificationPausePreset.OneHour, atEightLocal, tz);
        Assert.Equal(atEightLocal.ToUniversalTime().AddHours(1), oneHour);
        Assert.Null(NotificationPauseSchedule.CalculatePauseUntilUtc(NotificationPausePreset.Resume, atEightLocal, tz));
    }

    [Fact]
    public void TrayTooltip_ShowsPausedStatusWhenActive_AndRespects127CharLimit()
    {
        var tz = TimeZoneInfo.CreateCustomTimeZone("TestUtc", TimeSpan.Zero, "UTC", "UTC");
        var format24 = SystemTimeFormat.FromCulture(CultureInfo.GetCultureInfo("ru-RU"));
        var now = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var pauseUntil = now.AddHours(1);
        var engine = new UnreadNotificationEngine(() => now);
        engine.Configure([CreateMailbox("m1", "Work")], true, true, AppLanguages.English, pauseUntil);
        var (state, _) = engine.RecordSuccess("m1", unreadCount: 2, usingIdle: true, now);

        var enTooltip = UnreadNotificationEngine.FormatTrayTooltip(state, AppLanguages.English, now, tz, format24);
        Assert.Contains("paused until 11:00", enTooltip, StringComparison.Ordinal);
        Assert.True(enTooltip.Length <= UnreadNotificationEngine.MaxTrayTooltipLength);

        var ruTooltip = UnreadNotificationEngine.FormatTrayTooltip(state, AppLanguages.Russian, now, tz, format24);
        Assert.Contains("пауза до 11:00", ruTooltip, StringComparison.Ordinal);
        Assert.True(ruTooltip.Length <= UnreadNotificationEngine.MaxTrayTooltipLength);
    }

    [Fact]
    public void MailboxHistory_IsBoundedInMemory_AndRelocalizesAcrossLanguages()
    {
        var now = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var engine = new UnreadNotificationEngine(() => now);
        engine.Configure([CreateMailbox("m1", "Work")], true, true, AppLanguages.English);

        for (var i = 0; i < 35; i++)
        {
            now = now.AddSeconds(10);
            engine.MarkReconnecting(
                "m1",
                now,
                ImapErrorCode.IdleInterrupted,
                errorArgument: null,
                customReason: null,
                MailboxEventOutcomeCode.ReopeningIdle);
            now = now.AddSeconds(5);
            engine.RecordSuccess("m1", unreadCount: 1, usingIdle: true, now);
        }

        var enSnap = engine.GetSnapshot().Mailboxes.Single();
        Assert.Equal(UnreadNotificationEngine.MaxHistoryEventsPerMailbox, enSnap.Events.Count);
        Assert.Equal(MailboxEventKind.Recovered, enSnap.Events[0].Kind);
        Assert.Contains("IMAP IDLE", enSnap.Events[0].Outcome, StringComparison.Ordinal);
        Assert.Equal(MailboxEventKind.Reconnect, enSnap.Events[1].Kind);
        Assert.Contains("IDLE", enSnap.Events[1].Reason, StringComparison.Ordinal);

        engine.SetLanguage(AppLanguages.Russian);
        var ruSnap = engine.GetSnapshot().Mailboxes.Single();
        Assert.Equal(UnreadNotificationEngine.MaxHistoryEventsPerMailbox, ruSnap.Events.Count);
        Assert.Contains("Восстановлено", ruSnap.Events[0].Outcome, StringComparison.Ordinal);
        Assert.Contains("переподключение", ruSnap.Events[1].Outcome, StringComparison.OrdinalIgnoreCase);
    }
}
