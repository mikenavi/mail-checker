using System.Runtime.InteropServices;
using MailChecker.Core.Icons;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;
using MailChecker.Core.WebView;
using MailChecker.Mac.Native;
using MailChecker.Mac.Platform;
using MailChecker.Mac.UI;

namespace MailChecker.Mac;

/// <summary>
/// Main menu-bar-first macOS application controller coordinating MailMonitorCoordinator,
/// AppKit NSStatusItem + NSMenu, UNUserNotificationCenter, NSSound, LaunchAgent autostart,
/// Keychain credential storage, and the NSWindow + WKWebView settings interface.
/// </summary>
internal sealed class MacApplicationController : IDisposable
{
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
    private readonly MacDesktopNotifier _notifier;

    // Pinned delegate fields so unmanaged callbacks remain valid for the entire app lifetime.
    private readonly McMacVoidCallback _onLaunchedCb;
    private readonly McMacVoidCallback _onActivateCb;
    private readonly McMacVoidCallback _onQuitRequestedCb;
    private readonly McMacVoidCallback _onSettingsShortcutCb;
    private readonly McMacIntCallback _onStatusClickCb;
    private readonly McMacIntCallback _onMenuItemClickedCb;
    private readonly McMacIntCallback _onAppearanceChangedCb;
    private readonly McMacBoolCallback _onWindowShouldCloseCb;
    private readonly McMacScriptMessageCallback _onScriptMessageCb;
    private readonly McMacSchemeRequestCallback _onSchemeRequestCb;
    private readonly McMacUrlPolicyCallback _onNavigationPolicyCb;
    private readonly McMacUrlPolicyCallback _onResponsePolicyCb;
    private readonly McMacVoidCallback _onWebProcessTerminatedCb;
    private readonly McMacVoidCallback _onFallbackRetryCb;
    private readonly McMacVoidCallback _onFallbackQuitCb;
    private readonly McMacStringCallback _onNotificationClickedCb;

    private MacMainWindow? _mainWindow;
    private AppSettings _settings;
    private AggregatedMailState _currentState;
    private Dictionary<int, MacMenuNode> _activeMenuNodes = new();
    private DateTimeOffset _lastSoundPlayedUtc = DateTimeOffset.MinValue;
    private bool _statusItemAvailable;
    private bool _isDarkMenuBar = true;
    private int _launched;
    private int _pendingActivate;
    private int _pendingExit;
    private bool _exiting;
    private bool _disposed;

    public MacApplicationController(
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
        _notifier = new MacDesktopNotifier(logger);

        _settings = settingsStore.Load();
        if (_settings.NotificationsPausedUntilUtc.HasValue &&
            !NotificationPauseSchedule.IsActive(_settings.NotificationsPausedUntilUtc, DateTimeOffset.UtcNow))
        {
            _settings.NotificationsPausedUntilUtc = null;
        }

        AppStrings.CurrentLanguage = _settings.Language;
        TrySyncAutoStartOnStartup();
        _currentState = _coordinator.CurrentState;

        _onLaunchedCb = OnAppLaunched;
        _onActivateCb = ShowMainWindow;
        _onQuitRequestedCb = ExitApplication;
        _onSettingsShortcutCb = ShowMainWindow;
        _onStatusClickCb = OnStatusItemClicked;
        _onMenuItemClickedCb = OnNativeMenuItemClicked;
        _onAppearanceChangedCb = OnMenuBarAppearanceChanged;
        _onWindowShouldCloseCb = OnWindowShouldClose;
        _onScriptMessageCb = OnScriptMessage;
        _onSchemeRequestCb = OnSchemeRequest;
        _onNavigationPolicyCb = OnNavigationPolicy;
        _onResponsePolicyCb = OnResponsePolicy;
        _onWebProcessTerminatedCb = OnWebProcessTerminated;
        _onFallbackRetryCb = OnFallbackRetry;
        _onFallbackQuitCb = ExitApplication;
        _onNotificationClickedCb = OnNotificationClicked;
    }

    public bool InitializeNativeApp()
    {
        var callbacks = new McMacAppCallbacks
        {
            OnLaunched = Marshal.GetFunctionPointerForDelegate(_onLaunchedCb),
            OnActivate = Marshal.GetFunctionPointerForDelegate(_onActivateCb),
            OnQuitRequested = Marshal.GetFunctionPointerForDelegate(_onQuitRequestedCb),
            OnSettingsShortcut = Marshal.GetFunctionPointerForDelegate(_onSettingsShortcutCb),
            OnStatusClick = Marshal.GetFunctionPointerForDelegate(_onStatusClickCb),
            OnMenuItemClicked = Marshal.GetFunctionPointerForDelegate(_onMenuItemClickedCb),
            OnAppearanceChanged = Marshal.GetFunctionPointerForDelegate(_onAppearanceChangedCb),
            OnWindowShouldClose = Marshal.GetFunctionPointerForDelegate(_onWindowShouldCloseCb),
            OnScriptMessage = Marshal.GetFunctionPointerForDelegate(_onScriptMessageCb),
            OnSchemeRequest = Marshal.GetFunctionPointerForDelegate(_onSchemeRequestCb),
            OnNavigationPolicy = Marshal.GetFunctionPointerForDelegate(_onNavigationPolicyCb),
            OnResponsePolicy = Marshal.GetFunctionPointerForDelegate(_onResponsePolicyCb),
            OnWebProcessTerminated = Marshal.GetFunctionPointerForDelegate(_onWebProcessTerminatedCb),
            OnFallbackRetry = Marshal.GetFunctionPointerForDelegate(_onFallbackRetryCb),
            OnFallbackQuit = Marshal.GetFunctionPointerForDelegate(_onFallbackQuitCb),
            OnNotificationClicked = Marshal.GetFunctionPointerForDelegate(_onNotificationClickedCb)
        };

        var appIconRgba = MacIconRenderer.RenderAppIconRgba();
        return MacNative.mc_mac_app_init(
            ref callbacks,
            AppStrings.AppName(_settings.Language),
            EmbeddedWebAssets.ContentSecurityPolicy,
            appIconRgba,
            BirdIcon.AppIconSize,
            BirdIcon.AppIconSize) != 0;
    }

    public void RunMainLoop() => MacNative.mc_mac_app_run();

    public void RequestActivateFromIpc()
    {
        if (Volatile.Read(ref _launched) == 0)
        {
            Interlocked.Exchange(ref _pendingActivate, 1);
            return;
        }

        MacNative.PostToMainThread(ShowMainWindow);
    }

    public void RequestExitFromSignal(string reason)
    {
        if (Volatile.Read(ref _launched) == 0)
        {
            Interlocked.Exchange(ref _pendingExit, 1);
            return;
        }

        MacNative.PostToMainThread(() =>
        {
            _logger.Info($"Received shutdown request ({reason}).");
            ExitApplication();
        });
    }

    private void OnAppLaunched()
    {
        Volatile.Write(ref _launched, 1);

        if (Interlocked.Exchange(ref _pendingExit, 0) == 1)
        {
            _logger.Info("Received shutdown request before launch completed.");
            ExitApplication();
            return;
        }

        UpdateNativeMainMenuTitles(_settings.Language);

        _statusItemAvailable = MacNative.mc_mac_status_item_create() != 0;
        if (_statusItemAvailable)
        {
            _isDarkMenuBar = MacNative.mc_mac_status_item_is_dark_appearance() != 0;
        }
        else
        {
            _logger.Warn("macOS NSStatusItem could not be created; keeping settings window accessible.");
        }

        _coordinator.StateChanged += OnCoordinatorStateChanged;
        _coordinator.MailIncreased += OnCoordinatorMailIncreased;

        _coordinator.ApplySettings(_settings);
        _currentState = _coordinator.CurrentState;
        UpdateStatusItemVisuals(_currentState);
        SchedulePauseExpiryIfNeeded();

        if (Interlocked.Exchange(ref _pendingActivate, 0) == 1 ||
            (!_startMinimized && (_settings.Mailboxes.Count == 0 || !_statusItemAvailable)))
        {
            ShowMainWindow();
        }
    }

    private void TrySyncAutoStartOnStartup()
    {
        try
        {
            var syncResult = AutoStartSynchronizer.SyncOnStartup(_autoStartService, isPrimaryInstance: true);
            _settings.LaunchOnStartup = syncResult.IsEnabled;
            if (syncResult.Updated)
            {
                _logger.Info("Updated macOS LaunchAgent plist for current executable path.");
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Failed to sync macOS LaunchAgent state: {ex.Message}");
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

    private void OnMenuBarAppearanceChanged(int isDark)
    {
        if (_exiting || _disposed)
        {
            return;
        }

        var nextDark = isDark != 0;
        if (_isDarkMenuBar == nextDark)
        {
            return;
        }

        _isDarkMenuBar = nextDark;
        UpdateStatusItemVisuals(_currentState);
    }

    private void OnStatusItemClicked(int clickKind)
    {
        if (_exiting || _disposed)
        {
            return;
        }

        if (_settings.NotificationsPausedUntilUtc.HasValue &&
            !NotificationPauseSchedule.IsActive(_settings.NotificationsPausedUntilUtc, DateTimeOffset.UtcNow))
        {
            HandlePauseExpiredOnMainThread();
        }

        switch (clickKind)
        {
            case 2: // Middle click: open first enabled unread mailbox with webmail URL, else mailbox menu
                var firstUnread = MacTrayMenuModelBuilder.FindMiddleClickMailbox(_coordinator.CurrentState);
                if (firstUnread is not null)
                {
                    OpenMailbox(firstUnread);
                    return;
                }

                PopupMenu(MacTrayMenuModelBuilder.BuildMailboxPopupItems(_coordinator.CurrentState, _settings.Language));
                break;

            case 1: // Right click / Control-click: utility menu
                PopupMenu(MacTrayMenuModelBuilder.BuildUtilityMenuItems(_settings, _coordinator.CurrentState));
                break;

            default: // Left click: mailbox list
                PopupMenu(MacTrayMenuModelBuilder.BuildMailboxPopupItems(_coordinator.CurrentState, _settings.Language));
                break;
        }
    }

    private void PopupMenu(IReadOnlyList<MacMenuNode> roots)
    {
        if (!_statusItemAvailable || roots.Count == 0)
        {
            return;
        }

        _activeMenuNodes = MacTrayMenuModelBuilder.IndexNodes(roots);
        var metrics = MacTrayMenuModelBuilder.GetMenuMetrics(_settings.TrayMenuSize);

        var flatItems = new List<McMacMenuItem>();
        var allocatedStrings = new List<IntPtr>();
        var pinnedBuffers = new List<GCHandle>();

        void AppendNodes(IReadOnlyList<MacMenuNode> nodes, int parentId)
        {
            foreach (var node in nodes)
            {
                var labelPtr = node.IsSeparator ? IntPtr.Zero : Marshal.StringToCoTaskMemUTF8(node.Label);
                if (labelPtr != IntPtr.Zero) allocatedStrings.Add(labelPtr);

                var badgePtr = string.IsNullOrWhiteSpace(node.CountBadge)
                    ? IntPtr.Zero
                    : Marshal.StringToCoTaskMemUTF8(node.CountBadge);
                if (badgePtr != IntPtr.Zero) allocatedStrings.Add(badgePtr);

                var iconPtr = IntPtr.Zero;
                var iconPx = 0;
                var iconPt = 0.0;
                if (!node.IsSeparator && !string.IsNullOrWhiteSpace(node.PresetId))
                {
                    var rgba = MacIconRenderer.ReadProviderMenuIconRgba(node.PresetId, node.IsMailboxEnabled);
                    var pin = GCHandle.Alloc(rgba, GCHandleType.Pinned);
                    pinnedBuffers.Add(pin);
                    iconPtr = pin.AddrOfPinnedObject();
                    iconPx = MacIconRenderer.ProviderMenuIconPixels;
                    iconPt = metrics.IconPointSize;
                }

                var hasSubmenu = node.Children is { Count: > 0 };
                flatItems.Add(new McMacMenuItem
                {
                    Id = node.Id,
                    ParentId = parentId,
                    Label = labelPtr,
                    Badge = badgePtr,
                    IconRgba = iconPtr,
                    IconSize = iconPx,
                    IconPointSize = iconPt,
                    IsSeparator = node.IsSeparator ? 1 : 0,
                    Enabled = node.Enabled ? 1 : 0,
                    Checked = node.IsChecked ? 1 : 0,
                    Bold = node.IsUnreadHighlight ? 1 : 0,
                    IsError = node.IsError ? 1 : 0,
                    HasSubmenu = hasSubmenu ? 1 : 0
                });

                if (hasSubmenu)
                {
                    AppendNodes(node.Children!, node.Id);
                }
            }
        }

        try
        {
            AppendNodes(roots, parentId: 0);
            var arr = flatItems.ToArray();
            MacNative.mc_mac_status_item_popup_menu(arr, arr.Length, metrics.FontSizePt);
        }
        finally
        {
            foreach (var ptr in allocatedStrings)
            {
                Marshal.FreeCoTaskMem(ptr);
            }

            foreach (var pin in pinnedBuffers)
            {
                if (pin.IsAllocated)
                {
                    pin.Free();
                }
            }
        }
    }

    private void OnNativeMenuItemClicked(int itemId)
    {
        if (_exiting || _disposed || !_activeMenuNodes.TryGetValue(itemId, out var node))
        {
            return;
        }

        HandleTrayMenuAction(node);
    }

    private void HandleTrayMenuAction(MacMenuNode node)
    {
        switch (node.ActionKind)
        {
            case MacMenuActionKind.OpenMailbox:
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

            case MacMenuActionKind.AddFirstMailbox:
                ShowMainWindow();
                _mainWindow?.OpenAddMailboxFlow();
                break;

            case MacMenuActionKind.CheckNow:
                _coordinator.TriggerManualRefreshAll();
                break;

            case MacMenuActionKind.ManageMailboxes:
                ShowMainWindow();
                break;

            case MacMenuActionKind.ToggleNotifications:
                ToggleGlobalNotificationsFromTray();
                break;

            case MacMenuActionKind.PauseNotificationsOneHour:
                SetNotificationPauseFromTray(NotificationPausePreset.OneHour);
                break;

            case MacMenuActionKind.PauseNotificationsUntilMorning:
                SetNotificationPauseFromTray(NotificationPausePreset.UntilMorning);
                break;

            case MacMenuActionKind.ResumeNotifications:
                SetNotificationPauseFromTray(NotificationPausePreset.Resume);
                break;

            case MacMenuActionKind.ToggleAutoStart:
                ToggleAutoStartFromTray();
                break;

            case MacMenuActionKind.SetLanguage:
                if (!string.IsNullOrWhiteSpace(node.ActionArg))
                {
                    SwitchLanguageFromTray(node.ActionArg);
                }
                break;

            case MacMenuActionKind.SetSkin:
                if (Enum.TryParse<AppSkin>(node.ActionArg, out var skin) && skin != _settings.Skin)
                {
                    var next = _settings.Clone();
                    next.Skin = skin;
                    if (TryCommitFromTray(next))
                    {
                        _mainWindow?.ApplyTheme(skin, fromTray: true);
                    }
                }
                break;

            case MacMenuActionKind.Exit:
                ExitApplication();
                break;
        }
    }

    private void OpenMailbox(MailboxSnapshot mailbox)
    {
        if (!_webLauncher.TryOpen(mailbox.WebmailUrl, out var error))
        {
            _notifier.ShowFireAndForget(
                mailbox.DisplayName,
                error ?? AppStrings.TrayOpenMailboxUrlMissing(_settings.Language),
                clickWebmailUrl: null,
                language: _settings.Language);
        }
    }

    private void OnNotificationClicked(IntPtr webmailUrlUtf8)
    {
        if (_exiting || _disposed)
        {
            return;
        }

        var url = webmailUrlUtf8 != IntPtr.Zero ? Marshal.PtrToStringUTF8(webmailUrlUtf8) : null;
        if (!string.IsNullOrWhiteSpace(url))
        {
            _webLauncher.TryOpen(url, out _);
        }
        else
        {
            ShowMainWindow();
        }
    }

    private void OnCoordinatorStateChanged(object? sender, AggregatedMailState state)
    {
        MacNative.PostToMainThread(() =>
        {
            if (_exiting || _disposed)
            {
                return;
            }

            _currentState = state;
            UpdateStatusItemVisuals(state);
            _mainWindow?.UpdateLiveState(state);
        });
    }

    private void OnCoordinatorMailIncreased(object? sender, MailIncreaseNotification notification)
    {
        MacNative.PostToMainThread(() =>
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
                _notifier.ShowFireAndForget(
                    title,
                    body,
                    clickWebmailUrl: notification.WebmailUrl,
                    language: _settings.Language);
            }
        });
    }

    private void UpdateStatusItemVisuals(AggregatedMailState state)
    {
        if (!_statusItemAvailable)
        {
            return;
        }

        var icon = MacIconRenderer.RenderMenuBarIcon(
            totalUnread: state.TotalUnread,
            hasErrors: state.ErrorCount > 0,
            isChecking: state.IsAnyChecking,
            isDarkMenuBar: _isDarkMenuBar);

        MacNative.mc_mac_status_item_set_icon(
            icon.Rgba,
            icon.SizePx,
            icon.SizePx,
            icon.PointSize,
            icon.IsTemplate ? 1 : 0);

        var tooltip = UnreadNotificationEngine.FormatTrayTooltip(state, _settings.Language);
        MacNative.mc_mac_status_item_set_tooltip(tooltip);
    }

    private void UpdateNativeMainMenuTitles(string language)
    {
        var lang = AppLanguages.Normalize(language);
        MacNative.mc_mac_update_main_menu_titles(
            appName: AppStrings.AppName(lang),
            settingsTitle: AppStrings.MacMenuSettings(lang),
            hideTitle: AppStrings.MacMenuHide(lang),
            quitTitle: AppStrings.TrayMenuExit(lang),
            editTitle: AppStrings.MacMenuEdit(lang),
            undoTitle: AppStrings.MacMenuUndo(lang),
            redoTitle: AppStrings.MacMenuRedo(lang),
            cutTitle: AppStrings.MacMenuCut(lang),
            copyTitle: AppStrings.MacMenuCopy(lang),
            pasteTitle: AppStrings.MacMenuPaste(lang),
            selectAllTitle: AppStrings.MacMenuSelectAll(lang),
            windowTitle: AppStrings.MacMenuWindow(lang),
            minimizeTitle: AppStrings.MacMenuMinimize(lang),
            closeTitle: AppStrings.MacMenuClose(lang));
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
        _pauseExpiryScheduler.Schedule(activeUntil, () => MacNative.PostToMainThread(HandlePauseExpiredOnMainThread));
    }

    private void HandlePauseExpiredOnMainThread()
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
        UpdateStatusItemVisuals(_currentState);
        _mainWindow?.SyncNotificationsPausedUntil(null);
    }

    private async Task<TestNotificationResult> SendTestNotificationAsync(string language)
    {
        if (_exiting || _disposed)
        {
            return new TestNotificationResult(false, AppStrings.TestNotificationUnavailable(language));
        }

        string? customSoundPath = null;
        await MacNative.RunOnMainThreadAsync(() =>
        {
            customSoundPath = _settings.CustomSoundPath;
            _soundNotifier.PlayNewMailSound(customSoundPath);
        }).ConfigureAwait(false);

        return await _notifier.ShowAsync(
            AppStrings.TestNotificationTitle(language),
            AppStrings.TestNotificationBody(language),
            clickWebmailUrl: null,
            language: language).ConfigureAwait(false);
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
            _logger.Error("Failed to apply settings change from menu bar.", ex);
            _notifier.ShowFireAndForget(
                AppStrings.TraySettingsNotSavedTitle(_settings.Language),
                ex.Message,
                clickWebmailUrl: null,
                language: _settings.Language);
            return false;
        }
    }

    private async Task CommitSettingsFromWebViewAsync(AppSettings next, string? mailboxId, string? password)
    {
        if (mailboxId is null || string.IsNullOrEmpty(password))
        {
            await MacNative.RunOnMainThreadAsync(() =>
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

        await MacNative.RunOnMainThreadAsync(() =>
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

        // Persist password to macOS Keychain and settings.json off the AppKit main thread
        // so Keychain unlock prompts never freeze the UI loop.
        await Task.Run(() => _writer.Save(currentSnapshot, nextCopy, mailboxId, password)).ConfigureAwait(false);

        await MacNative.RunOnMainThreadAsync(() =>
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

            ApplyCommittedSettingsOnMainThread(effectiveNext, mailboxId, password);
        }).ConfigureAwait(false);
    }

    private void CommitSettings(AppSettings next, string? mailboxId, string? password)
    {
        next.Normalize();
        _writer.Save(_settings, next, mailboxId, password);
        ApplyCommittedSettingsOnMainThread(next, mailboxId, password);
    }

    private void ApplyCommittedSettingsOnMainThread(AppSettings next, string? mailboxId, string? password)
    {
        var previousLanguage = _settings.Language;
        var themeChanged = next.Skin != _settings.Skin;

        _settings = next.Clone();
        AppStrings.CurrentLanguage = _settings.Language;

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
            UpdateNativeMainMenuTitles(_settings.Language);
            _mainWindow?.ApplyLanguage(_settings.Language);
        }

        UpdateStatusItemVisuals(_currentState);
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

        if (_mainWindow is null)
        {
            _mainWindow = new MacMainWindow(
                initialSettings: _settings,
                initialState: _currentState,
                credentialStore: _credentialStore,
                webLauncher: _webLauncher,
                coordinator: _coordinator,
                logger: _logger,
                onSettingsCommitted: CommitSettings,
                onQuitApplication: ExitApplication,
                trayAvailable: _statusItemAvailable,
                onSettingsCommittedAsync: CommitSettingsFromWebViewAsync,
                updateChecker: _updateChecker,
                sendTestNotificationAsync: SendTestNotificationAsync);
        }

        _mainWindow.ShowAndFocus();
    }

    // Native window & WKWebView callback dispatchers
    private int OnWindowShouldClose() => _mainWindow?.HandleWindowShouldClose() ?? 1;

    private void OnScriptMessage(IntPtr sourceUrlUtf8, IntPtr bodyUtf8) =>
        _mainWindow?.HandleScriptMessage(sourceUrlUtf8, bodyUtf8);

    private int OnSchemeRequest(
        IntPtr urlUtf8,
        out IntPtr outBytes,
        out int outLength,
        out IntPtr outContentTypeUtf8,
        out int outStatusCode)
    {
        if (_mainWindow is not null)
        {
            return _mainWindow.HandleSchemeRequest(
                urlUtf8,
                out outBytes,
                out outLength,
                out outContentTypeUtf8,
                out outStatusCode);
        }

        outBytes = IntPtr.Zero;
        outLength = 0;
        outContentTypeUtf8 = IntPtr.Zero;
        outStatusCode = 404;
        return 0;
    }

    private int OnNavigationPolicy(IntPtr urlUtf8) => _mainWindow?.HandleNavigationPolicy(urlUtf8) ?? 0;

    private int OnResponsePolicy(IntPtr urlUtf8) => _mainWindow?.HandleResponsePolicy(urlUtf8) ?? 0;

    private void OnWebProcessTerminated() => _mainWindow?.HandleWebProcessTerminated();

    private void OnFallbackRetry() => _mainWindow?.HandleFallbackRetry();

    public void ExitApplication()
    {
        if (_exiting)
        {
            return;
        }

        _exiting = true;
        _logger.Info("Shutting down MailChecker (macOS).");
        _pauseExpiryScheduler.Cancel();

        _coordinator.StateChanged -= OnCoordinatorStateChanged;
        _coordinator.MailIncreased -= OnCoordinatorMailIncreased;

        if (_statusItemAvailable)
        {
            _statusItemAvailable = false;
            MacNative.mc_mac_status_item_destroy();
        }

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

        MacNative.mc_mac_app_stop();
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
        if (_statusItemAvailable)
        {
            _statusItemAvailable = false;
            MacNative.mc_mac_status_item_destroy();
        }

        _mainWindow?.Dispose();
        _mainWindow = null;
    }
}
