using System.Text.Json;
using System.Text.Json.Serialization;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.Storage;

namespace MailChecker.Core.WebView;

/// <summary>
/// Runtime host platform capabilities reported to the embedded WebView frontend.
/// </summary>
public sealed record WebViewHostCapabilities(
    string Platform,
    bool TrayAvailable,
    bool CanExitFromWindow,
    SystemTimeFormatInfo? TimeFormat = null)
{
    public static WebViewHostCapabilities CreateDefault() => new(
        Platform: OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : "windows",
        TrayAvailable: true,
        CanExitFromWindow: OperatingSystem.IsMacOS() || OperatingSystem.IsLinux(),
        TimeFormat: null);
}

/// <summary>
/// Bounded JSON IPC bridge between the embedded WebView UI (WebView2 on Windows, WebKitGTK on Linux)
/// and MailChecker.Core business logic.
/// Never transmits stored passwords back to the UI and never logs sensitive payloads.
/// </summary>
public sealed class WebViewBridge : IDisposable
{
    public const int MaxMessageCharacters = 128 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private sealed record PendingImport(string Token, AppSettings Current, AppSettings Next, List<string> Removed);
    private PendingImport? _pendingImport;
    private readonly Func<bool, Task<string?>>? _chooseBackupFile;
    private readonly ICredentialStore _credentialStore;
    private readonly IWebLauncher _webLauncher;
    private readonly MailMonitorCoordinator _coordinator;
    private readonly IAppLogger _logger;
    private readonly Action<AppSettings, string?, string?> _onSettingsCommitted;
    private readonly Func<AppSettings, string?, string?, Task>? _onSettingsCommittedAsync;
    private readonly Action<Action>? _dispatchToUi;
    private readonly Action _onHideWindow;
    private readonly Action<string> _postJsonToUi;
    private readonly Action? _onQuitApplication;
    private readonly IUpdateChecker _updateChecker;
    private readonly bool _ownsUpdateChecker;
    private readonly Func<string, Task<TestNotificationResult>>? _sendTestNotificationAsync;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeZoneInfo _localTimeZone;
    private readonly Func<SystemTimeFormatInfo> _timeFormatProvider;
    private readonly Action? _onRetentionStateChanged;

    private readonly object _sync = new();
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private readonly Dictionary<string, bool> _hasPasswordCache = new(StringComparer.OrdinalIgnoreCase);

    private AppSettings _settings;
    private AggregatedMailState _latestState;
    private WebViewHostCapabilities _hostCapabilities;
    private SystemTimeFormatInfo? _lastSentTimeFormat;
    private WebViewUiRetentionState _uiRetentionState;
    private int _activeHostOperations;
    private bool _lastNotifiedRetention;
    private bool _isUiReady;
    private long _uiGeneration;
    private string? _pendingAddMailboxPresetId;
    private CancellationTokenSource? _testConnectionCts;
    private CancellationTokenSource? _updateCheckCts;
    private bool _disposed;

    public WebViewBridge(
        AppSettings initialSettings,
        AggregatedMailState initialState,
        ICredentialStore credentialStore,
        IWebLauncher webLauncher,
        MailMonitorCoordinator coordinator,
        IAppLogger logger,
        Action<AppSettings, string?, string?> onSettingsCommitted,
        Action onHideWindow,
        Action<string> postJsonToUi,
        WebViewHostCapabilities? hostCapabilities = null,
        Action? onQuitApplication = null,
        Func<AppSettings, string?, string?, Task>? onSettingsCommittedAsync = null,
        Action<Action>? dispatchToUi = null,
        Func<bool, Task<string?>>? chooseBackupFile = null,
        IUpdateChecker? updateChecker = null,
        Func<string, Task<TestNotificationResult>>? sendTestNotificationAsync = null,
        Func<DateTimeOffset>? clock = null,
        TimeZoneInfo? localTimeZone = null,
        Action? onRetentionStateChanged = null,
        Func<SystemTimeFormatInfo>? timeFormatProvider = null)
    {
        _settings = initialSettings.Clone();
        _settings.Normalize();
        _latestState = initialState;
        _credentialStore = credentialStore;
        _webLauncher = webLauncher;
        _coordinator = coordinator;
        _logger = logger;
        _onSettingsCommitted = onSettingsCommitted;
        _onSettingsCommittedAsync = onSettingsCommittedAsync;
        _dispatchToUi = dispatchToUi;
        _chooseBackupFile = chooseBackupFile;
        _onHideWindow = onHideWindow;
        _postJsonToUi = postJsonToUi;
        _hostCapabilities = hostCapabilities ?? WebViewHostCapabilities.CreateDefault();
        _onQuitApplication = onQuitApplication;
        _ownsUpdateChecker = updateChecker is null;
        _updateChecker = updateChecker ?? new GitHubReleaseUpdateChecker();
        _sendTestNotificationAsync = sendTestNotificationAsync;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _localTimeZone = localTimeZone ?? TimeZoneInfo.Local;
        _timeFormatProvider = timeFormatProvider ?? SystemTimeFormat.GetCurrent;
        _onRetentionStateChanged = onRetentionStateChanged;
    }

    /// <summary>
    /// Indicates whether the embedded WebView must stay alive (unsaved draft, password input,
    /// open dialog, active UI/host operation, pending import confirmation, or queued tray command).
    /// </summary>
    public bool ShouldRetainWebView
    {
        get
        {
            lock (_sync)
            {
                return ShouldRetainWebViewUnsafe();
            }
        }
    }

    public void UpdateHostCapabilities(WebViewHostCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        WebViewHostCapabilities? toSend = null;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            var resolved = ResolveEffectiveHostCapabilitiesUnsafe(capabilities);
            var previous = _hostCapabilities with { TimeFormat = _hostCapabilities.TimeFormat ?? _lastSentTimeFormat };
            if (previous == resolved)
            {
                return;
            }

            _hostCapabilities = capabilities;
            _lastSentTimeFormat = resolved.TimeFormat;
            if (_isUiReady)
            {
                toSend = resolved;
            }
        }

        if (toSend is not null)
        {
            SendEvent("hostStateChanged", toSend);
        }
    }

    public void RefreshSystemTimeFormat()
    {
        WebViewHostCapabilities? toSend = null;
        lock (_sync)
        {
            if (_disposed || _hostCapabilities.TimeFormat is not null)
            {
                return;
            }

            var resolved = ResolveEffectiveHostCapabilitiesUnsafe(_hostCapabilities);
            if (_lastSentTimeFormat == resolved.TimeFormat)
            {
                return;
            }

            _lastSentTimeFormat = resolved.TimeFormat;
            if (_isUiReady)
            {
                toSend = resolved;
            }
        }

        if (toSend is not null)
        {
            SendEvent("hostStateChanged", toSend);
        }
    }

    private WebViewHostCapabilities ResolveEffectiveHostCapabilitiesUnsafe(WebViewHostCapabilities capabilities) =>
        capabilities.TimeFormat is not null
            ? capabilities
            : capabilities with { TimeFormat = _timeFormatProvider() };

    public void UpdateLiveState(AggregatedMailState state)
    {
        bool shouldSend;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _latestState = state;
            shouldSend = _isUiReady;
        }

        if (shouldSend)
        {
            SendEvent("stateChanged", MapState(state));
        }
    }

    public void SyncAutoStartToggle(bool enabled)
    {
        SettingsChangedPayloadDto? payload = null;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _settings.LaunchOnStartup = enabled;
            if (_isUiReady)
            {
                payload = BuildSettingsChangedPayloadUnsafe();
            }
        }

        if (payload is not null)
        {
            SendEvent("settingsChanged", payload);
        }
    }

    public void SyncGlobalNotificationToggles(
        bool soundEnabled,
        bool systemNotificationsEnabled,
        bool? restoreSoundEnabled = null,
        bool? restoreSystemNotificationsEnabled = null)
    {
        SettingsChangedPayloadDto? payload = null;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _settings.SoundEnabled = soundEnabled;
            _settings.SystemNotificationsEnabled = systemNotificationsEnabled;
            _settings.RestoreSoundEnabled = restoreSoundEnabled;
            _settings.RestoreSystemNotificationsEnabled = restoreSystemNotificationsEnabled;
            _settings.Normalize();
            if (_isUiReady)
            {
                payload = BuildSettingsChangedPayloadUnsafe();
            }
        }

        if (payload is not null)
        {
            SendEvent("settingsChanged", payload);
        }
    }

    public void SyncLanguage(string language)
    {
        SettingsChangedPayloadDto? settingsPayload = null;
        AggregatedMailStateDto? statePayload = null;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _settings.Language = AppLanguages.Normalize(language);
            _latestState = _coordinator.CurrentState;
            if (_isUiReady)
            {
                settingsPayload = BuildSettingsChangedPayloadUnsafe();
                statePayload = MapState(_latestState);
            }
        }

        if (settingsPayload is not null)
        {
            SendEvent("settingsChanged", settingsPayload);
        }

        if (statePayload is not null)
        {
            SendEvent("stateChanged", statePayload);
        }
    }

    public void SyncTheme(AppSkin skin)
    {
        SettingsChangedPayloadDto? payload = null;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _settings.Skin = skin;
            if (_isUiReady)
            {
                payload = BuildSettingsChangedPayloadUnsafe();
            }
        }

        if (payload is not null)
        {
            SendEvent("settingsChanged", payload);
        }
    }

    public void SyncNotificationsPausedUntil(DateTimeOffset? pausedUntilUtc)
    {
        SettingsChangedPayloadDto? settingsPayload = null;
        AggregatedMailStateDto? statePayload = null;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _settings.NotificationsPausedUntilUtc = pausedUntilUtc?.ToUniversalTime();
            _latestState = _coordinator.CurrentState;
            if (_isUiReady)
            {
                settingsPayload = BuildSettingsChangedPayloadUnsafe();
                statePayload = MapState(_latestState);
            }
        }

        if (settingsPayload is not null)
        {
            SendEvent("settingsChanged", settingsPayload);
        }

        if (statePayload is not null)
        {
            SendEvent("stateChanged", statePayload);
        }
    }

    public void RequestAddMailboxFlow(string presetId)
    {
        var normalizedPreset = ProviderPresets.GetById(presetId).Id;
        bool shouldSend;
        bool retentionChanged = false;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            shouldSend = _isUiReady;
            if (!shouldSend)
            {
                _pendingAddMailboxPresetId = normalizedPreset;
                retentionChanged = CaptureRetentionTransitionUnsafe();
            }
        }

        if (retentionChanged)
        {
            NotifyRetentionChanged();
        }

        if (shouldSend)
        {
            SendEvent("command", new HostCommandDto("addMailbox", normalizedPreset));
        }
    }

    public void ResetUiReady()
    {
        CancelActiveConnectionTest();
        CancelActiveUpdateCheck();
        bool retentionChanged;
        lock (_sync)
        {
            _isUiReady = false;
            _uiGeneration++;
            _uiRetentionState = WebViewUiRetentionState.Idle;
            _pendingImport = null;
            retentionChanged = CaptureRetentionTransitionUnsafe();
        }

        if (retentionChanged)
        {
            NotifyRetentionChanged();
        }
    }

    public async Task HandleIncomingMessageAsync(string rawMessage)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(rawMessage))
        {
            return;
        }

        if (rawMessage.Length > MaxMessageCharacters)
        {
            _logger.Warn("IPC: rejected oversized message from UI.");
            return;
        }

        ClientEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<ClientEnvelope>(rawMessage, JsonOptions);
        }
        catch
        {
            _logger.Warn("IPC: received malformed JSON message from UI.");
            return;
        }

        if (envelope is null || string.IsNullOrWhiteSpace(envelope.Type))
        {
            return;
        }

        var requestId = envelope.RequestId;

        try
        {
            switch (envelope.Type)
            {
                case "ready":
                    await HandleReadyAsync();
                    break;

                case "uiLifecycleState":
                    HandleUiLifecycleState(envelope.Payload);
                    break;

                case "cancelImport":
                    HandleCancelImport();
                    break;

                case "saveMailbox":
                    using (BeginHostOperation())
                    {
                        await HandleSaveMailboxAsync(requestId, envelope.Payload);
                    }
                    break;

                case "testConnection":
                    using (BeginHostOperation())
                    {
                        await HandleTestConnectionAsync(requestId, envelope.Payload);
                    }
                    break;

                case "moveMailbox":
                    using (BeginHostOperation())
                    {
                        await HandleMoveMailboxAsync(requestId, envelope.Payload);
                    }
                    break;

                case "deleteMailbox":
                    using (BeginHostOperation())
                    {
                        await HandleDeleteMailboxAsync(requestId, envelope.Payload);
                    }
                    break;

                case "refreshAll":
                    _coordinator.TriggerManualRefreshAll();
                    SendOk(requestId);
                    break;

                case "refreshMailbox":
                    HandleRefreshMailbox(requestId, envelope.Payload);
                    break;

                case "openWebmail":
                    HandleOpenWebmail(requestId, envelope.Payload);
                    break;

                case "exportSettings":
                case "previewImport":
                    using (BeginHostOperation())
                    {
                        await ChooseBackupAsync(requestId, envelope.Type == "exportSettings");
                    }
                    break;
                case "replaceSettings":
                    using (BeginHostOperation())
                    {
                        await ReplaceSettingsAsync(requestId, envelope.Payload);
                    }
                    break;
                case "updateGlobalSettings":
                    using (BeginHostOperation())
                    {
                        await HandleUpdateGlobalSettingsAsync(requestId, envelope.Payload);
                    }
                    break;

                case "setNotificationPause":
                    using (BeginHostOperation())
                    {
                        await HandleSetNotificationPauseAsync(requestId, envelope.Payload);
                    }
                    break;

                case "checkForUpdates":
                    using (BeginHostOperation())
                    {
                        await HandleCheckForUpdatesAsync(requestId);
                    }
                    break;

                case "openReleaseUrl":
                    HandleOpenReleaseUrl(requestId, envelope.Payload);
                    break;

                case "sendTestNotification":
                    using (BeginHostOperation())
                    {
                        await HandleSendTestNotificationAsync(requestId);
                    }
                    break;

                case "hideWindow":
                    _onHideWindow();
                    break;

                case "quitApplication":
                    bool canQuit;
                    lock (_sync)
                    {
                        canQuit = !_disposed && _hostCapabilities.CanExitFromWindow;
                    }

                    if (canQuit && _onQuitApplication is not null)
                    {
                        _onQuitApplication();
                    }
                    break;

                default:
                    _logger.Warn($"IPC: rejected unknown command '{SanitizeCommandName(envelope.Type)}'.");
                    SendError(requestId, AppStrings.BridgeUnsupportedCommand(CurrentLanguage));
                    break;
            }
        }
        catch (SecretStoreException ex)
        {
            _logger.Warn($"IPC: secret store failure on command '{SanitizeCommandName(envelope.Type)}': {ex.Message}");
            SendError(requestId, ex.Message);
        }
        catch (Exception ex)
        {
            _logger.Error($"IPC: failed to process command '{SanitizeCommandName(envelope.Type)}'.", ex);
            var language = CurrentLanguage;
            SendError(requestId, envelope.Type is "saveMailbox" or "deleteMailbox" or "moveMailbox" or "updateGlobalSettings" or "replaceSettings" or "setNotificationPause"
                ? AppStrings.BridgeSaveSettingsFailed(language)
                : AppStrings.BridgeInternalError(language));
        }
    }

    private bool IsDisposed
    {
        get
        {
            lock (_sync)
            {
                return _disposed;
            }
        }
    }

    private string CurrentLanguage
    {
        get
        {
            lock (_sync)
            {
                return _settings.Language;
            }
        }
    }

    private async Task HandleReadyAsync()
    {
        CancelActiveConnectionTest();

        long uiGen;
        List<string> mailboxIds;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _isUiReady = true;
            uiGen = _uiGeneration;
            mailboxIds = _settings.Mailboxes.Select(m => m.Id).ToList();
        }

        // Probe OS credential store off the UI/GTK main thread (libsecret sync calls use D-Bus).
        var probedPasswords = await Task.Run(() => ProbeStoredPasswordFlags(mailboxIds)).ConfigureAwait(false);

        BootstrapPayloadDto? bootstrap;
        bool retentionChanged;
        lock (_sync)
        {
            if (_disposed || !_isUiReady || _uiGeneration != uiGen)
            {
                return;
            }

            foreach (var (id, hasPassword) in probedPasswords)
            {
                _hasPasswordCache[id] = hasPassword;
            }

            PendingActionDto? pending = null;
            if (!string.IsNullOrWhiteSpace(_pendingAddMailboxPresetId))
            {
                pending = new PendingActionDto("addMailbox", _pendingAddMailboxPresetId);
                _pendingAddMailboxPresetId = null;
            }

            retentionChanged = CaptureRetentionTransitionUnsafe();

            var effectiveHost = ResolveEffectiveHostCapabilitiesUnsafe(_hostCapabilities);
            _lastSentTimeFormat = effectiveHost.TimeFormat;

            bootstrap = new BootstrapPayloadDto(
                Settings: MapGlobalSettings(_settings),
                Presets: ProviderPresets.GetAll(_settings.Language).Select(MapPreset).ToList(),
                Mailboxes: BuildMailboxEntriesUnsafe(),
                State: MapState(_latestState),
                PendingAction: pending,
                Host: effectiveHost,
                AppVersion: _updateChecker.CurrentVersion);
        }

        if (retentionChanged)
        {
            NotifyRetentionChanged();
        }

        SendEvent("bootstrap", bootstrap);
    }

    private void HandleUiLifecycleState(JsonElement? payloadElement)
    {
        if (!TryDeserializePayload(payloadElement, out UiLifecycleStatePayload? payload) || payload is null)
        {
            return;
        }

        var nextState = new WebViewUiRetentionState(
            HasUnsavedDraft: payload.HasUnsavedDraft,
            HasPasswordInput: payload.HasPasswordInput,
            HasOpenDialog: payload.HasOpenDialog,
            HasActiveOperation: payload.HasActiveOperation);

        bool retentionChanged;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _uiRetentionState = nextState;
            retentionChanged = CaptureRetentionTransitionUnsafe();
        }

        if (retentionChanged)
        {
            NotifyRetentionChanged();
        }
    }

    private void HandleCancelImport()
    {
        bool retentionChanged;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _pendingImport = null;
            retentionChanged = CaptureRetentionTransitionUnsafe();
        }

        if (retentionChanged)
        {
            NotifyRetentionChanged();
        }
    }

    private async Task HandleSaveMailboxAsync(string? requestId, JsonElement? payloadElement)
    {
        await _mutationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsDisposed)
            {
                return;
            }

            var language = CurrentLanguage;
            if (!TryDeserializePayload(payloadElement, out SaveMailboxPayload? payload) || payload?.Config is null)
            {
                SendError(requestId, AppStrings.BridgeInvalidMailboxParams(language));
                return;
            }

            var enteredPassword = payload.Password;
            if (!string.IsNullOrEmpty(enteredPassword))
            {
                _logger.RegisterSecret(enteredPassword);
            }

            var isNew = payload.IsNew;
            MailboxConfig? existing = null;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                language = _settings.Language;
                if (!isNew)
                {
                    if (string.IsNullOrWhiteSpace(payload.Config.Id))
                    {
                        SendError(requestId, AppStrings.BridgeEditMailboxIdRequired(language));
                        return;
                    }

                    existing = _settings.Mailboxes.FirstOrDefault(
                        m => string.Equals(m.Id, payload.Config.Id, StringComparison.OrdinalIgnoreCase))?.Clone();

                    if (existing is null)
                    {
                        SendError(requestId, AppStrings.BridgeEditMailboxNotFound(language));
                        return;
                    }
                }
            }

            var config = BuildMailboxConfig(payload.Config, existing?.Id ?? Guid.NewGuid().ToString("N"));
            var canReuseStoredPassword = await CanReuseStoredPasswordAsync(isNew, existing, config).ConfigureAwait(false);

            var validation = MailboxValidator.Validate(config, enteredPassword, canReuseStoredPassword, language);
            if (!validation.IsValid)
            {
                SendError(requestId, validation.Errors[0], validation.Errors);
                return;
            }

            AppSettings next;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                next = _settings.Clone();
                if (existing is null)
                {
                    next.Mailboxes.Add(config);
                }
                else
                {
                    var index = next.Mailboxes.FindIndex(
                        m => string.Equals(m.Id, existing.Id, StringComparison.OrdinalIgnoreCase));
                    if (index < 0)
                    {
                        SendError(requestId, AppStrings.BridgeEditMailboxNotFound(_settings.Language));
                        return;
                    }

                    next.Mailboxes[index] = config;
                }
            }

            await CommitSettingsAsync(next, config.Id, enteredPassword).ConfigureAwait(false);

            SettingsChangedPayloadDto settingsPayload;
            AggregatedMailStateDto statePayload;
            string savedMessage;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                // Preserve any concurrent non-mailbox tray updates synced while save was running.
                var merged = _settings.Clone();
                merged.Mailboxes = next.Mailboxes.Select(m => m.Clone()).ToList();
                merged.Normalize();
                _settings = merged;
                _latestState = _coordinator.CurrentState;
                _hasPasswordCache[config.Id] = !string.IsNullOrEmpty(enteredPassword) || canReuseStoredPassword;

                settingsPayload = BuildSettingsChangedPayloadUnsafe();
                statePayload = MapState(_latestState);
                savedMessage = AppStrings.BridgeMailboxSaved(_settings.Language);
            }

            SendEvent("settingsChanged", settingsPayload);
            SendEvent("stateChanged", statePayload);
            SendOk(requestId, new SaveMailboxResultDto(config.Id, savedMessage));
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private async Task HandleTestConnectionAsync(string? requestId, JsonElement? payloadElement)
    {
        var language = CurrentLanguage;
        if (!TryDeserializePayload(payloadElement, out TestConnectionPayload? payload) || payload?.Config is null)
        {
            SendError(requestId, AppStrings.BridgeInvalidTestParams(language));
            return;
        }

        var enteredPassword = payload.Password;
        if (!string.IsNullOrEmpty(enteredPassword))
        {
            _logger.RegisterSecret(enteredPassword);
        }

        var isNew = payload.IsNew;
        MailboxConfig? existing = null;
        long uiGen;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            language = _settings.Language;
            uiGen = _uiGeneration;
            if (!isNew && !string.IsNullOrWhiteSpace(payload.Config.Id))
            {
                existing = _settings.Mailboxes.FirstOrDefault(
                    m => string.Equals(m.Id, payload.Config.Id, StringComparison.OrdinalIgnoreCase))?.Clone();
            }
        }

        // For new mailboxes use a fresh temporary ID so an attacker cannot probe another stored credential.
        var candidateId = !isNew && existing is not null
            ? existing.Id
            : Guid.NewGuid().ToString("N");

        var config = BuildMailboxConfig(payload.Config, candidateId);
        var canReuseStoredPassword = await CanReuseStoredPasswordAsync(isNew, existing, config).ConfigureAwait(false);

        var validation = MailboxValidator.Validate(config, enteredPassword, canReuseStoredPassword, language);
        if (!validation.IsValid)
        {
            SendError(requestId, validation.Errors[0], validation.Errors);
            return;
        }

        // Defense in depth: never reuse a stored password if host or username changed.
        if (!canReuseStoredPassword && string.IsNullOrEmpty(enteredPassword))
        {
            SendError(requestId, AppStrings.ConnectionTestPasswordRequired(language));
            return;
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        CancellationTokenSource? previous;
        lock (_sync)
        {
            if (_disposed || _uiGeneration != uiGen)
            {
                return;
            }

            previous = _testConnectionCts;
            _testConnectionCts = cts;
        }

        TryCancelCts(previous);

        try
        {
            var result = await _coordinator.TestConnectionAsync(
                config,
                string.IsNullOrEmpty(enteredPassword) ? null : enteredPassword,
                cts.Token,
                language).ConfigureAwait(false);

            lock (_sync)
            {
                if (_disposed || _uiGeneration != uiGen)
                {
                    return;
                }
            }

            SendOk(
                requestId,
                new TestConnectionResultDto(
                    result.Success,
                    result.UnreadCount,
                    result.SupportsIdle,
                    result.Message));
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_testConnectionCts, cts))
                {
                    _testConnectionCts = null;
                }
            }
        }
    }

    private sealed record MoveMailboxPayload(string? MailboxId, string? TargetId);

    private async Task HandleMoveMailboxAsync(string? requestId, JsonElement? payloadElement)
    {
        await _mutationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsDisposed)
            {
                return;
            }

            if (!TryDeserializePayload(payloadElement, out MoveMailboxPayload? payload) ||
                string.IsNullOrWhiteSpace(payload?.MailboxId) || string.IsNullOrWhiteSpace(payload.TargetId))
            {
                SendError(requestId, AppStrings.BridgeMailboxIdRequired(CurrentLanguage));
                return;
            }

            AppSettings? next = null;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                var from = _settings.Mailboxes.FindIndex(
                    m => string.Equals(m.Id, payload.MailboxId, StringComparison.OrdinalIgnoreCase));
                var to = _settings.Mailboxes.FindIndex(
                    m => string.Equals(m.Id, payload.TargetId, StringComparison.OrdinalIgnoreCase));
                if (from < 0 || to < 0)
                {
                    SendError(requestId, AppStrings.BridgeMailboxNotFound(_settings.Language));
                    return;
                }

                if (from != to)
                {
                    next = _settings.Clone();
                    var mailbox = next.Mailboxes[from];
                    next.Mailboxes.RemoveAt(from);
                    next.Mailboxes.Insert(to, mailbox);
                }
            }

            if (next is not null)
            {
                await CommitSettingsAsync(next, null, null).ConfigureAwait(false);

                SettingsChangedPayloadDto settingsPayload;
                AggregatedMailStateDto statePayload;
                lock (_sync)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    var merged = _settings.Clone();
                    merged.Mailboxes = next.Mailboxes.Select(m => m.Clone()).ToList();
                    merged.Normalize();
                    _settings = merged;
                    _latestState = _coordinator.CurrentState;
                    settingsPayload = BuildSettingsChangedPayloadUnsafe();
                    statePayload = MapState(_latestState);
                }

                SendEvent("settingsChanged", settingsPayload);
                SendEvent("stateChanged", statePayload);
            }

            SendOk(requestId);
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private async Task HandleDeleteMailboxAsync(string? requestId, JsonElement? payloadElement)
    {
        await _mutationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsDisposed)
            {
                return;
            }

            if (!TryDeserializePayload(payloadElement, out MailboxIdPayload? payload) ||
                string.IsNullOrWhiteSpace(payload?.MailboxId))
            {
                SendError(requestId, AppStrings.BridgeMailboxIdRequired(CurrentLanguage));
                return;
            }

            MailboxConfig? existing;
            AppSettings next;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                existing = _settings.Mailboxes.FirstOrDefault(
                    m => string.Equals(m.Id, payload.MailboxId, StringComparison.OrdinalIgnoreCase))?.Clone();

                if (existing is null)
                {
                    SendError(requestId, AppStrings.BridgeMailboxNotFound(_settings.Language));
                    return;
                }

                next = _settings.Clone();
                next.Mailboxes.RemoveAll(m => string.Equals(m.Id, existing.Id, StringComparison.OrdinalIgnoreCase));
            }

            CancelActiveConnectionTest();
            await CommitSettingsAsync(next, null, null).ConfigureAwait(false);

            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                var merged = _settings.Clone();
                merged.Mailboxes.RemoveAll(m => string.Equals(m.Id, existing.Id, StringComparison.OrdinalIgnoreCase));
                merged.Normalize();
                _settings = merged;
                _latestState = _coordinator.CurrentState;
            }

            try
            {
                await Task.Run(() => _credentialStore.DeletePassword(existing.Id)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.Error("Mailbox removed, but deleting its stored password failed.", ex);

                SettingsChangedPayloadDto failSettingsPayload;
                AggregatedMailStateDto failStatePayload;
                string failMessage;
                lock (_sync)
                {
                    if (_disposed)
                    {
                        return;
                    }

                    _latestState = _coordinator.CurrentState;
                    failSettingsPayload = BuildSettingsChangedPayloadUnsafe();
                    failStatePayload = MapState(_latestState);
                    failMessage = AppStrings.BridgeMailboxDeletedPasswordFailed(_settings.Language);
                }

                SendEvent("settingsChanged", failSettingsPayload);
                SendEvent("stateChanged", failStatePayload);
                SendError(requestId, failMessage);
                return;
            }

            SettingsChangedPayloadDto settingsPayload;
            AggregatedMailStateDto statePayload;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                _hasPasswordCache.Remove(existing.Id);
                _latestState = _coordinator.CurrentState;
                settingsPayload = BuildSettingsChangedPayloadUnsafe();
                statePayload = MapState(_latestState);
            }

            SendEvent("settingsChanged", settingsPayload);
            SendEvent("stateChanged", statePayload);
            SendOk(requestId, new DeleteMailboxResultDto(existing.Id));
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private void HandleRefreshMailbox(string? requestId, JsonElement? payloadElement)
    {
        if (!TryDeserializePayload(payloadElement, out MailboxIdPayload? payload) ||
            string.IsNullOrWhiteSpace(payload?.MailboxId))
        {
            SendError(requestId, AppStrings.BridgeMailboxIdRequired(CurrentLanguage));
            return;
        }

        bool exists;
        string language;
        lock (_sync)
        {
            language = _settings.Language;
            exists = _settings.Mailboxes.Any(
                m => string.Equals(m.Id, payload.MailboxId, StringComparison.OrdinalIgnoreCase));
        }

        if (!exists)
        {
            SendError(requestId, AppStrings.BridgeMailboxNotFound(language));
            return;
        }

        _coordinator.TriggerManualRefresh(payload.MailboxId);
        SendOk(requestId);
    }

    private void HandleOpenWebmail(string? requestId, JsonElement? payloadElement)
    {
        var language = CurrentLanguage;
        if (!TryDeserializePayload(payloadElement, out OpenWebmailPayload? payload) || payload is null)
        {
            SendError(requestId, AppStrings.BridgeOpenWebmailMissingUrl(language));
            return;
        }

        var url = payload.Url;
        if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(payload.MailboxId))
        {
            lock (_sync)
            {
                url = _settings.Mailboxes
                    .FirstOrDefault(m => string.Equals(m.Id, payload.MailboxId, StringComparison.OrdinalIgnoreCase))
                    ?.WebmailUrl;
            }
        }

        if (!_webLauncher.TryOpen(url, out var error))
        {
            SendError(requestId, error ?? AppStrings.BridgeOpenWebmailSpecifyUrl(language));
            return;
        }

        SendOk(requestId);
    }

    private async Task ChooseBackupAsync(string? requestId, bool export)
    {
        if (_chooseBackupFile is null || string.IsNullOrEmpty(requestId)) return;
        try
        {
            if (!export)
            {
                bool clearedChanged;
                lock (_sync)
                {
                    _pendingImport = null;
                    clearedChanged = CaptureRetentionTransitionUnsafe();
                }

                if (clearedChanged)
                {
                    NotifyRetentionChanged();
                }
            }
            var path = await _chooseBackupFile(export).ConfigureAwait(false);
            if (path is null)
            {
                SendOk(requestId, new { canceled = true });
                return;
            }

            AppSettings current;
            AppSettings snapshot;
            lock (_sync)
            {
                if (_disposed) return;
                current = _settings;
                snapshot = current.Clone();
            }
            if (export)
            {
                await Task.Run(() => SettingsBackup.Export(path, snapshot)).ConfigureAwait(false);
                SendOk(requestId, new { canceled = false });
                return;
            }

            var next = await Task.Run(() => SettingsBackup.Read(path, snapshot)).ConfigureAwait(false);
            var token = Guid.NewGuid().ToString("N");
            var ids = next.Mailboxes.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var removed = snapshot.Mailboxes.Where(m => !ids.Contains(m.Id)).Select(m => m.Id).ToList();
            var missing = 0;
            bool pendingChanged;
            lock (_sync)
            {
                foreach (var m in next.Mailboxes)
                {
                    if (!_hasPasswordCache.GetValueOrDefault(m.Id))
                    {
                        m.Enabled = false;
                        missing++;
                    }
                }
                _pendingImport = new(token, current, next, removed);
                pendingChanged = CaptureRetentionTransitionUnsafe();
            }

            if (pendingChanged)
            {
                NotifyRetentionChanged();
            }
            SendOk(requestId, new { token, count = next.Mailboxes.Count, removed = removed.Count, missing,
                launchOnStartup = next.LaunchOnStartup });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            SendError(requestId, AppStrings.BackupFailed(export, CurrentLanguage));
        }
    }

    private async Task ReplaceSettingsAsync(string? requestId, JsonElement? payload)
    {
        await _mutationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            PendingImport plan;
            lock (_sync)
            {
                if (_disposed) return;
                if (_pendingImport is not { } pending || pending.Current != _settings ||
                    payload is not { ValueKind: JsonValueKind.Object } body ||
                    !body.TryGetProperty("token", out var token) || token.ValueKind != JsonValueKind.String ||
                    token.GetString() != pending.Token)
                {
                    SendError(requestId, AppStrings.BackupFailed(false, _settings.Language));
                    return;
                }
                plan = pending;
                _pendingImport = null;
                _ = CaptureRetentionTransitionUnsafe();
            }

            CancelActiveConnectionTest();
            await CommitSettingsAsync(plan.Next, null, null).ConfigureAwait(false);
            SettingsChangedPayloadDto settingsPayload;
            AggregatedMailStateDto statePayload;
            lock (_sync)
            {
                _settings = plan.Next;
                foreach (var id in plan.Removed) _hasPasswordCache.Remove(id);
                _latestState = _coordinator.CurrentState;
                settingsPayload = BuildSettingsChangedPayloadUnsafe();
                statePayload = MapState(_latestState);
            }
            SendEvent("settingsChanged", settingsPayload);
            SendEvent("stateChanged", statePayload);

            var cleanupFailed = await Task.Run(() =>
            {
                var failed = false;
                foreach (var id in plan.Removed)
                {
                    try { _credentialStore.DeletePassword(id); }
                    catch (Exception) { failed = true; }
                }
                return failed;
            }).ConfigureAwait(false);
            SendOk(requestId, new { cleanupFailed });
        }
        finally { _mutationGate.Release(); }
    }

    private async Task HandleUpdateGlobalSettingsAsync(string? requestId, JsonElement? payloadElement)
    {
        await _mutationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsDisposed)
            {
                return;
            }

            if (!TryDeserializePayload(payloadElement, out UpdateGlobalSettingsPayload? payload) || payload is null)
            {
                SendError(requestId, AppStrings.BridgeInvalidGlobalSettings(CurrentLanguage));
                return;
            }

            AppSettings next;
            bool languageChanged;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                next = _settings.Clone();
                next.Skin = payload.Skin ?? next.Skin;
                next.TrayMenuSize = payload.TrayMenuSize ?? next.TrayMenuSize;
                next.Language = payload.Language is not null ? AppLanguages.Normalize(payload.Language) : next.Language;
                next.LaunchOnStartup = payload.LaunchOnStartup ?? next.LaunchOnStartup;
                next.PollIntervalSeconds = payload.PollIntervalSeconds ?? next.PollIntervalSeconds;
                next.SoundEnabled = payload.SoundEnabled ?? next.SoundEnabled;
                next.SystemNotificationsEnabled = payload.SystemNotificationsEnabled ?? next.SystemNotificationsEnabled;

                if (payload.SoundEnabled.HasValue || payload.SystemNotificationsEnabled.HasValue)
                {
                    next.RestoreSoundEnabled = null;
                    next.RestoreSystemNotificationsEnabled = null;
                }

                languageChanged = !string.Equals(_settings.Language, next.Language, StringComparison.OrdinalIgnoreCase);
            }

            await CommitSettingsAsync(next, null, null).ConfigureAwait(false);

            SettingsChangedPayloadDto settingsPayload;
            AggregatedMailStateDto? statePayload = null;
            GlobalSettingsDto globalDto;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                next.Normalize();
                _settings = next;
                _latestState = _coordinator.CurrentState;
                settingsPayload = BuildSettingsChangedPayloadUnsafe();
                globalDto = MapGlobalSettings(_settings);
                if (languageChanged)
                {
                    statePayload = MapState(_latestState);
                }
            }

            SendEvent("settingsChanged", settingsPayload);
            if (statePayload is not null)
            {
                SendEvent("stateChanged", statePayload);
            }

            SendOk(requestId, new UpdateGlobalSettingsResultDto(globalDto));
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private async Task HandleSetNotificationPauseAsync(string? requestId, JsonElement? payloadElement)
    {
        await _mutationGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsDisposed)
            {
                return;
            }

            var language = CurrentLanguage;
            if (!TryDeserializePayload(payloadElement, out SetNotificationPausePayload? payload) ||
                payload is null ||
                !payload.Preset.HasValue ||
                !Enum.IsDefined(payload.Preset.Value))
            {
                SendError(requestId, AppStrings.BridgeInvalidPausePreset(language));
                return;
            }

            var targetUntilUtc = NotificationPauseSchedule.CalculatePauseUntilUtc(
                payload.Preset.Value,
                _clock(),
                _localTimeZone);

            AppSettings next;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                next = _settings.Clone();
                next.NotificationsPausedUntilUtc = targetUntilUtc;
            }

            await CommitSettingsAsync(next, null, null).ConfigureAwait(false);

            SettingsChangedPayloadDto settingsPayload;
            AggregatedMailStateDto statePayload;
            GlobalSettingsDto globalDto;
            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                var merged = _settings.Clone();
                merged.NotificationsPausedUntilUtc = targetUntilUtc;
                merged.Normalize();
                _settings = merged;
                _latestState = _coordinator.CurrentState;
                settingsPayload = BuildSettingsChangedPayloadUnsafe();
                statePayload = MapState(_latestState);
                globalDto = MapGlobalSettings(_settings);
            }

            SendEvent("settingsChanged", settingsPayload);
            SendEvent("stateChanged", statePayload);
            SendOk(requestId, new UpdateGlobalSettingsResultDto(globalDto));
        }
        finally
        {
            _mutationGate.Release();
        }
    }

    private async Task HandleCheckForUpdatesAsync(string? requestId)
    {
        string language;
        long uiGen;
        using var cts = new CancellationTokenSource();
        CancellationTokenSource? previous;

        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            language = _settings.Language;
            uiGen = _uiGeneration;
            previous = _updateCheckCts;
            _updateCheckCts = cts;
        }

        TryCancelCts(previous);

        try
        {
            var result = await _updateChecker
                .CheckForUpdatesAsync(language, cts.Token)
                .ConfigureAwait(false);

            lock (_sync)
            {
                if (_disposed || _uiGeneration != uiGen)
                {
                    return;
                }
            }

            SendOk(requestId, new UpdateCheckResultDto(
                result.Status,
                result.CurrentVersion,
                result.LatestVersion,
                result.ReleaseUrl,
                result.PublishedAtUtc?.UtcDateTime.ToString("O"),
                result.CheckedAtUtc.UtcDateTime.ToString("O"),
                result.Message));
        }
        catch (OperationCanceledException)
        {
            // Cancelled due to newer check, UI reload, or disposal.
        }
        finally
        {
            lock (_sync)
            {
                if (ReferenceEquals(_updateCheckCts, cts))
                {
                    _updateCheckCts = null;
                }
            }
        }
    }

    private void HandleOpenReleaseUrl(string? requestId, JsonElement? payloadElement)
    {
        var language = CurrentLanguage;
        string? validationError = null;
        if (!TryDeserializePayload(payloadElement, out OpenReleaseUrlPayload? payload) ||
            payload is null ||
            !TrustedReleaseUrlValidator.TryValidate(payload.Url, out var validatedUri, out validationError, language) ||
            validatedUri is null)
        {
            SendError(requestId, validationError ?? AppStrings.UntrustedReleaseUrl(language));
            return;
        }

        if (!_webLauncher.TryOpen(validatedUri.AbsoluteUri, out var launchError))
        {
            SendError(requestId, launchError ?? AppStrings.BridgeInternalError(language));
            return;
        }

        SendOk(requestId);
    }

    private async Task HandleSendTestNotificationAsync(string? requestId)
    {
        var language = CurrentLanguage;
        if (_sendTestNotificationAsync is null)
        {
            SendError(requestId, AppStrings.TestNotificationUnavailable(language));
            return;
        }

        var result = await _sendTestNotificationAsync(language).ConfigureAwait(false);
        if (!result.Success)
        {
            SendError(requestId, result.ErrorMessage ?? AppStrings.TestNotificationUnavailable(language));
            return;
        }

        SendOk(requestId, new TestNotificationResultDto(true, null));
    }

    private async Task CommitSettingsAsync(AppSettings next, string? mailboxId, string? password)
    {
        if (_onSettingsCommittedAsync is not null)
        {
            await _onSettingsCommittedAsync(next, mailboxId, password).ConfigureAwait(false);
            return;
        }

        if (_dispatchToUi is not null)
        {
            var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _dispatchToUi(() =>
            {
                try
                {
                    _onSettingsCommitted(next, mailboxId, password);
                    tcs.TrySetResult(null);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            await tcs.Task.ConfigureAwait(false);
            return;
        }

        _onSettingsCommitted(next, mailboxId, password);
    }

    private async Task<bool> CanReuseStoredPasswordAsync(bool isNew, MailboxConfig? existing, MailboxConfig candidate)
    {
        if (isNew || existing is null)
        {
            return false;
        }

        var sameHost = string.Equals(
            existing.ImapHost.Trim(),
            candidate.ImapHost.Trim(),
            StringComparison.OrdinalIgnoreCase);

        var sameUsername = string.Equals(
            existing.Username.Trim(),
            candidate.Username.Trim(),
            StringComparison.Ordinal);

        if (!sameHost || !sameUsername)
        {
            return false;
        }

        var hasPassword = await Task.Run(() => _credentialStore.HasPassword(existing.Id)).ConfigureAwait(false);
        lock (_sync)
        {
            _hasPasswordCache[existing.Id] = hasPassword;
        }

        return hasPassword;
    }

    private Dictionary<string, bool> ProbeStoredPasswordFlags(List<string> mailboxIds)
    {
        var result = new Dictionary<string, bool>(mailboxIds.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var id in mailboxIds)
        {
            result[id] = _credentialStore.HasPassword(id);
        }

        return result;
    }

    private static MailboxConfig BuildMailboxConfig(MailboxConfigInput input, string id)
    {
        var securityMode = Enum.IsDefined(input.SecurityMode)
            ? input.SecurityMode
            : ImapSecurityMode.SslOnConnect;

        return new MailboxConfig
        {
            Id = id,
            DisplayName = (input.DisplayName ?? string.Empty).Trim(),
            PresetId = ProviderPresets.GetById(input.PresetId).Id,
            ImapHost = (input.ImapHost ?? string.Empty).Trim(),
            ImapPort = input.ImapPort,
            SecurityMode = securityMode,
            Username = (input.Username ?? string.Empty).Trim(),
            FolderName = string.IsNullOrWhiteSpace(input.FolderName) ? "INBOX" : input.FolderName.Trim(),
            WebmailUrl = (input.WebmailUrl ?? string.Empty).Trim(),
            NotificationsEnabled = input.NotificationsEnabled,
            UseIdle = input.UseIdle,
            Enabled = input.Enabled
        };
    }

    private List<MailboxEntryDto> BuildMailboxEntriesUnsafe()
    {
        return _settings.Mailboxes
            .Select(m => new MailboxEntryDto(
                MapMailboxConfig(m),
                _hasPasswordCache.TryGetValue(m.Id, out var hasPwd) && hasPwd))
            .ToList();
    }

    private SettingsChangedPayloadDto BuildSettingsChangedPayloadUnsafe() =>
        new(
            MapGlobalSettings(_settings),
            BuildMailboxEntriesUnsafe(),
            ProviderPresets.GetAll(_settings.Language).Select(MapPreset).ToList());

    private void SendEvent(string type, object payload)
    {
        if (IsDisposed)
        {
            return;
        }

        var json = JsonSerializer.Serialize(new HostEventEnvelope(type, payload), JsonOptions);
        _postJsonToUi(json);
    }

    private void SendOk(string? requestId, object? data = null)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(requestId))
        {
            return;
        }

        var json = JsonSerializer.Serialize(
            new HostResponseEnvelope("response", requestId, true, null, null, data),
            JsonOptions);
        _postJsonToUi(json);
    }

    private void SendError(
        string? requestId,
        string error,
        IReadOnlyList<string>? errors = null,
        object? data = null)
    {
        if (IsDisposed || string.IsNullOrWhiteSpace(requestId))
        {
            return;
        }

        var json = JsonSerializer.Serialize(
            new HostResponseEnvelope("response", requestId, false, error, errors, data),
            JsonOptions);
        _postJsonToUi(json);
    }

    private static bool TryDeserializePayload<T>(JsonElement? element, out T? result)
    {
        result = default;
        if (!element.HasValue || element.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return false;
        }

        try
        {
            result = element.Value.Deserialize<T>(JsonOptions);
            return result is not null;
        }
        catch
        {
            return false;
        }
    }

    private static string SanitizeCommandName(string type)
    {
        var trimmed = type.Trim();
        return trimmed.Length <= 40 ? trimmed : trimmed[..40];
    }

    private GlobalSettingsDto MapGlobalSettings(AppSettings settings)
    {
        var activePause = NotificationPauseSchedule.NormalizeActive(settings.NotificationsPausedUntilUtc, _clock());
        return new GlobalSettingsDto(
            settings.Language,
            settings.Skin,
            settings.TrayMenuSize,
            settings.PollIntervalSeconds,
            settings.SoundEnabled,
            settings.SystemNotificationsEnabled,
            settings.LaunchOnStartup,
            activePause?.UtcDateTime.ToString("O"));
    }

    private static ProviderPresetDto MapPreset(ProviderPreset preset) => new(
        preset.Id,
        preset.Name,
        preset.ImapHost,
        preset.ImapPort,
        preset.SecurityMode,
        preset.DefaultWebmailUrl,
        preset.AccentColorHex,
        preset.AppPasswordHint,
        preset.MultiAccountUrlHint);

    private static MailboxConfigDto MapMailboxConfig(MailboxConfig config) => new(
        config.Id,
        config.DisplayName,
        config.PresetId,
        config.ImapHost,
        config.ImapPort,
        config.SecurityMode,
        config.Username,
        config.EffectiveFolderName,
        config.WebmailUrl,
        config.NotificationsEnabled,
        config.UseIdle,
        config.Enabled);

    private AggregatedMailStateDto MapState(AggregatedMailState state)
    {
        var activePause = NotificationPauseSchedule.NormalizeActive(state.NotificationsPausedUntilUtc, _clock());
        return new AggregatedMailStateDto(
            state.TotalUnread,
            state.ErrorCount,
            state.ActiveMailboxCount,
            state.IsAnyChecking,
            state.Mailboxes.Select(m => new MailboxSnapshotDto(
                m.MailboxId,
                m.DisplayName,
                m.Username,
                m.PresetId,
                m.WebmailUrl,
                m.Enabled,
                m.NotificationsEnabled,
                m.State,
                m.UnreadCount,
                m.LastCheckedUtc?.UtcDateTime.ToString("O"),
                m.LastError,
                m.UsingIdle,
                m.HasError,
                m.Events.Select(ev => new MailboxEventSnapshotDto(
                    ev.Id,
                    ev.TimestampUtc.UtcDateTime.ToString("O"),
                    ev.Kind,
                    ev.Reason,
                    ev.Outcome)).ToList())).ToList(),
            activePause?.UtcDateTime.ToString("O"));
    }

    private void CancelActiveConnectionTest()
    {
        CancellationTokenSource? previous;
        lock (_sync)
        {
            previous = _testConnectionCts;
        }

        TryCancelCts(previous);
    }

    private void CancelActiveUpdateCheck()
    {
        CancellationTokenSource? previous;
        lock (_sync)
        {
            previous = _updateCheckCts;
        }

        TryCancelCts(previous);
    }

    private static void TryCancelCts(CancellationTokenSource? cts)
    {
        if (cts is null)
        {
            return;
        }

        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Previous connection test already ended.
        }
    }

    private bool ShouldRetainWebViewUnsafe() =>
        !_disposed &&
        (_uiRetentionState.ShouldRetain ||
         _activeHostOperations > 0 ||
         _pendingImport is not null ||
         !string.IsNullOrWhiteSpace(_pendingAddMailboxPresetId));

    private bool CaptureRetentionTransitionUnsafe()
    {
        var retaining = ShouldRetainWebViewUnsafe();
        if (retaining == _lastNotifiedRetention)
        {
            return false;
        }

        _lastNotifiedRetention = retaining;
        return true;
    }

    private void NotifyRetentionChanged()
    {
        _onRetentionStateChanged?.Invoke();
    }

    private HostOperationScope BeginHostOperation()
    {
        bool changed;
        lock (_sync)
        {
            _activeHostOperations++;
            changed = CaptureRetentionTransitionUnsafe();
        }

        if (changed)
        {
            NotifyRetentionChanged();
        }

        return new HostOperationScope(this);
    }

    private void EndHostOperation()
    {
        bool changed;
        lock (_sync)
        {
            if (_activeHostOperations > 0)
            {
                _activeHostOperations--;
            }

            changed = CaptureRetentionTransitionUnsafe();
        }

        if (changed)
        {
            NotifyRetentionChanged();
        }
    }

    private sealed class HostOperationScope(WebViewBridge owner) : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0)
            {
                owner.EndHostOperation();
            }
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? activeTest;
        CancellationTokenSource? activeUpdateCheck;
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _isUiReady = false;
            _uiGeneration++;
            _uiRetentionState = WebViewUiRetentionState.Idle;
            _pendingImport = null;
            _pendingAddMailboxPresetId = null;
            _lastNotifiedRetention = false;
            activeTest = _testConnectionCts;
            _testConnectionCts = null;
            activeUpdateCheck = _updateCheckCts;
            _updateCheckCts = null;
        }

        TryCancelCts(activeTest);
        TryCancelCts(activeUpdateCheck);

        if (_ownsUpdateChecker && _updateChecker is IDisposable disposableChecker)
        {
            disposableChecker.Dispose();
        }
    }

    private sealed class ClientEnvelope
    {
        public string? Type { get; set; }
        public string? RequestId { get; set; }
        public JsonElement? Payload { get; set; }
    }

    private sealed class UiLifecycleStatePayload
    {
        public bool HasUnsavedDraft { get; set; }
        public bool HasPasswordInput { get; set; }
        public bool HasOpenDialog { get; set; }
        public bool HasActiveOperation { get; set; }
    }

    private sealed class SaveMailboxPayload
    {
        public bool IsNew { get; set; }
        public MailboxConfigInput? Config { get; set; }
        public string? Password { get; set; }
    }

    private sealed class TestConnectionPayload
    {
        public bool IsNew { get; set; }
        public MailboxConfigInput? Config { get; set; }
        public string? Password { get; set; }
    }

    private sealed class MailboxConfigInput
    {
        public string? Id { get; set; }
        public string? DisplayName { get; set; }
        public string? PresetId { get; set; }
        public string? ImapHost { get; set; }
        public int ImapPort { get; set; } = 993;
        public ImapSecurityMode SecurityMode { get; set; } = ImapSecurityMode.SslOnConnect;
        public string? Username { get; set; }
        public string? FolderName { get; set; }
        public string? WebmailUrl { get; set; }
        public bool NotificationsEnabled { get; set; } = true;
        public bool UseIdle { get; set; } = true;
        public bool Enabled { get; set; } = true;
    }

    private sealed class MailboxIdPayload
    {
        public string? MailboxId { get; set; }
    }

    private sealed class OpenWebmailPayload
    {
        public string? Url { get; set; }
        public string? MailboxId { get; set; }
    }

    private sealed class OpenReleaseUrlPayload
    {
        public string? Url { get; set; }
    }

    private sealed class SetNotificationPausePayload
    {
        public NotificationPausePreset? Preset { get; set; }
    }

    private sealed class UpdateGlobalSettingsPayload
    {
        public string? TrayMenuSize { get; set; }
        public AppSkin? Skin { get; set; }
        public string? Language { get; set; }
        public int? PollIntervalSeconds { get; set; }
        public bool? SoundEnabled { get; set; }
        public bool? SystemNotificationsEnabled { get; set; }
        public bool? LaunchOnStartup { get; set; }
    }

    private sealed record HostEventEnvelope(string Type, object Payload);

    private sealed record HostResponseEnvelope(
        string Type,
        string RequestId,
        bool Ok,
        string? Error,
        IReadOnlyList<string>? Errors,
        object? Data);

    private sealed record GlobalSettingsDto(
        string Language,
        AppSkin Skin,
        string TrayMenuSize,
        int PollIntervalSeconds,
        bool SoundEnabled,
        bool SystemNotificationsEnabled,
        bool LaunchOnStartup,
        string? NotificationsPausedUntilUtc);

    private sealed record ProviderPresetDto(
        string Id,
        string Name,
        string ImapHost,
        int ImapPort,
        ImapSecurityMode SecurityMode,
        string DefaultWebmailUrl,
        string AccentColorHex,
        string AppPasswordHint,
        string MultiAccountUrlHint);

    private sealed record MailboxConfigDto(
        string Id,
        string DisplayName,
        string PresetId,
        string ImapHost,
        int ImapPort,
        ImapSecurityMode SecurityMode,
        string Username,
        string FolderName,
        string WebmailUrl,
        bool NotificationsEnabled,
        bool UseIdle,
        bool Enabled);

    private sealed record MailboxEntryDto(
        MailboxConfigDto Config,
        bool HasStoredPassword);

    private sealed record MailboxEventSnapshotDto(
        long Id,
        string TimestampUtc,
        MailboxEventKind Kind,
        string Reason,
        string Outcome);

    private sealed record MailboxSnapshotDto(
        string MailboxId,
        string DisplayName,
        string Username,
        string PresetId,
        string WebmailUrl,
        bool Enabled,
        bool NotificationsEnabled,
        MailboxConnectionState State,
        int? UnreadCount,
        string? LastCheckedUtc,
        string? LastError,
        bool UsingIdle,
        bool HasError,
        IReadOnlyList<MailboxEventSnapshotDto> RecentEvents);

    private sealed record AggregatedMailStateDto(
        int TotalUnread,
        int ErrorCount,
        int ActiveMailboxCount,
        bool IsAnyChecking,
        IReadOnlyList<MailboxSnapshotDto> Mailboxes,
        string? NotificationsPausedUntilUtc);

    private sealed record PendingActionDto(string Type, string PresetId);

    private sealed record BootstrapPayloadDto(
        GlobalSettingsDto Settings,
        IReadOnlyList<ProviderPresetDto> Presets,
        IReadOnlyList<MailboxEntryDto> Mailboxes,
        AggregatedMailStateDto State,
        PendingActionDto? PendingAction,
        WebViewHostCapabilities Host,
        string AppVersion);

    private sealed record SettingsChangedPayloadDto(
        GlobalSettingsDto Settings,
        IReadOnlyList<MailboxEntryDto> Mailboxes,
        IReadOnlyList<ProviderPresetDto> Presets);

    private sealed record HostCommandDto(string Action, string PresetId);

    private sealed record SaveMailboxResultDto(string MailboxId, string Message);

    private sealed record TestConnectionResultDto(
        bool Success,
        int? UnreadCount,
        bool SupportsIdle,
        string Message);

    private sealed record DeleteMailboxResultDto(string DeletedId);

    private sealed record UpdateGlobalSettingsResultDto(GlobalSettingsDto Settings);

    private sealed record UpdateCheckResultDto(
        UpdateCheckStatus Status,
        string CurrentVersion,
        string? LatestVersion,
        string? ReleaseUrl,
        string? PublishedAtUtc,
        string CheckedAtUtc,
        string Message);

    private sealed record TestNotificationResultDto(
        bool Success,
        string? ErrorMessage);
}
