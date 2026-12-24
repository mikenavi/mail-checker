using System.Text.Json;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;
using MailChecker.Core.WebView;
using MailChecker.Tests.Fakes;
using Xunit;

namespace MailChecker.Tests;

public sealed class WebViewLifecycleTests
{
    private sealed class FakeTimerHandle : IDisposable
    {
        private readonly Action _callback;

        public FakeTimerHandle(TimeSpan delay, Action callback)
        {
            Delay = delay;
            _callback = callback;
        }

        public TimeSpan Delay { get; }
        public bool IsDisposed { get; private set; }

        public void Fire() => _callback();

        public void Dispose() => IsDisposed = true;
    }

    private sealed class FakeTimerScheduler
    {
        public List<FakeTimerHandle> Scheduled { get; } = [];

        public IDisposable Schedule(TimeSpan delay, Action callback)
        {
            var handle = new FakeTimerHandle(delay, callback);
            Scheduled.Add(handle);
            return handle;
        }
    }

    private sealed class StubWebLauncher : IWebLauncher
    {
        public bool TryOpen(string? url, out string? errorMessage)
        {
            errorMessage = null;
            return true;
        }
    }

    [Fact]
    public void IdleReleaseController_DefaultDelay_IsTwentySeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(20), WebViewIdleReleaseController.DefaultReleaseDelay);
    }

    [Fact]
    public void IdleReleaseController_ReleasesAfterDelay_OnlyWhenHiddenWithTrayAndAttached()
    {
        var scheduler = new FakeTimerScheduler();
        var releaseTokens = new List<long>();
        using var controller = new WebViewIdleReleaseController(
            isRetentionActive: () => false,
            onReleaseRequested: releaseTokens.Add,
            trayAvailable: true,
            scheduleTimer: scheduler.Schedule);

        // Before WebView is created, hiding does not schedule anything.
        controller.OnWindowHiddenToTray();
        Assert.Empty(scheduler.Scheduled);
        Assert.False(controller.HasPendingRelease);

        // Open and attach WebView -> visible, so no release timer.
        controller.OnWindowShown();
        controller.OnWebViewAttached();
        Assert.True(controller.IsWindowVisible);
        Assert.True(controller.IsWebViewAttached);
        Assert.Empty(scheduler.Scheduled);

        // Hide to tray -> arms single 20-second timer.
        controller.OnWindowHiddenToTray();
        Assert.False(controller.IsWindowVisible);
        Assert.True(controller.HasPendingRelease);
        var timer = Assert.Single(scheduler.Scheduled);
        Assert.Equal(TimeSpan.FromSeconds(20), timer.Delay);
        Assert.False(timer.IsDisposed);

        // Timer fires -> emits release token; UI thread consumes once.
        timer.Fire();
        var token = Assert.Single(releaseTokens);
        Assert.True(timer.IsDisposed);
        Assert.True(controller.TryConsumeRelease(token));
        Assert.False(controller.IsWebViewAttached);
        Assert.False(controller.HasPendingRelease);

        // Duplicate consumption of the same token is rejected.
        Assert.False(controller.TryConsumeRelease(token));
    }

    [Fact]
    public void IdleReleaseController_CancelsPendingRelease_WhenWindowReopensBeforeDelay()
    {
        var scheduler = new FakeTimerScheduler();
        var releaseTokens = new List<long>();
        using var controller = new WebViewIdleReleaseController(
            isRetentionActive: () => false,
            onReleaseRequested: releaseTokens.Add,
            trayAvailable: true,
            scheduleTimer: scheduler.Schedule);

        controller.OnWindowShown();
        controller.OnWebViewAttached();
        controller.OnWindowHiddenToTray();

        var timer = Assert.Single(scheduler.Scheduled);
        controller.OnWindowShown();

        Assert.True(timer.IsDisposed);
        Assert.False(controller.HasPendingRelease);

        // Even if the cancelled timer fires concurrently, release is ignored.
        timer.Fire();
        Assert.Empty(releaseTokens);
        Assert.True(controller.IsWebViewAttached);
    }

    [Fact]
    public void IdleReleaseController_RejectsStaleToken_WhenWindowReopensOrRetentionActivatesBeforeUiDispatch()
    {
        var scheduler = new FakeTimerScheduler();
        var retaining = false;
        var releaseTokens = new List<long>();
        using var controller = new WebViewIdleReleaseController(
            isRetentionActive: () => retaining,
            onReleaseRequested: releaseTokens.Add,
            trayAvailable: true,
            scheduleTimer: scheduler.Schedule);

        // Race 1: Timer fires, then user reopens window before UI callback executes.
        controller.OnWindowShown();
        controller.OnWebViewAttached();
        controller.OnWindowHiddenToTray();
        scheduler.Scheduled[^1].Fire();
        var token1 = Assert.Single(releaseTokens);

        controller.OnWindowShown();
        Assert.False(controller.TryConsumeRelease(token1));
        Assert.True(controller.IsWebViewAttached);

        // Race 2: Timer fires, then retention turns on before UI callback executes.
        controller.OnWindowHiddenToTray();
        scheduler.Scheduled[^1].Fire();
        var token2 = releaseTokens[^1];

        retaining = true;
        controller.NotifyRetentionStateChanged();
        Assert.False(controller.TryConsumeRelease(token2));
        Assert.True(controller.IsWebViewAttached);

        // Once retention clears while still hidden, a fresh timer is armed and succeeds.
        retaining = false;
        controller.NotifyRetentionStateChanged();
        Assert.True(controller.HasPendingRelease);
        scheduler.Scheduled[^1].Fire();
        var token3 = releaseTokens[^1];
        Assert.True(controller.TryConsumeRelease(token3));
        Assert.False(controller.IsWebViewAttached);
    }

    [Fact]
    public void IdleReleaseController_TrayUnavailable_BlocksAndCancelsRelease()
    {
        var scheduler = new FakeTimerScheduler();
        var releaseTokens = new List<long>();
        using var controller = new WebViewIdleReleaseController(
            isRetentionActive: () => false,
            onReleaseRequested: releaseTokens.Add,
            trayAvailable: true,
            scheduleTimer: scheduler.Schedule);

        controller.OnWindowShown();
        controller.OnWebViewAttached();
        controller.OnWindowHiddenToTray();
        var firstTimer = Assert.Single(scheduler.Scheduled);

        controller.SetTrayAvailable(false);
        Assert.True(firstTimer.IsDisposed);
        Assert.False(controller.HasPendingRelease);
        firstTimer.Fire();
        Assert.Empty(releaseTokens);

        controller.SetTrayAvailable(true);
        Assert.Equal(2, scheduler.Scheduled.Count);
        scheduler.Scheduled[^1].Fire();
        Assert.True(controller.TryConsumeRelease(Assert.Single(releaseTokens)));
    }

    [Fact]
    public void IdleReleaseController_SupportsRepeatedHideReleaseReattachCycles_AndCleanDispose()
    {
        var scheduler = new FakeTimerScheduler();
        var releaseTokens = new List<long>();
        var controller = new WebViewIdleReleaseController(
            isRetentionActive: () => false,
            onReleaseRequested: releaseTokens.Add,
            trayAvailable: true,
            scheduleTimer: scheduler.Schedule);

        for (var cycle = 0; cycle < 3; cycle++)
        {
            controller.OnWindowShown();
            controller.OnWebViewAttached();
            controller.OnWindowHiddenToTray();
            scheduler.Scheduled[^1].Fire();
            Assert.True(controller.TryConsumeRelease(releaseTokens[^1]));
            Assert.False(controller.IsWebViewAttached);
        }

        // Arm a timer and dispose before firing -> timer is disposed and no release occurs.
        controller.OnWindowShown();
        controller.OnWebViewAttached();
        controller.OnWindowHiddenToTray();
        var pendingTimer = scheduler.Scheduled[^1];
        var countBeforeDispose = releaseTokens.Count;

        controller.Dispose();
        Assert.True(pendingTimer.IsDisposed);
        pendingTimer.Fire();
        Assert.Equal(countBeforeDispose, releaseTokens.Count);
    }

    [Fact]
    public async Task WebViewBridge_UiLifecycleState_ControlsRetentionForDraftPasswordDialogAndOperation()
    {
        var creds = new InMemoryCredentialStore();
        var logger = new CapturingTestLogger();
        var settings = new AppSettings();
        await using var coordinator = new MailMonitorCoordinator(new SyntheticImapClientFactory(), creds, logger: logger);

        var scheduler = new FakeTimerScheduler();
        var releaseTokens = new List<long>();
        WebViewIdleReleaseController? lifecycle = null;

        using var bridge = new WebViewBridge(
            initialSettings: settings,
            initialState: coordinator.CurrentState,
            credentialStore: creds,
            webLauncher: new StubWebLauncher(),
            coordinator: coordinator,
            logger: logger,
            onSettingsCommitted: (next, _, _) => settings = next.Clone(),
            onHideWindow: () => { },
            postJsonToUi: _ => { },
            onRetentionStateChanged: () => lifecycle?.NotifyRetentionStateChanged());

        lifecycle = new WebViewIdleReleaseController(
            isRetentionActive: () => bridge.ShouldRetainWebView,
            onReleaseRequested: releaseTokens.Add,
            trayAvailable: true,
            scheduleTimer: scheduler.Schedule);

        using (lifecycle)
        {
            lifecycle.OnWindowShown();
            lifecycle.OnWebViewAttached();
            await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
            Assert.False(bridge.ShouldRetainWebView);

            // Draft, password input, open dialog, and active operation each retain WebView.
            string[] retainingMessages =
            [
                """{"type":"uiLifecycleState","payload":{"hasUnsavedDraft":true,"hasPasswordInput":false,"hasOpenDialog":false,"hasActiveOperation":false}}""",
                """{"type":"uiLifecycleState","payload":{"hasUnsavedDraft":false,"hasPasswordInput":true,"hasOpenDialog":false,"hasActiveOperation":false}}""",
                """{"type":"uiLifecycleState","payload":{"hasUnsavedDraft":false,"hasPasswordInput":false,"hasOpenDialog":true,"hasActiveOperation":false}}""",
                """{"type":"uiLifecycleState","payload":{"hasUnsavedDraft":false,"hasPasswordInput":false,"hasOpenDialog":false,"hasActiveOperation":true}}"""
            ];

            foreach (var msg in retainingMessages)
            {
                await bridge.HandleIncomingMessageAsync(msg);
                Assert.True(bridge.ShouldRetainWebView);
                lifecycle.OnWindowHiddenToTray();
                Assert.False(lifecycle.HasPendingRelease);
                lifecycle.OnWindowShown();
            }

            // Clearing all flags while hidden arms the release timer.
            lifecycle.OnWindowHiddenToTray();
            Assert.False(lifecycle.HasPendingRelease);

            await bridge.HandleIncomingMessageAsync(
                """{"type":"uiLifecycleState","payload":{"hasUnsavedDraft":false,"hasPasswordInput":false,"hasOpenDialog":false,"hasActiveOperation":false}}""");
            Assert.False(bridge.ShouldRetainWebView);
            Assert.True(lifecycle.HasPendingRelease);

            // ResetUiReady clears stale client retention flags (e.g. after WebView crash/detach).
            await bridge.HandleIncomingMessageAsync(
                """{"type":"uiLifecycleState","payload":{"hasUnsavedDraft":true,"hasPasswordInput":true,"hasOpenDialog":true,"hasActiveOperation":true}}""");
            Assert.True(bridge.ShouldRetainWebView);
            bridge.ResetUiReady();
            Assert.False(bridge.ShouldRetainWebView);
        }
    }

    [Fact]
    public async Task WebViewBridge_HostOperationsPendingImportAndCancelImport_RetainUntilComplete()
    {
        var tempBackup = Path.Combine(Path.GetTempPath(), $"mc_lifecycle_backup_{Guid.NewGuid():N}.json");
        var creds = new InMemoryCredentialStore();
        var logger = new CapturingTestLogger();
        var mailbox = new MailboxConfig
        {
            Id = "mb-1",
            DisplayName = "Work",
            PresetId = ProviderPresets.GmailId,
            ImapHost = "imap.gmail.com",
            ImapPort = 993,
            SecurityMode = ImapSecurityMode.SslOnConnect,
            Username = "work@example.test",
            Enabled = true
        };
        creds.SavePassword(mailbox.Id, mailbox.Username, "synthetic-secret-1234");
        var settings = new AppSettings { Mailboxes = [mailbox] };
        SettingsBackup.Export(tempBackup, settings);

        var testStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTest = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var factory = new SyntheticImapClientFactory();
        factory.Register(mailbox.Id, new SyntheticMailboxBehavior(initialUnread: 1)
        {
            ExpectedPassword = "synthetic-secret-1234",
            OnBeforeGetUnreadAsync = async ct =>
            {
                testStarted.TrySetResult(true);
                await releaseTest.Task.WaitAsync(ct);
            }
        });

        var fileDialogStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var fileDialogResult = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        await using var coordinator = new MailMonitorCoordinator(factory, creds, logger: logger);
        using var bridge = new WebViewBridge(
            initialSettings: settings,
            initialState: coordinator.CurrentState,
            credentialStore: creds,
            webLauncher: new StubWebLauncher(),
            coordinator: coordinator,
            logger: logger,
            onSettingsCommitted: (next, _, _) => settings = next.Clone(),
            onHideWindow: () => { },
            postJsonToUi: _ => { },
            chooseBackupFile: async _ =>
            {
                fileDialogStarted.TrySetResult(true);
                return await fileDialogResult.Task;
            });

        try
        {
            await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
            Assert.False(bridge.ShouldRetainWebView);

            // 1. In-flight testConnection retains WebView until it finishes.
            var testTask = bridge.HandleIncomingMessageAsync(JsonSerializer.Serialize(new
            {
                type = "testConnection",
                requestId = "test-1",
                payload = new
                {
                    isNew = false,
                    config = new
                    {
                        id = mailbox.Id,
                        displayName = mailbox.DisplayName,
                        presetId = mailbox.PresetId,
                        imapHost = mailbox.ImapHost,
                        imapPort = mailbox.ImapPort,
                        securityMode = "sslOnConnect",
                        username = mailbox.Username,
                        folderName = "INBOX",
                        webmailUrl = "https://mail.google.com/mail/u/0/",
                        notificationsEnabled = true,
                        useIdle = true,
                        enabled = true
                    },
                    password = (string?)null
                }
            }));

            await testStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(bridge.ShouldRetainWebView);

            releaseTest.TrySetResult(true);
            await testTask.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(bridge.ShouldRetainWebView);

            // 2. Native file dialog (previewImport) retains WebView while open AND while confirmation is pending.
            var importTask = bridge.HandleIncomingMessageAsync("""{"type":"previewImport","requestId":"imp-1"}""");
            await fileDialogStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(bridge.ShouldRetainWebView);

            fileDialogResult.TrySetResult(tempBackup);
            await importTask.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(bridge.ShouldRetainWebView);

            // 3. Dismissing import preview sends cancelImport, clearing retention.
            await bridge.HandleIncomingMessageAsync("""{"type":"cancelImport"}""");
            Assert.False(bridge.ShouldRetainWebView);
        }
        finally
        {
            if (File.Exists(tempBackup))
            {
                File.Delete(tempBackup);
            }
        }
    }

    [Fact]
    public async Task WebViewBridge_TrayStateUpdatesAndPendingCommand_SurviveDetachAndRebootstrap()
    {
        var creds = new InMemoryCredentialStore();
        var logger = new CapturingTestLogger();
        var settings = new AppSettings { Language = AppLanguages.English, Skin = AppSkin.Black };
        var outgoing = new List<string>();
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

        await using var coordinator = new MailMonitorCoordinator(new SyntheticImapClientFactory(), creds, logger: logger);
        using var bridge = new WebViewBridge(
            initialSettings: settings,
            initialState: coordinator.CurrentState,
            credentialStore: creds,
            webLauncher: new StubWebLauncher(),
            coordinator: coordinator,
            logger: logger,
            onSettingsCommitted: (next, _, _) => settings = next.Clone(),
            onHideWindow: () => { },
            postJsonToUi: outgoing.Add,
            clock: () => now);

        // Initial attach then detach (simulating 20s idle release in tray).
        await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
        outgoing.Clear();
        bridge.ResetUiReady();

        // Tray changes and tray "Add first mailbox…" command happen while WebView is released.
        var pauseUntil = now.AddHours(1);
        bridge.SyncLanguage(AppLanguages.Russian);
        bridge.SyncTheme(AppSkin.Dark);
        bridge.SyncAutoStartToggle(true);
        bridge.SyncGlobalNotificationToggles(soundEnabled: false, systemNotificationsEnabled: true);
        bridge.SyncNotificationsPausedUntil(pauseUntil);
        bridge.RequestAddMailboxFlow(ProviderPresets.YandexId);

        Assert.Empty(outgoing);
        Assert.True(bridge.ShouldRetainWebView);

        // Lazy WebView recreation sends ready -> bootstrap reflects every tray change and pending command.
        await bridge.HandleIncomingMessageAsync("""{"type":"ready"}""");
        var bootstrapRaw = Assert.Single(outgoing);
        using var doc = JsonDocument.Parse(bootstrapRaw);
        Assert.Equal("bootstrap", doc.RootElement.GetProperty("type").GetString());

        var payload = doc.RootElement.GetProperty("payload");
        var bootSettings = payload.GetProperty("settings");
        Assert.Equal(AppLanguages.Russian, bootSettings.GetProperty("language").GetString());
        Assert.Equal("dark", bootSettings.GetProperty("skin").GetString());
        Assert.True(bootSettings.GetProperty("launchOnStartup").GetBoolean());
        Assert.False(bootSettings.GetProperty("soundEnabled").GetBoolean());
        Assert.True(bootSettings.GetProperty("systemNotificationsEnabled").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(bootSettings.GetProperty("notificationsPausedUntilUtc").GetString()));

        var pending = payload.GetProperty("pendingAction");
        Assert.Equal("addMailbox", pending.GetProperty("type").GetString());
        Assert.Equal(ProviderPresets.YandexId, pending.GetProperty("presetId").GetString());
        Assert.False(bridge.ShouldRetainWebView);
    }
}
