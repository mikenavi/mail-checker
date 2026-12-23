using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Core.Services;
using MailChecker.Tests.Fakes;
using Xunit;

namespace MailChecker.Tests;

public sealed class MailMonitorCoordinatorTests
{
    private static MailboxConfig CreateMailbox(
        string id,
        string displayName,
        string presetId,
        bool useIdle = true,
        bool notificationsEnabled = true) => new()
        {
            Id = id,
            DisplayName = displayName,
            PresetId = presetId,
            ImapHost = ProviderPresets.GetById(presetId).ImapHost is { Length: > 0 } host ? host : "imap.custom.test",
            ImapPort = 993,
            SecurityMode = ImapSecurityMode.SslOnConnect,
            Username = $"{id}@example.test",
            FolderName = "INBOX",
            WebmailUrl = $"https://webmail.example.test/{id}",
            NotificationsEnabled = notificationsEnabled,
            UseIdle = useIdle,
            Enabled = true
        };

    private static async Task<AggregatedMailState> WaitUntilStateAsync(
        MailMonitorCoordinator coordinator,
        Func<AggregatedMailState, bool> predicate,
        int timeoutMs = 4000)
    {
        if (predicate(coordinator.CurrentState))
        {
            return coordinator.CurrentState;
        }

        var tcs = new TaskCompletionSource<AggregatedMailState>(TaskCreationOptions.RunContinuationsAsynchronously);

        void Handler(object? sender, AggregatedMailState state)
        {
            if (predicate(state))
            {
                tcs.TrySetResult(state);
            }
        }

        coordinator.StateChanged += Handler;
        try
        {
            if (predicate(coordinator.CurrentState))
            {
                return coordinator.CurrentState;
            }

            return await tcs.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
        }
        finally
        {
            coordinator.StateChanged -= Handler;
        }
    }

    [Fact]
    public async Task MultipleAccounts_IsolatesErrors_AndAggregatesHealthyUnreadCounts()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();
        var logger = new CapturingTestLogger();

        var gmail1 = CreateMailbox("gmail-1", "Gmail 1", ProviderPresets.GmailId);
        var gmail2 = CreateMailbox("gmail-2", "Gmail 2", ProviderPresets.GmailId);
        var yandex1 = CreateMailbox("yandex-1", "Яндекс 1", ProviderPresets.YandexId);
        var mailru = CreateMailbox("mailru-1", "Mail.ru", ProviderPresets.MailRuId);

        creds.SavePassword(gmail1.Id, gmail1.Username, "secret-g1");
        creds.SavePassword(gmail2.Id, gmail2.Username, "wrong-app-pass");
        creds.SavePassword(yandex1.Id, yandex1.Username, "secret-y1");
        creds.SavePassword(mailru.Id, mailru.Username, "secret-m1");

        factory.Register(gmail1.Id, new SyntheticMailboxBehavior(initialUnread: 3) { ExpectedPassword = "secret-g1" });
        factory.Register(gmail2.Id, new SyntheticMailboxBehavior(initialUnread: 10) { ExpectedPassword = "valid-pass-only" });
        factory.Register(yandex1.Id, new SyntheticMailboxBehavior(initialUnread: 5) { ExpectedPassword = "secret-y1" });
        factory.Register(mailru.Id, new SyntheticMailboxBehavior(initialUnread: 0)
        {
            PermanentConnectError = new ImapCheckException("Сервер временно недоступен.", isAuthError: false)
        });

        await using var coordinator = new MailMonitorCoordinator(
            factory,
            creds,
            backoffPolicy: new ReconnectBackoffPolicy(
                TimeSpan.FromMilliseconds(50),
                TimeSpan.FromMilliseconds(100),
                TimeSpan.FromSeconds(10)),
            logger: logger,
            idleEventDebounce: TimeSpan.Zero);

        coordinator.ApplySettings(new AppSettings
        {
            Mailboxes = [gmail1, gmail2, yandex1, mailru]
        });

        var state = await WaitUntilStateAsync(coordinator, s =>
            s.Mailboxes.Count == 4 &&
            s.Mailboxes.All(m => m.State is MailboxConnectionState.IdleListening or MailboxConnectionState.AuthError or MailboxConnectionState.Error));

        Assert.Equal(8, state.TotalUnread); // 3 (gmail1) + 5 (yandex1)
        Assert.Equal(2, state.ErrorCount);  // gmail2 (auth) + mailru (network)

        var snapG2 = state.Mailboxes.Single(m => m.MailboxId == gmail2.Id);
        var snapM1 = state.Mailboxes.Single(m => m.MailboxId == mailru.Id);
        Assert.Equal(MailboxConnectionState.AuthError, snapG2.State);
        Assert.Equal(MailboxConnectionState.Error, snapM1.State);

        // Убеждаемся, что пароли не попали в лог
        Assert.All(logger.Entries, line =>
        {
            Assert.DoesNotContain(gmail2.DisplayName, line, StringComparison.Ordinal);
            Assert.DoesNotContain(gmail2.Username, line, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-g1", line, StringComparison.Ordinal);
            Assert.DoesNotContain("wrong-app-pass", line, StringComparison.Ordinal);
            Assert.DoesNotContain("secret-y1", line, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task IdlePush_ImmediatelyUpdatesCountAndRaisesMailIncreasedNotification()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();

        var gmail = CreateMailbox("gmail-idle", "Gmail IDLE", ProviderPresets.GmailId, useIdle: true);
        creds.SavePassword(gmail.Id, gmail.Username, "app-pwd-1");

        var behavior = factory.Register(gmail.Id, new SyntheticMailboxBehavior(initialUnread: 2) { SupportsIdle = true });

        await using var coordinator = new MailMonitorCoordinator(
            factory,
            creds,
            idleEventDebounce: TimeSpan.Zero);

        var increasedTcs = new TaskCompletionSource<MailIncreaseNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.MailIncreased += (_, n) => increasedTcs.TrySetResult(n);

        coordinator.ApplySettings(new AppSettings
        {
            PollIntervalSeconds = 300,
            Mailboxes = [gmail]
        });

        await WaitUntilStateAsync(coordinator, s =>
            s.TotalUnread == 2 &&
            s.Mailboxes.Single().State == MailboxConnectionState.IdleListening);
        await behavior.WaitForIdleEnteredAsync(expectedIdleCount: 1);

        // Симулируем приход 3 новых писем по IMAP IDLE
        behavior.TriggerServerPush(nextUnreadCount: 5);

        var notification = await increasedTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Equal(gmail.Id, notification.MailboxId);
        Assert.Equal(2, notification.PreviousCount);
        Assert.Equal(5, notification.CurrentCount);
        Assert.Equal(3, notification.Delta);
        Assert.True(notification.ShouldShowSystemNotification);
        Assert.True(notification.ShouldPlaySound);
        Assert.Equal(5, coordinator.CurrentState.TotalUnread);
    }

    [Fact]
    public async Task LockedSecretStore_ShowsActionableErrorImmediately()
    {
        var box = CreateMailbox("locked", "Locked", ProviderPresets.GmailId);
        await using var coordinator = new MailMonitorCoordinator(
            new SyntheticImapClientFactory(), new UnavailableCredentialStore(),
            backoffPolicy: new ReconnectBackoffPolicy(TimeSpan.FromMinutes(1)));
        coordinator.ApplySettings(new AppSettings { Mailboxes = [box] });
        var failed = await WaitUntilStateAsync(coordinator, state => state.ErrorCount == 1);
        var status = Assert.Single(failed.Mailboxes);
        Assert.Equal(MailboxConnectionState.AuthError, status.State);
        Assert.Equal(AppStrings.SecretServiceUnavailable(AppLanguages.English), status.LastError);
    }

    [Fact]
    public async Task Reconnect_ShowsErrorOnThirdFailedCheck_AndResetsAfterSuccess()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();
        var box = CreateMailbox("retry", "Retry", ProviderPresets.YandexId, useIdle: true);
        creds.SavePassword(box.Id, box.Username, "pwd");
        var behavior = factory.Register(box.Id, new SyntheticMailboxBehavior(initialUnread: 4) { SupportsIdle = true });
        await using var coordinator = new MailMonitorCoordinator(factory, creds,
            backoffPolicy: new ReconnectBackoffPolicy(TimeSpan.FromMinutes(1)));
        coordinator.ApplySettings(new AppSettings { Mailboxes = [box] });
        await behavior.WaitForIdleEnteredAsync(expectedIdleCount: 1);
        var checkedAt = coordinator.CurrentState.Mailboxes.Single().LastCheckedUtc;
        for (var i = 0; i < 3; i++)
            behavior.EnqueueConnectFailure(new ImapCheckException(ImapErrorCode.ProtocolDisconnected));
        behavior.TriggerIdleDrop();
        for (var i = 1; i <= 2; i++)
        {
            var retry = await WaitUntilStateAsync(coordinator, state =>
                behavior.ConnectAttempts == i + 1 && state.Mailboxes.Single().State == MailboxConnectionState.Reconnecting);
            Assert.Equal(0, retry.ErrorCount);
            Assert.Equal(4, retry.TotalUnread);
            Assert.Null(retry.Mailboxes.Single().LastError);
            Assert.Equal(checkedAt, retry.Mailboxes.Single().LastCheckedUtc);
            coordinator.TriggerManualRefreshAll();
        }
        var failed = await WaitUntilStateAsync(coordinator, state => state.ErrorCount == 1);
        Assert.Equal(4, behavior.ConnectAttempts);
        Assert.Equal(4, failed.TotalUnread);
        coordinator.TriggerManualRefreshAll();
        await behavior.WaitForIdleEnteredAsync(expectedIdleCount: 2);
        Assert.Equal(0, coordinator.CurrentState.ErrorCount);
        behavior.TriggerIdleDrop();
        var next = await WaitUntilStateAsync(coordinator, state =>
            state.Mailboxes.Single().State == MailboxConnectionState.Reconnecting);
        Assert.Equal(0, next.ErrorCount);
    }

    [Fact]
    public async Task IdleConnectionDrop_ReconnectsAutomaticallyAndPreservesBaseline()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();

        var yandex = CreateMailbox("ya-reconnect", "Яндекс IDLE", ProviderPresets.YandexId, useIdle: true);
        creds.SavePassword(yandex.Id, yandex.Username, "ya-pwd");

        var behavior = factory.Register(yandex.Id, new SyntheticMailboxBehavior(initialUnread: 4) { SupportsIdle = true });

        await using var coordinator = new MailMonitorCoordinator(
            factory,
            creds,
            backoffPolicy: new ReconnectBackoffPolicy(
                initialDelay: TimeSpan.FromMilliseconds(25),
                maxDelay: TimeSpan.FromMilliseconds(50),
                authErrorDelay: TimeSpan.FromSeconds(5)),
            idleEventDebounce: TimeSpan.Zero);

        var notifications = new List<MailIncreaseNotification>();
        coordinator.MailIncreased += (_, n) => notifications.Add(n);

        coordinator.ApplySettings(new AppSettings { Mailboxes = [yandex] });

        await WaitUntilStateAsync(coordinator, s =>
            s.TotalUnread == 4 &&
            s.Mailboxes.Single().State == MailboxConnectionState.IdleListening);
        await behavior.WaitForIdleEnteredAsync(expectedIdleCount: 1);

        var errorSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.StateChanged += (_, state) =>
        {
            if (state.ErrorCount > 0) errorSeen.TrySetResult(true);
        };
        behavior.TriggerIdleDrop();

        // Ждём повторного подключения (ConnectAttempts >= 2) и возврата в IdleListening
        var recovered = await WaitUntilStateAsync(coordinator, s =>
            behavior.ConnectAttempts >= 2 &&
            s.ErrorCount == 0 &&
            s.Mailboxes.Single().State == MailboxConnectionState.IdleListening);

        Assert.Equal(4, recovered.TotalUnread);
        Assert.False(errorSeen.Task.IsCompleted);
        await behavior.WaitForIdleEnteredAsync(expectedIdleCount: 2);
        behavior.TriggerIdleDrop();
        await behavior.WaitForIdleEnteredAsync(expectedIdleCount: 3);
        Assert.False(errorSeen.Task.IsCompleted);
        Assert.Equal(4, coordinator.CurrentState.TotalUnread);
        Assert.Empty(notifications); // Ложного уведомления при восстановлении нет
    }

    [Fact]
    public async Task PollingFallback_AndManualRefresh_ChecksImmediatelyWithoutIdle()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();

        var custom = CreateMailbox("custom-poll", "Корп. IMAP", ProviderPresets.CustomId, useIdle: false);
        creds.SavePassword(custom.Id, custom.Username, "corp-pwd");

        var behavior = factory.Register(custom.Id, new SyntheticMailboxBehavior(initialUnread: 1) { SupportsIdle = false });

        await using var coordinator = new MailMonitorCoordinator(factory, creds, idleEventDebounce: TimeSpan.Zero);

        coordinator.ApplySettings(new AppSettings
        {
            PollIntervalSeconds = 600,
            Mailboxes = [custom]
        });

        await WaitUntilStateAsync(coordinator, s =>
            s.TotalUnread == 1 &&
            s.Mailboxes.Single().State == MailboxConnectionState.PollingReady);

        Assert.Equal(0, behavior.IdleCalls);
        Assert.True(behavior.DisconnectCalls >= 1);

        // Меняем счётчик на сервере и запускаем ручное обновление — не ждём 600 секунд!
        behavior.SetCurrentUnread(6);
        coordinator.TriggerManualRefreshAll();

        var refreshed = await WaitUntilStateAsync(coordinator, s => s.TotalUnread == 6);
        Assert.Equal(6, refreshed.TotalUnread);
    }

    [Fact]
    public async Task DeleteMailbox_RemovesFromAggregatedState_AndTestConnectionValidatesCredentials()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();

        var m1 = CreateMailbox("m1", "Gmail 1", ProviderPresets.GmailId);
        var m2 = CreateMailbox("m2", "Яндекс 2", ProviderPresets.YandexId);

        creds.SavePassword(m1.Id, m1.Username, "ok-1");
        creds.SavePassword(m2.Id, m2.Username, "ok-2");

        factory.Register(m1.Id, new SyntheticMailboxBehavior(initialUnread: 2) { ExpectedPassword = "ok-1" });
        factory.Register(m2.Id, new SyntheticMailboxBehavior(initialUnread: 5) { ExpectedPassword = "ok-2" });

        await using var coordinator = new MailMonitorCoordinator(factory, creds, idleEventDebounce: TimeSpan.Zero);

        // Проверка TestConnectionAsync (успех и ошибка пароля)
        var okResult = await coordinator.TestConnectionAsync(m1, "ok-1", CancellationToken.None);
        Assert.True(okResult.Success);
        Assert.Equal(2, okResult.UnreadCount);

        var badResult = await coordinator.TestConnectionAsync(m1, "bad-pass", CancellationToken.None);
        Assert.False(badResult.Success);

        // Запуск двух ящиков -> затем удаление m2
        coordinator.ApplySettings(new AppSettings { Mailboxes = [m1, m2] });
        await WaitUntilStateAsync(coordinator, s => s.TotalUnread == 7);

        coordinator.ApplySettings(new AppSettings { Mailboxes = [m1] });
        var afterDelete = await WaitUntilStateAsync(coordinator, s => s.Mailboxes.Count == 1);
        Assert.Equal(2, afterDelete.TotalUnread);
        Assert.Single(afterDelete.Mailboxes);
    }

    [Fact]
    public async Task LanguageChange_UpdatesActiveImapErrorsAndTestConnectionMessages_WithoutReconnecting()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();

        var m1 = CreateMailbox("m-i18n", "Личный ящик", ProviderPresets.GmailId);
        var m2 = CreateMailbox("m-ok", "Work Inbox", ProviderPresets.GmailId);

        creds.SavePassword(m1.Id, m1.Username, "pwd-1");
        creds.SavePassword(m2.Id, m2.Username, "pwd-2");

        var errBehavior = factory.Register(m1.Id, new SyntheticMailboxBehavior
        {
            PermanentConnectError = new ImapCheckException(ImapErrorCode.AuthFailed, isAuthError: true)
        });
        factory.Register(m2.Id, new SyntheticMailboxBehavior(initialUnread: 3) { ExpectedPassword = "pwd-2", SupportsIdle = true });

        await using var coordinator = new MailMonitorCoordinator(
            factory,
            creds,
            backoffPolicy: new ReconnectBackoffPolicy(
                TimeSpan.FromSeconds(30),
                TimeSpan.FromSeconds(60),
                TimeSpan.FromMinutes(5)),
            idleEventDebounce: TimeSpan.Zero);

        coordinator.ApplySettings(new AppSettings
        {
            Language = AppLanguages.English,
            Mailboxes = [m1]
        });

        var enState = await WaitUntilStateAsync(coordinator, s =>
            s.Mailboxes.Count == 1 && s.Mailboxes[0].State == MailboxConnectionState.AuthError);
        var attemptsBeforeSwitch = errBehavior.ConnectAttempts;

        Assert.NotNull(enState.Mailboxes[0].LastError);
        Assert.Contains("Sign-in failed", enState.Mailboxes[0].LastError!, StringComparison.Ordinal);
        Assert.Equal("Личный ящик", enState.Mailboxes[0].DisplayName);

        // Switching language updates active error immediately without reconnecting IMAP
        coordinator.ApplySettings(new AppSettings
        {
            Language = AppLanguages.Russian,
            Mailboxes = [m1]
        });

        var ruState = coordinator.CurrentState;
        Assert.Equal(attemptsBeforeSwitch, errBehavior.ConnectAttempts);
        Assert.NotNull(ruState.Mailboxes[0].LastError);
        Assert.Contains("Ошибка входа", ruState.Mailboxes[0].LastError!, StringComparison.Ordinal);
        Assert.Equal("Личный ящик", ruState.Mailboxes[0].DisplayName);

        // TestConnectionAsync formats success and error messages in the requested language
        var enTest = await coordinator.TestConnectionAsync(m2, "pwd-2", CancellationToken.None, AppLanguages.English);
        Assert.True(enTest.Success);
        Assert.Contains("Connection successful", enTest.Message);
        Assert.Contains("IDLE supported", enTest.Message);

        var ruTest = await coordinator.TestConnectionAsync(m2, "pwd-2", CancellationToken.None, AppLanguages.Russian);
        Assert.True(ruTest.Success);
        Assert.Contains("Подключение успешно", ruTest.Message);
        Assert.Contains("IDLE поддерживается", ruTest.Message);
    }

    [Fact]
    public async Task IdleCommandRejected_DegradesImmediatelyToPollingWithoutLoginLoop()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();
        var box = CreateMailbox("idle-reject", "Reject IDLE", ProviderPresets.CustomId, useIdle: true);
        creds.SavePassword(box.Id, box.Username, "pwd");

        var behavior = factory.Register(box.Id, new SyntheticMailboxBehavior(initialUnread: 3)
        {
            SupportsIdle = true,
            PermanentIdleError = new ImapCheckException(ImapErrorCode.CommandRejected, isAuthError: false)
        });

        await using var coordinator = new MailMonitorCoordinator(
            factory,
            creds,
            backoffPolicy: new ReconnectBackoffPolicy(
                initialDelay: TimeSpan.FromMilliseconds(20),
                maxDelay: TimeSpan.FromMilliseconds(50),
                authErrorDelay: TimeSpan.FromSeconds(5)),
            idleEventDebounce: TimeSpan.Zero);

        coordinator.ApplySettings(new AppSettings
        {
            PollIntervalSeconds = 600,
            Mailboxes = [box]
        });

        var polling = await WaitUntilStateAsync(coordinator, s =>
            s.Mailboxes.Single().State == MailboxConnectionState.PollingReady);

        Assert.Equal(0, polling.ErrorCount);
        Assert.Equal(3, polling.TotalUnread);
        Assert.False(polling.Mailboxes.Single().UsingIdle);
        Assert.Equal(1, behavior.ConnectAttempts);
        Assert.Equal(1, behavior.IdleCalls);

        // Subsequent manual refresh stays in polling mode without retrying broken IDLE immediately.
        behavior.SetCurrentUnread(5);
        coordinator.TriggerManualRefreshAll();

        var refreshed = await WaitUntilStateAsync(coordinator, s => s.TotalUnread == 5);
        Assert.Equal(MailboxConnectionState.PollingReady, refreshed.Mailboxes.Single().State);
        Assert.Equal(1, behavior.IdleCalls);
        Assert.Equal(2, behavior.ConnectAttempts);
    }

    [Fact]
    public async Task RepeatedImmediateIdleDrops_DegradesToPollingInsteadOfInfiniteLoginLoop()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();
        var box = CreateMailbox("idle-flapping", "Flapping IDLE", ProviderPresets.GmailId, useIdle: true);
        creds.SavePassword(box.Id, box.Username, "pwd");

        var now = DateTimeOffset.UtcNow;
        var behavior = factory.Register(box.Id, new SyntheticMailboxBehavior(initialUnread: 7)
        {
            SupportsIdle = true,
            PermanentIdleError = new ImapCheckException(ImapErrorCode.IdleInterrupted, isAuthError: false)
        });

        await using var coordinator = new MailMonitorCoordinator(
            factory,
            creds,
            backoffPolicy: new ReconnectBackoffPolicy(
                initialDelay: TimeSpan.FromMilliseconds(20),
                maxDelay: TimeSpan.FromMilliseconds(40),
                authErrorDelay: TimeSpan.FromSeconds(5)),
            idleEventDebounce: TimeSpan.Zero,
            clock: () => now);

        coordinator.ApplySettings(new AppSettings
        {
            PollIntervalSeconds = 600,
            Mailboxes = [box]
        });

        var degraded = await WaitUntilStateAsync(coordinator, s =>
            s.Mailboxes.Single().State == MailboxConnectionState.PollingReady);

        Assert.Equal(0, degraded.ErrorCount);
        Assert.Equal(7, degraded.TotalUnread);
        Assert.False(degraded.Mailboxes.Single().UsingIdle);
        // 1 initial attempt (quiet reconnect) + 1 backoff attempt + 1 final attempt -> degrades on 3rd failure.
        Assert.Equal(3, behavior.ConnectAttempts);
        Assert.Equal(3, behavior.IdleCalls);

        // Give it a brief window to confirm no infinite login loop continues.
        await Task.Delay(120);
        Assert.Equal(3, behavior.ConnectAttempts);

        // Advancing past cooldown re-probes IDLE once and drops straight back to polling if still broken.
        now = now.AddMinutes(31);
        behavior.SetCurrentUnread(8);
        coordinator.TriggerManualRefreshAll();

        var reprobed = await WaitUntilStateAsync(coordinator, s =>
            s.TotalUnread == 8 && s.Mailboxes.Single().State == MailboxConnectionState.PollingReady);
        Assert.Equal(4, behavior.ConnectAttempts);
        Assert.Equal(4, behavior.IdleCalls);
        Assert.Equal(0, reprobed.ErrorCount);
    }

    [Fact]
    public async Task NonDegradableIdleFailure_DoesNotResetConsecutiveFailuresAfterStatus()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();
        var box = CreateMailbox("idle-folder-err", "Folder Err", ProviderPresets.CustomId, useIdle: true);
        creds.SavePassword(box.Id, box.Username, "pwd");

        var behavior = factory.Register(box.Id, new SyntheticMailboxBehavior(initialUnread: 2)
        {
            SupportsIdle = true,
            PermanentIdleError = new ImapCheckException(ImapErrorCode.FolderNotFound, isAuthError: false, argument: "INBOX")
        });

        await using var coordinator = new MailMonitorCoordinator(
            factory,
            creds,
            backoffPolicy: new ReconnectBackoffPolicy(
                initialDelay: TimeSpan.FromMilliseconds(20),
                maxDelay: TimeSpan.FromMilliseconds(40),
                authErrorDelay: TimeSpan.FromSeconds(5)),
            idleEventDebounce: TimeSpan.Zero);

        coordinator.ApplySettings(new AppSettings { Mailboxes = [box] });

        // Previously STATUS reset consecutiveFailures to 0 every iteration, so ErrorCount never became 1.
        var errored = await WaitUntilStateAsync(coordinator, s => s.ErrorCount == 1);
        Assert.True(behavior.ConnectAttempts >= 3);
        Assert.Equal(MailboxConnectionState.Error, errored.Mailboxes.Single().State);
    }

    [Fact]
    public async Task ManualRefreshDuringIdle_FollowedByError_StillHonorsBackoffDelay()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();
        var box = CreateMailbox("idle-refresh-backoff", "Backoff Box", ProviderPresets.GmailId, useIdle: true);
        creds.SavePassword(box.Id, box.Username, "pwd");

        var behavior = factory.Register(box.Id, new SyntheticMailboxBehavior(initialUnread: 1) { SupportsIdle = true });

        await using var coordinator = new MailMonitorCoordinator(
            factory,
            creds,
            backoffPolicy: new ReconnectBackoffPolicy(
                initialDelay: TimeSpan.FromSeconds(15),
                maxDelay: TimeSpan.FromSeconds(60),
                authErrorDelay: TimeSpan.FromMinutes(5)),
            idleEventDebounce: TimeSpan.Zero);

        coordinator.ApplySettings(new AppSettings
        {
            PollIntervalSeconds = 600,
            Mailboxes = [box]
        });

        await behavior.WaitForIdleEnteredAsync(expectedIdleCount: 1);

        // Fail the post-IDLE GetUnreadCountAsync triggered by a manual refresh.
        behavior.EnqueueGetUnreadFailure(new ImapCheckException(ImapErrorCode.FolderUnreadUnavailable, argument: "INBOX"));
        coordinator.TriggerManualRefreshAll();

        await WaitUntilStateAsync(coordinator, s =>
            s.Mailboxes.Single().State == MailboxConnectionState.Reconnecting);

        // Previously stale iterationGen (0 != 1) caused WaitInterruptibleAsync to exit immediately and reconnect again.
        await Task.Delay(200);
        Assert.Equal(1, behavior.ConnectAttempts);
    }

    [Fact]
    public async Task OldWorker_DoesNotPublishStateOrNotification_AfterDisableOrSettingsChange()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();
        var box = CreateMailbox("stale-worker", "Stale Box", ProviderPresets.GmailId, useIdle: false);
        creds.SavePassword(box.Id, box.Username, "pwd");

        var enteredGetUnread = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseGetUnread = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCall = 0;

        var behavior = factory.Register(box.Id, new SyntheticMailboxBehavior(initialUnread: 1)
        {
            SupportsIdle = false,
            OnBeforeGetUnreadAsync = async _ =>
            {
                if (Interlocked.Increment(ref firstCall) == 2)
                {
                    enteredGetUnread.TrySetResult(true);
                    await releaseGetUnread.Task;
                }
            }
        });

        await using var coordinator = new MailMonitorCoordinator(factory, creds, idleEventDebounce: TimeSpan.Zero);

        var notifications = new List<MailIncreaseNotification>();
        coordinator.MailIncreased += (_, n) => notifications.Add(n);

        coordinator.ApplySettings(new AppSettings
        {
            PollIntervalSeconds = 600,
            Mailboxes = [box]
        });

        await WaitUntilStateAsync(coordinator, s =>
            s.TotalUnread == 1 && s.Mailboxes.Single().State == MailboxConnectionState.PollingReady);

        // Trigger a second check that returns unread = 99, and hold the old worker inside GetUnreadCountAsync.
        behavior.SetCurrentUnread(99);
        coordinator.TriggerManualRefreshAll();
        await enteredGetUnread.Task.WaitAsync(TimeSpan.FromSeconds(3));

        // Disable the mailbox while the old worker is mid-flight.
        var disabled = box.Clone();
        disabled.Enabled = false;
        coordinator.ApplySettings(new AppSettings
        {
            PollIntervalSeconds = 600,
            Mailboxes = [disabled]
        });

        Assert.Equal(MailboxConnectionState.Disabled, coordinator.CurrentState.Mailboxes.Single().State);
        Assert.Equal(0, coordinator.CurrentState.TotalUnread);

        // Release the old worker: it must NOT publish 99 unread or emit MailIncreased.
        releaseGetUnread.TrySetResult(true);
        await Task.Delay(150);

        Assert.Equal(MailboxConnectionState.Disabled, coordinator.CurrentState.Mailboxes.Single().State);
        Assert.Equal(0, coordinator.CurrentState.TotalUnread);
        Assert.Empty(notifications);
    }

    [Fact]
    public async Task DisabledMailbox_IdentityChange_ResetsBaselineOnReenable()
    {
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();
        var box = CreateMailbox("disabled-edit", "Work Box", ProviderPresets.GmailId, useIdle: false);
        creds.SavePassword(box.Id, box.Username, "pwd");

        var behavior = factory.Register(box.Id, new SyntheticMailboxBehavior(initialUnread: 5) { SupportsIdle = false });

        await using var coordinator = new MailMonitorCoordinator(factory, creds, idleEventDebounce: TimeSpan.Zero);

        var notifications = new List<MailIncreaseNotification>();
        coordinator.MailIncreased += (_, n) => notifications.Add(n);

        // 1. Initial check establishes baseline = 5.
        coordinator.ApplySettings(new AppSettings { PollIntervalSeconds = 600, Mailboxes = [box] });
        await WaitUntilStateAsync(coordinator, s => s.TotalUnread == 5);

        // 2. Disable mailbox.
        var disabled = box.Clone();
        disabled.Enabled = false;
        coordinator.ApplySettings(new AppSettings { PollIntervalSeconds = 600, Mailboxes = [disabled] });

        // 3. While disabled, change folder name (also covers host/username case changes).
        var editedDisabled = disabled.Clone();
        editedDisabled.FolderName = "Archive";
        coordinator.ApplySettings(new AppSettings { PollIntervalSeconds = 600, Mailboxes = [editedDisabled] });

        // 4. Re-enable mailbox with a higher unread count on the new folder -> no false increase notification!
        behavior.SetCurrentUnread(12);
        var reenabled = editedDisabled.Clone();
        reenabled.Enabled = true;
        coordinator.ApplySettings(new AppSettings { PollIntervalSeconds = 600, Mailboxes = [reenabled] });

        var state = await WaitUntilStateAsync(coordinator, s => s.TotalUnread == 12);
        Assert.Equal(12, state.TotalUnread);
        Assert.Empty(notifications);
    }

    [Fact]
    public async Task ApplySettings_DoesNotCallCredentialStoreSynchronouslyOnCallerThread()
    {
        var callerThreadId = Environment.CurrentManagedThreadId;
        var lookupThreadTcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

        var creds = new ThreadCapturingCredentialStore(lookupThreadTcs);
        var factory = new SyntheticImapClientFactory();
        var box = CreateMailbox("async-cred", "Async Cred", ProviderPresets.GmailId, useIdle: false);
        factory.Register(box.Id, new SyntheticMailboxBehavior(initialUnread: 0) { SupportsIdle = false });

        await using var coordinator = new MailMonitorCoordinator(factory, creds, idleEventDebounce: TimeSpan.Zero);

        coordinator.ApplySettings(new AppSettings { PollIntervalSeconds = 600, Mailboxes = [box] });

        var lookupThreadId = await lookupThreadTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.NotEqual(callerThreadId, lookupThreadId);
    }

    [Fact]
    public async Task MailboxHistory_CapturesTransientIdleDropAndRecovery_WithoutLeakingSecrets()
    {
        const string secretPassword = "top-secret-app-password-777";
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();
        var box = CreateMailbox("hist-1", "History Box", ProviderPresets.YandexId, useIdle: true);
        creds.SavePassword(box.Id, box.Username, secretPassword);

        var behavior = factory.Register(box.Id, new SyntheticMailboxBehavior(initialUnread: 2)
        {
            SupportsIdle = true,
            ExpectedPassword = secretPassword
        });

        await using var coordinator = new MailMonitorCoordinator(
            factory,
            creds,
            backoffPolicy: new ReconnectBackoffPolicy(
                TimeSpan.FromMilliseconds(20),
                TimeSpan.FromMilliseconds(40),
                TimeSpan.FromSeconds(5)),
            idleEventDebounce: TimeSpan.Zero);

        coordinator.ApplySettings(new AppSettings { Mailboxes = [box] });
        await behavior.WaitForIdleEnteredAsync(expectedIdleCount: 1);
        Assert.Empty(coordinator.CurrentState.Mailboxes.Single().Events);

        // Transient IDLE drop clears automatically back to IdleListening, yet stays in session history.
        behavior.TriggerIdleDrop();
        var recovered = await WaitUntilStateAsync(coordinator, s =>
            behavior.ConnectAttempts >= 2 &&
            s.Mailboxes.Single().State == MailboxConnectionState.IdleListening &&
            s.Mailboxes.Single().Events.Any(e => e.Kind == MailboxEventKind.Recovered));

        var events = recovered.Mailboxes.Single().Events;
        Assert.Equal(0, recovered.ErrorCount);
        Assert.Null(recovered.Mailboxes.Single().LastError);
        Assert.Contains(events, e => e.Kind == MailboxEventKind.Reconnect && e.Reason.Contains("IDLE", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(events, e => e.Kind == MailboxEventKind.Recovered);

        // Custom error containing a registered password is scrubbed before entering history or LastError.
        await behavior.WaitForIdleEnteredAsync(expectedIdleCount: 2);
        behavior.EnqueueConnectFailure(new ImapCheckException($"LOGIN user@example.test {secretPassword}", isAuthError: true));
        behavior.TriggerIdleDrop();
        var errored = await WaitUntilStateAsync(coordinator, s => s.Mailboxes.Single().State == MailboxConnectionState.AuthError);
        var snap = errored.Mailboxes.Single();
        Assert.DoesNotContain(secretPassword, snap.LastError ?? string.Empty, StringComparison.Ordinal);
        Assert.All(snap.Events, ev =>
        {
            Assert.DoesNotContain(secretPassword, ev.Reason, StringComparison.Ordinal);
            Assert.DoesNotContain(secretPassword, ev.Outcome, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task TemporaryPause_KeepsImapAndCountersActive_WithoutNotificationBurstOnResume()
    {
        var now = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var creds = new InMemoryCredentialStore();
        var factory = new SyntheticImapClientFactory();
        var box = CreateMailbox("pause-box", "Paused Box", ProviderPresets.GmailId, useIdle: true);
        creds.SavePassword(box.Id, box.Username, "pwd-pause");

        var behavior = factory.Register(box.Id, new SyntheticMailboxBehavior(initialUnread: 1) { SupportsIdle = true });

        await using var coordinator = new MailMonitorCoordinator(
            factory,
            creds,
            idleEventDebounce: TimeSpan.Zero,
            clock: () => now);

        var notifications = new List<MailIncreaseNotification>();
        var nextNotificationTcs = new TaskCompletionSource<MailIncreaseNotification>(TaskCreationOptions.RunContinuationsAsynchronously);
        coordinator.MailIncreased += (_, n) =>
        {
            notifications.Add(n);
            nextNotificationTcs.TrySetResult(n);
        };

        var settings = new AppSettings
        {
            SoundEnabled = true,
            SystemNotificationsEnabled = true,
            NotificationsPausedUntilUtc = now.AddHours(1),
            Mailboxes = [box]
        };

        coordinator.ApplySettings(settings);
        await WaitUntilStateAsync(coordinator, s => s.TotalUnread == 1 && s.Mailboxes.Single().State == MailboxConnectionState.IdleListening);
        await behavior.WaitForIdleEnteredAsync(expectedIdleCount: 1);

        // Mail arrives during pause: unread updates to 4, zero notifications emitted.
        behavior.TriggerServerPush(nextUnreadCount: 4);
        var duringPause = await WaitUntilStateAsync(coordinator, s => s.TotalUnread == 4);
        Assert.Equal(4, duringPause.TotalUnread);
        await behavior.WaitForIdleEnteredAsync(expectedIdleCount: 2);
        Assert.Empty(notifications);

        // Early resume does not restart the worker and does not burst the old 3 messages.
        var connectsBeforeResume = behavior.ConnectAttempts;
        settings.NotificationsPausedUntilUtc = null;
        coordinator.ApplySettings(settings);
        Assert.Equal(connectsBeforeResume, behavior.ConnectAttempts);
        Assert.Empty(notifications);

        // Next arrival after resume notifies only for the new +1 delta.
        behavior.TriggerServerPush(nextUnreadCount: 5);
        var emitted = await nextNotificationTcs.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.Single(notifications);
        Assert.Equal(4, emitted.PreviousCount);
        Assert.Equal(5, emitted.CurrentCount);
        Assert.Equal(1, emitted.Delta);
        Assert.True(emitted.ShouldPlaySound);
        Assert.True(emitted.ShouldShowSystemNotification);
    }

    private sealed class ThreadCapturingCredentialStore(TaskCompletionSource<int> threadIdTcs)
        : Core.Security.ICredentialStore
    {
        public void SavePassword(string mailboxId, string username, string password) { }

        public bool TryGetPassword(string mailboxId, out string? password)
        {
            threadIdTcs.TrySetResult(Environment.CurrentManagedThreadId);
            password = "pwd";
            return true;
        }

        public bool HasPassword(string mailboxId) => true;

        public void DeletePassword(string mailboxId) { }
    }
}
