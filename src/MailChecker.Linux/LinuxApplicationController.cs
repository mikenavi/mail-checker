using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;
using MailChecker.Linux.Native;
using MailChecker.Linux.Platform;
using MailChecker.Linux.UI;

namespace MailChecker.Linux;

/// <summary>
/// Main tray-first Linux application controller coordinating MailMonitorCoordinator,
/// StatusNotifierItem + DBusMenu, X11 GtkStatusIcon fallback, desktop notifications,
/// sound alerts, XDG autostart sync, and the GTK + WebKitGTK settings window.
/// </summary>
internal sealed class LinuxApplicationController : IDisposable
{
    private const uint TrayDetectionGraceMs = 1500;

    private readonly ISettingsStore _settingsStore;
    private readonly SettingsWriter _writer;
    private readonly ICredentialStore _credentialStore;
    private readonly IAutoStartService _autoStartService;
    private readonly IWebLauncher _webLauncher;
    private readonly ISoundNotifier _soundNotifier;
    private readonly MailMonitorCoordinator _coordinator;
    private readonly IAppLogger _logger;
    private readonly bool _startMinimized;
    private readonly GitHubReleaseUpdateChecker _updateChecker = new();
    private readonly NotificationPauseExpiryScheduler _pauseExpiryScheduler = new();

    private IntPtr _sessionBus;
    private StatusNotifierTrayHost? _sniTray;
    private GtkTrayPopupPresenter? _gtkTray;
    private LinuxDesktopNotifier? _notifier;
    private LinuxMainWindow? _mainWindow;

    private AppSettings _settings;
    private AggregatedMailState _currentState;
    private DateTimeOffset _lastSoundPlayedUtc = DateTimeOffset.MinValue;
    private bool _sniAvailable;
    private bool _x11TrayEmbedded;
    private bool _trayGraceCompleted;
    private bool _exiting;
    private bool _disposed;

    public bool IsTrayAvailable => _sniAvailable || _x11TrayEmbedded;

    public LinuxApplicationController(
        ISettingsStore settingsStore,
        ICredentialStore credentialStore,
        IAutoStartService autoStartService,
        IWebLauncher webLauncher,
        ISoundNotifier soundNotifier,
        MailMonitorCoordinator coordinator,
        IAppLogger logger,
        bool startMinimized)
    {
        _settingsStore = settingsStore;
        _writer = new SettingsWriter(settingsStore, credentialStore, autoStartService);
        _credentialStore = credentialStore;
        _autoStartService = autoStartService;
        _webLauncher = webLauncher;
        _soundNotifier = soundNotifier;
        _coordinator = coordinator;
        _logger = logger;
        _startMinimized = startMinimized;

        _settings = settingsStore.Load();
        if (_settings.NotificationsPausedUntilUtc.HasValue &&
            !NotificationPauseSchedule.IsActive(_settings.NotificationsPausedUntilUtc, DateTimeOffset.UtcNow))
        {
            _settings.NotificationsPausedUntilUtc = null;
        }
        AppStrings.CurrentLanguage = _settings.Language;
        TrySyncAutoStartOnStartup();

        _currentState = _coordinator.CurrentState;
    }

    public void Start()
    {
        _sessionBus = GLibNative.g_bus_get_sync(GLibNative.GBusTypeSession, IntPtr.Zero, out var busErr);
        if (busErr != IntPtr.Zero)
        {
            var errMsg = GLibNative.ConsumeGError(ref busErr);
            _logger.Warn($"Session D-Bus unavailable; falling back to GTK/window mode: {errMsg}");
            _sessionBus = IntPtr.Zero;
        }

        _gtkTray = new GtkTrayPopupPresenter(
            onMenuAction: HandleTrayMenuAction,
            onLeftClick: () => HandlePrimaryTrayActivate(0, 0),
            onMiddleClick: () => HandleMiddleTrayActivate(0, 0),
            onRightClick: () => HandleContextMenuActivate(0, 0),
            onStatusIconEmbeddedChanged: OnX11StatusIconEmbeddedChanged);
        _gtkTray.ApplyThemeAndMenuSize(_settings);

        if (_sessionBus != IntPtr.Zero)
        {
            _notifier = new LinuxDesktopNotifier(
                _sessionBus,
                onNotificationActivated: OnNotificationActivated,
                logger: _logger);

            _sniTray = new StatusNotifierTrayHost(
                sessionBusConnection: _sessionBus,
                initialSettings: _settings,
                initialState: _currentState,
                onActivate: HandlePrimaryTrayActivate,
                onSecondaryActivate: HandleMiddleTrayActivate,
                onContextMenu: HandleContextMenuActivate,
                onMenuAction: HandleTrayMenuAction,
                onWatcherAvailabilityChanged: OnSniWatcherAvailabilityChanged,
                logger: _logger);

            if (!_sniTray.Start())
            {
                _sniTray.Dispose();
                _sniTray = null;
                EnableX11TrayFallback();
            }
        }
        else
        {
            EnableX11TrayFallback();
        }

        _coordinator.StateChanged += OnCoordinatorStateChanged;
        _coordinator.MailIncreased += OnCoordinatorMailIncreased;

        _coordinator.ApplySettings(_settings);
        _currentState = _coordinator.CurrentState;
        UpdateTrayVisuals(_currentState);
        SchedulePauseExpiryIfNeeded();

        // Open settings on first run (0 mailboxes) unless launched with --minimized.
        if (!_startMinimized && _settings.Mailboxes.Count == 0)
        {
            ShowMainWindow();
        }

        // After a brief startup grace period, if neither SNI nor an X11 tray embedded the icon,
        // update fallback status and surface the settings window so the user always has access.
        GLibNative.ScheduleOnceOnMainLoop(TrayDetectionGraceMs, OnTrayStartupGraceElapsed);
    }

    public void RequestActivateFromIpc()
    {
        GLibNative.PostToMainLoop(ShowMainWindow);
    }

    public void RequestExitFromSignal(string reason)
    {
        GLibNative.PostToMainLoop(() =>
        {
            _logger.Info($"Received shutdown request ({reason}).");
            ExitApplication();
        });
    }

    private void OnTrayStartupGraceElapsed()
    {
        if (_exiting || _disposed)
        {
            return;
        }

        _trayGraceCompleted = true;

        if (!_sniAvailable)
        {
            EnableX11TrayFallback();
        }

        var trayAvailable = IsTrayAvailable;
        _mainWindow?.UpdateTrayAvailability(trayAvailable);

        if (!trayAvailable)
        {
            _logger.Info("No Linux system tray detected; keeping settings window accessible.");
            if (!_startMinimized)
            {
                ShowMainWindow();
            }
        }
    }

    private void OnSniWatcherAvailabilityChanged(bool available)
    {
        if (_exiting || _disposed)
        {
            return;
        }

        _sniAvailable = available;
        if (available)
        {
            _x11TrayEmbedded = false;
            _gtkTray?.SetX11StatusIconEnabled(false, _currentState, _settings.Language);
            _sniTray?.Update(_settings, _currentState);
        }
        else
        {
            EnableX11TrayFallback();
        }

        if (_trayGraceCompleted || available)
        {
            _mainWindow?.UpdateTrayAvailability(IsTrayAvailable);
        }
    }

    private void OnX11StatusIconEmbeddedChanged(bool embedded)
    {
        if (_exiting || _disposed)
        {
            return;
        }

        _x11TrayEmbedded = embedded;
        if (_trayGraceCompleted || embedded)
        {
            _mainWindow?.UpdateTrayAvailability(IsTrayAvailable);
        }
    }

    private void EnableX11TrayFallback()
    {
        if (_gtkTray is null || _sniAvailable)
        {
            return;
        }

        _gtkTray.SetX11StatusIconEnabled(true, _currentState, _settings.Language);
        _x11TrayEmbedded = _gtkTray.IsStatusIconEmbedded;
    }

    private void TrySyncAutoStartOnStartup()
    {
        try
        {
            var syncResult = AutoStartSynchronizer.SyncOnStartup(_autoStartService, isPrimaryInstance: true);
            _settings.LaunchOnStartup = syncResult.IsEnabled;
            if (syncResult.Updated)
            {
                _logger.Info("Updated Linux XDG autostart desktop entry for current executable path.");
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Failed to sync Linux XDG autostart state: {ex.Message}");
            try
            {
                _settings.LaunchOnStartup = _autoStartService.IsEnabled();
            }
            catch
            {
                // Preserve existing flag value.
            }
        }
    }

    private void HandlePrimaryTrayActivate(int x, int y)
    {
        if (_exiting || _disposed)
        {
            return;
        }

        _gtkTray?.ShowMailboxPopup(_coordinator.CurrentState, _settings, x, y);
    }

    private void HandleMiddleTrayActivate(int x, int y)
    {
        if (_exiting || _disposed)
        {
            return;
        }

        var firstUnread = TrayMenuModelBuilder.FindMiddleClickMailbox(_coordinator.CurrentState);
        if (firstUnread is not null)
        {
            OpenMailbox(firstUnread);
            return;
        }

        _gtkTray?.ShowMailboxPopup(_coordinator.CurrentState, _settings, x, y);
    }

    private void HandleContextMenuActivate(int x, int y)
    {
        if (_exiting || _disposed)
        {
            return;
        }

        if (_settings.NotificationsPausedUntilUtc.HasValue &&
            !NotificationPauseSchedule.IsActive(_settings.NotificationsPausedUntilUtc, DateTimeOffset.UtcNow))
        {
            HandlePauseExpiredOnMainLoop();
        }

        _gtkTray?.ShowServiceMenu(_settings, _coordinator.CurrentState, x, y);
    }

    private void HandleTrayMenuAction(TrayMenuNode node)
    {
        if (_exiting || _disposed)
        {
            return;
        }

        switch (node.ActionKind)
        {
            case TrayMenuActionKind.OpenMailbox:
                if (!string.IsNullOrWhiteSpace(node.ActionArg))
                {
                    var mailbox = _coordinator.CurrentState.Mailboxes.FirstOrDefault(
                        m => string.Equals(m.MailboxId, node.ActionArg, StringComparison.OrdinalIgnoreCase));
                    if (mailbox is not null)
                    {
                        OpenMailbox(mailbox);
                    }
                }
                break;

            case TrayMenuActionKind.AddFirstMailbox:
                ShowMainWindow();
                _mainWindow?.OpenAddMailboxFlow();
                break;

            case TrayMenuActionKind.CheckNow:
                _coordinator.TriggerManualRefreshAll();
                break;

            case TrayMenuActionKind.ManageMailboxes:
                ShowMainWindow();
                break;

            case TrayMenuActionKind.ToggleNotifications:
                ToggleGlobalNotificationsFromTray();
                break;

            case TrayMenuActionKind.PauseNotificationsOneHour:
                SetNotificationPauseFromTray(NotificationPausePreset.OneHour);
                break;

            case TrayMenuActionKind.PauseNotificationsUntilMorning:
                SetNotificationPauseFromTray(NotificationPausePreset.UntilMorning);
                break;

            case TrayMenuActionKind.ResumeNotifications:
                SetNotificationPauseFromTray(NotificationPausePreset.Resume);
                break;

            case TrayMenuActionKind.ToggleAutoStart:
                ToggleAutoStartFromTray();
                break;

            case TrayMenuActionKind.SetLanguage:
                if (!string.IsNullOrWhiteSpace(node.ActionArg))
                {
                    SwitchLanguageFromTray(node.ActionArg);
                }
                break;

            case TrayMenuActionKind.SetSkin:
                if (Enum.TryParse<AppSkin>(node.ActionArg, out var skin) && skin != _settings.Skin)
                {
                    var next = _settings.Clone();
                    next.Skin = skin;
                    if (TryCommitFromTray(next)) _mainWindow?.ApplyTheme(skin, fromTray: true);
                }
                break;

            case TrayMenuActionKind.Exit:
                ExitApplication();
                break;
        }
    }

    private void OpenMailbox(MailboxSnapshot mailbox)
    {
        if (!_webLauncher.TryOpen(mailbox.WebmailUrl, out var error))
        {
            _notifier?.Show(
                mailbox.DisplayName,
                error ?? AppStrings.TrayOpenMailboxUrlMissing(_settings.Language),
                clickWebmailUrl: null,
                language: _settings.Language,
                isWarning: true,
                timeoutMs: 4000);
        }
    }

    private void OnNotificationActivated(string? webmailUrl)
    {
        if (_exiting || _disposed)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(webmailUrl))
        {
            _webLauncher.TryOpen(webmailUrl, out _);
        }
        else
        {
            ShowMainWindow();
        }
    }

    private void OnCoordinatorStateChanged(object? sender, AggregatedMailState state)
    {
        GLibNative.PostToMainLoop(() =>
        {
            if (_exiting || _disposed)
            {
                return;
            }

            _currentState = state;
            UpdateTrayVisuals(state);
            _mainWindow?.UpdateLiveState(state);
        });
    }

    private void OnCoordinatorMailIncreased(object? sender, MailIncreaseNotification notification)
    {
        GLibNative.PostToMainLoop(() =>
        {
            if (_exiting || _disposed)
            {
                return;
            }

            if (notification.ShouldPlaySound)
            {
                var now = DateTimeOffset.UtcNow;
                if (now - _lastSoundPlayedUtc >= TimeSpan.FromSeconds(2))
                {
                    _lastSoundPlayedUtc = now;
                    _soundNotifier.PlayNewMailSound(_settings.CustomSoundPath);
                }
            }

            if (notification.ShouldShowSystemNotification)
            {
                var (title, body) = UnreadNotificationEngine.FormatNotificationText(notification, _settings.Language);
                _notifier?.Show(
                    title,
                    body,
                    clickWebmailUrl: notification.WebmailUrl,
                    language: _settings.Language,
                    isWarning: false,
                    timeoutMs: 5000);
            }
        });
    }

    private void UpdateTrayVisuals(AggregatedMailState state)
    {
        _sniTray?.Update(_settings, state);
        _gtkTray?.UpdateX11StatusIcon(state, _settings.Language);
    }

    private void ToggleGlobalNotificationsFromTray()
    {
        var next = _settings.Clone();
        next.ToggleGlobalNotificationsFromTray();
        if (TryCommitFromTray(next))
        {
            _mainWindow?.SyncGlobalNotificationToggles(
                next.SoundEnabled,
                next.SystemNotificationsEnabled,
                next.RestoreSoundEnabled,
                next.RestoreSystemNotificationsEnabled);
        }
    }

    private void SetNotificationPauseFromTray(NotificationPausePreset preset)
    {
        var next = _settings.Clone();
        next.NotificationsPausedUntilUtc = NotificationPauseSchedule.CalculatePauseUntilUtc(preset, DateTimeOffset.UtcNow);
        if (TryCommitFromTray(next))
        {
            _mainWindow?.SyncNotificationsPausedUntil(next.NotificationsPausedUntilUtc);
        }
    }

    private void SchedulePauseExpiryIfNeeded()
    {
        var activeUntil = NotificationPauseSchedule.NormalizeActive(_settings.NotificationsPausedUntilUtc, DateTimeOffset.UtcNow);
        _pauseExpiryScheduler.Schedule(activeUntil, () => GLibNative.PostToMainLoop(HandlePauseExpiredOnMainLoop));
    }

    private void HandlePauseExpiredOnMainLoop()
    {
        if (_exiting || _disposed || !_settings.NotificationsPausedUntilUtc.HasValue)
        {
            return;
        }

        if (NotificationPauseSchedule.IsActive(_settings.NotificationsPausedUntilUtc, DateTimeOffset.UtcNow))
        {
            SchedulePauseExpiryIfNeeded();
            return;
        }

        _settings.NotificationsPausedUntilUtc = null;
        _coordinator.ApplySettings(_settings);
        _currentState = _coordinator.CurrentState;
        UpdateTrayVisuals(_currentState);
        _mainWindow?.SyncNotificationsPausedUntil(null);
    }

    private async Task<TestNotificationResult> SendTestNotificationAsync(string language)
    {
        TestNotificationResult result = new(false, AppStrings.TestNotificationUnavailable(language));
        await GLibNative.RunOnMainLoopAsync(() =>
        {
            if (_exiting || _disposed)
            {
                result = new TestNotificationResult(false, AppStrings.TestNotificationUnavailable(language));
                return;
            }

            _soundNotifier.PlayNewMailSound(_settings.CustomSoundPath);
            if (_notifier is null)
            {
                result = new TestNotificationResult(false, AppStrings.TestNotificationDbusUnavailable(language));
                return;
            }

            _notifier.Show(
                AppStrings.TestNotificationTitle(language),
                AppStrings.TestNotificationBody(language),
                clickWebmailUrl: null,
                language: language,
                isWarning: false,
                timeoutMs: 5000);
            result = new TestNotificationResult(true);
        }).ConfigureAwait(false);

        return result;
    }

    private void ToggleAutoStartFromTray()
    {
        var next = _settings.Clone();
        next.LaunchOnStartup = !next.LaunchOnStartup;
        if (TryCommitFromTray(next))
        {
            _mainWindow?.SyncAutoStartToggle(next.LaunchOnStartup);
        }
    }

    private void SwitchLanguageFromTray(string language)
    {
        var normalized = AppLanguages.Normalize(language);
        if (string.Equals(_settings.Language, normalized, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var next = _settings.Clone();
        next.Language = normalized;
        if (TryCommitFromTray(next))
        {
            _mainWindow?.SyncLanguage(normalized);
        }
    }

    private bool TryCommitFromTray(AppSettings next)
    {
        try
        {
            CommitSettings(next, null, null);
            return true;
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to apply settings change from tray.", ex);
            _notifier?.Show(
                AppStrings.TraySettingsNotSavedTitle(_settings.Language),
                ex.Message,
                clickWebmailUrl: null,
                language: _settings.Language,
                isWarning: true,
                timeoutMs: 4000);
            return false;
        }
    }

    private async Task CommitSettingsFromWebViewAsync(AppSettings next, string? mailboxId, string? password)
    {
        if (mailboxId is null || string.IsNullOrEmpty(password))
        {
            await GLibNative.RunOnMainLoopAsync(() =>
            {
                if (_exiting || _disposed)
                {
                    return;
                }

                CommitSettings(next, null, null);
            }).ConfigureAwait(false);
            return;
        }

        AppSettings? currentSnapshot = null;
        var nextCopy = next.Clone();
        nextCopy.Normalize();

        await GLibNative.RunOnMainLoopAsync(() =>
        {
            if (_exiting || _disposed)
            {
                return;
            }

            currentSnapshot = _settings.Clone();
        }).ConfigureAwait(false);

        if (currentSnapshot is null)
        {
            return;
        }

        // Persist password via libsecret and settings.json off the GTK main thread so
        // keyring unlock prompts or slow D-Bus replies never freeze the tray/UI loop.
        await Task.Run(() => _writer.Save(currentSnapshot, nextCopy, mailboxId, password)).ConfigureAwait(false);

        await GLibNative.RunOnMainLoopAsync(() =>
        {
            if (_exiting || _disposed)
            {
                return;
            }

            var effectiveNext = nextCopy;
            if (!HasSameGlobalSettings(_settings, currentSnapshot))
            {
                effectiveNext = _settings.Clone();
                effectiveNext.Mailboxes = nextCopy.Mailboxes.Select(m => m.Clone()).ToList();
                effectiveNext.Normalize();
                _settingsStore.Save(effectiveNext);
            }

            ApplyCommittedSettingsOnMainLoop(effectiveNext, mailboxId, password);
        }).ConfigureAwait(false);
    }

    private void CommitSettings(AppSettings next, string? mailboxId, string? password)
    {
        next.Normalize();
        _writer.Save(_settings, next, mailboxId, password);
        ApplyCommittedSettingsOnMainLoop(next, mailboxId, password);
    }

    private void ApplyCommittedSettingsOnMainLoop(AppSettings next, string? mailboxId, string? password)
    {
        var previousLanguage = _settings.Language;
        var previousMenuSize = _settings.TrayMenuSize;
        var themeChanged = next.Skin != _settings.Skin;

        _settings = next.Clone();
        AppStrings.CurrentLanguage = _settings.Language;

        if (themeChanged ||
            !string.Equals(previousMenuSize, _settings.TrayMenuSize, StringComparison.OrdinalIgnoreCase))
        {
            _gtkTray?.ApplyThemeAndMenuSize(_settings);
        }

        if (themeChanged)
        {
            _mainWindow?.ApplyTheme(_settings.Skin);
        }

        var restart = mailboxId is not null && !string.IsNullOrEmpty(password)
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) { mailboxId }
            : null;

        _coordinator.ApplySettings(_settings, restart);
        _currentState = _coordinator.CurrentState;
        SchedulePauseExpiryIfNeeded();

        if (!string.Equals(previousLanguage, _settings.Language, StringComparison.OrdinalIgnoreCase))
        {
            _mainWindow?.ApplyLanguage(_settings.Language);
        }

        UpdateTrayVisuals(_currentState);
    }

    private static bool HasSameGlobalSettings(AppSettings a, AppSettings b) =>
        a.Skin == b.Skin &&
        string.Equals(a.Language, b.Language, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(a.TrayMenuSize, b.TrayMenuSize, StringComparison.OrdinalIgnoreCase) &&
        a.PollIntervalSeconds == b.PollIntervalSeconds &&
        a.SoundEnabled == b.SoundEnabled &&
        a.SystemNotificationsEnabled == b.SystemNotificationsEnabled &&
        a.RestoreSoundEnabled == b.RestoreSoundEnabled &&
        a.RestoreSystemNotificationsEnabled == b.RestoreSystemNotificationsEnabled &&
        a.NotificationsPausedUntilUtc == b.NotificationsPausedUntilUtc &&
        a.LaunchOnStartup == b.LaunchOnStartup &&
        string.Equals(a.CustomSoundPath, b.CustomSoundPath, StringComparison.Ordinal);

    private void ShowMainWindow()
    {
        if (_exiting || _disposed)
        {
            return;
        }

        _gtkTray?.ClosePopups();

        if (_mainWindow is null)
        {
            var effectiveTrayAvailable = _trayGraceCompleted ? IsTrayAvailable : (IsTrayAvailable || _sniTray is not null);
            _mainWindow = new LinuxMainWindow(
                initialSettings: _settings,
                initialState: _currentState,
                credentialStore: _credentialStore,
                webLauncher: _webLauncher,
                coordinator: _coordinator,
                logger: _logger,
                onSettingsCommitted: CommitSettings,
                onQuitApplication: ExitApplication,
                trayAvailable: effectiveTrayAvailable,
                onSettingsCommittedAsync: CommitSettingsFromWebViewAsync,
                updateChecker: _updateChecker,
                sendTestNotificationAsync: SendTestNotificationAsync);
        }

        _mainWindow.ShowAndFocus();
    }

    public void ExitApplication()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        _logger.Info("Shutting down MailChecker (Linux).");
        _pauseExpiryScheduler.Cancel();

        _coordinator.StateChanged -= OnCoordinatorStateChanged;
        _coordinator.MailIncreased -= OnCoordinatorMailIncreased;

        _gtkTray?.ClosePopups();
        _sniTray?.Dispose();
        _sniTray = null;

        _gtkTray?.Dispose();
        _gtkTray = null;

        _notifier?.Dispose();
        _notifier = null;

        if (_mainWindow is not null)
        {
            _mainWindow.AllowApplicationExit();
            _mainWindow.Dispose();
            _mainWindow = null;
        }

        try
        {
            _coordinator.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Never block shutdown on hung remote sockets.
        }

        GtkNative.gtk_main_quit();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pauseExpiryScheduler.Dispose();
        _updateChecker.Dispose();
        _sniTray?.Dispose();
        _gtkTray?.Dispose();
        _notifier?.Dispose();
        _mainWindow?.Dispose();

        if (_sessionBus != IntPtr.Zero)
        {
            GLibNative.g_object_unref(_sessionBus);
            _sessionBus = IntPtr.Zero;
        }
    }
}
