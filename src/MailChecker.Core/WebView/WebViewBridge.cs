using System.Text.Json;
using System.Text.Json.Serialization;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Core.Security;
using MailChecker.Core.Services;

namespace MailChecker.Core.WebView;

/// <summary>
/// Runtime host platform capabilities reported to the embedded WebView frontend.
/// </summary>
public sealed record WebViewHostCapabilities(
    string Platform,
    bool TrayAvailable,
    bool CanExitFromWindow)
{
    public static WebViewHostCapabilities CreateDefault() => new(
        Platform: OperatingSystem.IsLinux() ? "linux" : "windows",
        TrayAvailable: true,
        CanExitFromWindow: false);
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

    private readonly ICredentialStore _credentialStore;
    private readonly IWebLauncher _webLauncher;
    private readonly MailMonitorCoordinator _coordinator;
    private readonly IAppLogger _logger;
    private readonly Action<AppSettings, string?, string?> _onSettingsCommitted;
    private readonly Action _onHideWindow;
    private readonly Action<string> _postJsonToUi;
    private readonly Action? _onQuitApplication;

    private AppSettings _settings;
    private AggregatedMailState _latestState;
    private WebViewHostCapabilities _hostCapabilities;
    private bool _isUiReady;
    private string? _pendingAddMailboxPresetId;
    private CancellationTokenSource? _testConnectionCts;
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
        Action? onQuitApplication = null)
    {
        _settings = initialSettings.Clone();
        _settings.Normalize();
        _latestState = initialState;
        _credentialStore = credentialStore;
        _webLauncher = webLauncher;
        _coordinator = coordinator;
        _logger = logger;
        _onSettingsCommitted = onSettingsCommitted;
        _onHideWindow = onHideWindow;
        _postJsonToUi = postJsonToUi;
        _hostCapabilities = hostCapabilities ?? WebViewHostCapabilities.CreateDefault();
        _onQuitApplication = onQuitApplication;
    }

    public void UpdateHostCapabilities(WebViewHostCapabilities capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        if (_disposed || _hostCapabilities == capabilities)
        {
            return;
        }

        _hostCapabilities = capabilities;
        if (_isUiReady)
        {
            SendEvent("hostStateChanged", _hostCapabilities);
        }
    }

    public void UpdateLiveState(AggregatedMailState state)
    {
        if (_disposed)
        {
            return;
        }

        _latestState = state;
        if (_isUiReady)
        {
            SendEvent("stateChanged", MapState(state));
        }
    }

    public void SyncAutoStartToggle(bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        _settings.LaunchOnStartup = enabled;
        if (_isUiReady)
        {
            SendSettingsChanged();
        }
    }

    public void SyncGlobalNotificationToggles(bool soundEnabled, bool systemNotificationsEnabled)
    {
        if (_disposed)
        {
            return;
        }

        _settings.SoundEnabled = soundEnabled;
        _settings.SystemNotificationsEnabled = systemNotificationsEnabled;
        if (_isUiReady)
        {
            SendSettingsChanged();
        }
    }

    public void SyncLanguage(string language)
    {
        if (_disposed)
        {
            return;
        }

        _settings.Language = AppLanguages.Normalize(language);
        _latestState = _coordinator.CurrentState;
        if (_isUiReady)
        {
            SendSettingsChanged();
            SendEvent("stateChanged", MapState(_latestState));
        }
    }

    public void SyncTheme(AppSkin skin)
    {
        if (_disposed)
        {
            return;
        }

        _settings.Skin = skin;
        if (_isUiReady)
        {
            SendSettingsChanged();
        }
    }

    public void SyncTrayMenuSize(string menuSize)
    {
        if (_disposed)
        {
            return;
        }

        _settings.TrayMenuSize = TrayMenuSizes.Normalize(menuSize);
    }

    public void RequestAddMailboxFlow(string presetId)
    {
        if (_disposed)
        {
            return;
        }

        var normalizedPreset = ProviderPresets.GetById(presetId).Id;
        if (_isUiReady)
        {
            SendEvent("command", new HostCommandDto("addMailbox", normalizedPreset));
        }
        else
        {
            _pendingAddMailboxPresetId = normalizedPreset;
        }
    }

    public void ResetUiReady()
    {
        CancelActiveConnectionTest();
        _isUiReady = false;
    }

    public async Task HandleIncomingMessageAsync(string rawMessage)
    {
        if (_disposed || string.IsNullOrWhiteSpace(rawMessage))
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
                    HandleReady();
                    break;

                case "saveMailbox":
                    HandleSaveMailbox(requestId, envelope.Payload);
                    break;

                case "testConnection":
                    await HandleTestConnectionAsync(requestId, envelope.Payload);
                    break;

                case "moveMailbox":
                    HandleMoveMailbox(requestId, envelope.Payload);
                    break;

                case "deleteMailbox":
                    HandleDeleteMailbox(requestId, envelope.Payload);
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

                case "updateGlobalSettings":
                    HandleUpdateGlobalSettings(requestId, envelope.Payload);
                    break;

                case "hideWindow":
                    _onHideWindow();
                    break;

                case "quitApplication":
                    if (_hostCapabilities.CanExitFromWindow && _onQuitApplication is not null)
                    {
                        _onQuitApplication();
                    }
                    break;

                default:
                    _logger.Warn($"IPC: rejected unknown command '{SanitizeCommandName(envelope.Type)}'.");
                    SendError(requestId, AppStrings.BridgeUnsupportedCommand(_settings.Language));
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
            SendError(requestId, envelope.Type is "saveMailbox" or "deleteMailbox" or "moveMailbox" or "updateGlobalSettings"
                ? AppStrings.BridgeSaveSettingsFailed(_settings.Language)
                : AppStrings.BridgeInternalError(_settings.Language));
        }
    }

    private void HandleReady()
    {
        CancelActiveConnectionTest();
        _isUiReady = true;

        PendingActionDto? pending = null;
        if (!string.IsNullOrWhiteSpace(_pendingAddMailboxPresetId))
        {
            pending = new PendingActionDto("addMailbox", _pendingAddMailboxPresetId);
            _pendingAddMailboxPresetId = null;
        }

        var bootstrap = new BootstrapPayloadDto(
            Settings: MapGlobalSettings(_settings),
            Presets: ProviderPresets.GetAll(_settings.Language).Select(MapPreset).ToList(),
            Mailboxes: BuildMailboxEntries(),
            State: MapState(_latestState),
            PendingAction: pending,
            Host: _hostCapabilities);

        SendEvent("bootstrap", bootstrap);
    }

    private void HandleSaveMailbox(string? requestId, JsonElement? payloadElement)
    {
        if (!TryDeserializePayload(payloadElement, out SaveMailboxPayload? payload) || payload?.Config is null)
        {
            SendError(requestId, AppStrings.BridgeInvalidMailboxParams(_settings.Language));
            return;
        }

        var enteredPassword = payload.Password;
        if (!string.IsNullOrEmpty(enteredPassword))
        {
            _logger.RegisterSecret(enteredPassword);
        }

        var isNew = payload.IsNew;
        MailboxConfig? existing = null;
        if (!isNew)
        {
            if (string.IsNullOrWhiteSpace(payload.Config.Id))
            {
                SendError(requestId, AppStrings.BridgeEditMailboxIdRequired(_settings.Language));
                return;
            }

            existing = _settings.Mailboxes.FirstOrDefault(
                m => string.Equals(m.Id, payload.Config.Id, StringComparison.OrdinalIgnoreCase));

            if (existing is null)
            {
                SendError(requestId, AppStrings.BridgeEditMailboxNotFound(_settings.Language));
                return;
            }
        }

        var config = BuildMailboxConfig(payload.Config, existing?.Id ?? Guid.NewGuid().ToString("N"));
        var canReuseStoredPassword = CanReuseStoredPassword(isNew, existing, config);

        var validation = MailboxValidator.Validate(config, enteredPassword, canReuseStoredPassword, _settings.Language);
        if (!validation.IsValid)
        {
            SendError(requestId, validation.Errors[0], validation.Errors);
            return;
        }

        var next = _settings.Clone();
        if (existing is null)
        {
            next.Mailboxes.Add(config);
        }
        else
        {
            next.Mailboxes[_settings.Mailboxes.IndexOf(existing)] = config;
        }

        _onSettingsCommitted(next, config.Id, enteredPassword);
        _settings = next;
        _latestState = _coordinator.CurrentState;

        SendSettingsChanged();
        SendEvent("stateChanged", MapState(_latestState));
        SendOk(requestId, new SaveMailboxResultDto(config.Id, AppStrings.BridgeMailboxSaved(_settings.Language)));
    }

    private async Task HandleTestConnectionAsync(string? requestId, JsonElement? payloadElement)
    {
        if (!TryDeserializePayload(payloadElement, out TestConnectionPayload? payload) || payload?.Config is null)
        {
            SendError(requestId, AppStrings.BridgeInvalidTestParams(_settings.Language));
            return;
        }

        var enteredPassword = payload.Password;
        if (!string.IsNullOrEmpty(enteredPassword))
        {
            _logger.RegisterSecret(enteredPassword);
        }

        var isNew = payload.IsNew;
        MailboxConfig? existing = null;
        if (!isNew && !string.IsNullOrWhiteSpace(payload.Config.Id))
        {
            existing = _settings.Mailboxes.FirstOrDefault(
                m => string.Equals(m.Id, payload.Config.Id, StringComparison.OrdinalIgnoreCase));
        }

        // For new mailboxes use a fresh temporary ID so an attacker cannot probe another stored credential.
        var candidateId = !isNew && existing is not null
            ? existing.Id
            : Guid.NewGuid().ToString("N");

        var config = BuildMailboxConfig(payload.Config, candidateId);
        var canReuseStoredPassword = CanReuseStoredPassword(isNew, existing, config);

        var validation = MailboxValidator.Validate(config, enteredPassword, canReuseStoredPassword, _settings.Language);
        if (!validation.IsValid)
        {
            SendError(requestId, validation.Errors[0], validation.Errors);
            return;
        }

        // Defense in depth: never reuse a stored password if host or username changed.
        if (!canReuseStoredPassword && string.IsNullOrEmpty(enteredPassword))
        {
            SendError(requestId, AppStrings.ConnectionTestPasswordRequired(_settings.Language));
            return;
        }

        CancelActiveConnectionTest();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        _testConnectionCts = cts;

        try
        {
            var result = await _coordinator.TestConnectionAsync(
                config,
                string.IsNullOrEmpty(enteredPassword) ? null : enteredPassword,
                cts.Token,
                _settings.Language);

            if (_disposed)
            {
                return;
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
            if (ReferenceEquals(_testConnectionCts, cts))
            {
                _testConnectionCts = null;
            }
        }
    }

    private sealed record MoveMailboxPayload(string? MailboxId, string? TargetId);

    private void HandleMoveMailbox(string? requestId, JsonElement? payloadElement)
    {
        if (!TryDeserializePayload(payloadElement, out MoveMailboxPayload? payload) ||
            string.IsNullOrWhiteSpace(payload?.MailboxId) || string.IsNullOrWhiteSpace(payload.TargetId))
        {
            SendError(requestId, AppStrings.BridgeMailboxIdRequired(_settings.Language));
            return;
        }

        var from = _settings.Mailboxes.FindIndex(m => m.Id == payload.MailboxId);
        var to = _settings.Mailboxes.FindIndex(m => m.Id == payload.TargetId);
        if (from < 0 || to < 0)
        {
            SendError(requestId, AppStrings.BridgeMailboxNotFound(_settings.Language));
            return;
        }

        if (from != to)
        {
            var next = _settings.Clone();
            var mailbox = next.Mailboxes[from];
            next.Mailboxes.RemoveAt(from);
            next.Mailboxes.Insert(to, mailbox);
            _onSettingsCommitted(next, null, null);
            _settings = next;
            _latestState = _coordinator.CurrentState;
            SendSettingsChanged();
            SendEvent("stateChanged", MapState(_latestState));
        }
        SendOk(requestId);
    }

    private void HandleDeleteMailbox(string? requestId, JsonElement? payloadElement)
    {
        if (!TryDeserializePayload(payloadElement, out MailboxIdPayload? payload) ||
            string.IsNullOrWhiteSpace(payload?.MailboxId))
        {
            SendError(requestId, AppStrings.BridgeMailboxIdRequired(_settings.Language));
            return;
        }

        var existing = _settings.Mailboxes.FirstOrDefault(
            m => string.Equals(m.Id, payload.MailboxId, StringComparison.OrdinalIgnoreCase));

        if (existing is null)
        {
            SendError(requestId, AppStrings.BridgeMailboxNotFound(_settings.Language));
            return;
        }

        CancelActiveConnectionTest();
        var next = _settings.Clone();
        next.Mailboxes.RemoveAll(m => m.Id == existing.Id);
        _onSettingsCommitted(next, null, null);
        _settings = next;
        try
        {
            _credentialStore.DeletePassword(existing.Id);
        }
        catch (Exception ex)
        {
            _logger.Error("Mailbox removed, but deleting its stored password failed.", ex);
            SendSettingsChanged();
            SendError(requestId, AppStrings.BridgeMailboxDeletedPasswordFailed(_settings.Language));
            return;
        }

        _latestState = _coordinator.CurrentState;

        SendSettingsChanged();
        SendEvent("stateChanged", MapState(_latestState));
        SendOk(requestId, new DeleteMailboxResultDto(existing.Id));
    }

    private void HandleRefreshMailbox(string? requestId, JsonElement? payloadElement)
    {
        if (!TryDeserializePayload(payloadElement, out MailboxIdPayload? payload) ||
            string.IsNullOrWhiteSpace(payload?.MailboxId))
        {
            SendError(requestId, AppStrings.BridgeMailboxIdRequired(_settings.Language));
            return;
        }

        var exists = _settings.Mailboxes.Any(
            m => string.Equals(m.Id, payload.MailboxId, StringComparison.OrdinalIgnoreCase));

        if (!exists)
        {
            SendError(requestId, AppStrings.BridgeMailboxNotFound(_settings.Language));
            return;
        }

        _coordinator.TriggerManualRefresh(payload.MailboxId);
        SendOk(requestId);
    }

    private void HandleOpenWebmail(string? requestId, JsonElement? payloadElement)
    {
        if (!TryDeserializePayload(payloadElement, out OpenWebmailPayload? payload) || payload is null)
        {
            SendError(requestId, AppStrings.BridgeOpenWebmailMissingUrl(_settings.Language));
            return;
        }

        var url = payload.Url;
        if (string.IsNullOrWhiteSpace(url) && !string.IsNullOrWhiteSpace(payload.MailboxId))
        {
            url = _settings.Mailboxes
                .FirstOrDefault(m => string.Equals(m.Id, payload.MailboxId, StringComparison.OrdinalIgnoreCase))
                ?.WebmailUrl;
        }

        if (!_webLauncher.TryOpen(url, out var error))
        {
            SendError(requestId, error ?? AppStrings.BridgeOpenWebmailSpecifyUrl(_settings.Language));
            return;
        }

        SendOk(requestId);
    }

    private void HandleUpdateGlobalSettings(string? requestId, JsonElement? payloadElement)
    {
        if (!TryDeserializePayload(payloadElement, out UpdateGlobalSettingsPayload? payload) || payload is null)
        {
            SendError(requestId, AppStrings.BridgeInvalidGlobalSettings(_settings.Language));
            return;
        }

        var next = _settings.Clone();
        next.Skin = payload.Skin ?? next.Skin;
        next.Language = payload.Language is not null ? AppLanguages.Normalize(payload.Language) : next.Language;
        next.LaunchOnStartup = payload.LaunchOnStartup ?? next.LaunchOnStartup;
        next.PollIntervalSeconds = payload.PollIntervalSeconds ?? next.PollIntervalSeconds;
        next.SoundEnabled = payload.SoundEnabled ?? next.SoundEnabled;
        next.SystemNotificationsEnabled = payload.SystemNotificationsEnabled ?? next.SystemNotificationsEnabled;

        var languageChanged = !string.Equals(_settings.Language, next.Language, StringComparison.OrdinalIgnoreCase);

        _onSettingsCommitted(next, null, null);
        _settings = next;
        _latestState = _coordinator.CurrentState;

        SendSettingsChanged();
        if (languageChanged)
        {
            SendEvent("stateChanged", MapState(_latestState));
        }

        SendOk(requestId, new UpdateGlobalSettingsResultDto(MapGlobalSettings(_settings)));
    }

    private bool CanReuseStoredPassword(bool isNew, MailboxConfig? existing, MailboxConfig candidate)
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

        return sameHost && sameUsername && _credentialStore.HasPassword(existing.Id);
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

    private List<MailboxEntryDto> BuildMailboxEntries()
    {
        return _settings.Mailboxes
            .Select(m => new MailboxEntryDto(MapMailboxConfig(m), _credentialStore.HasPassword(m.Id)))
            .ToList();
    }

    private void SendSettingsChanged()
    {
        SendEvent(
            "settingsChanged",
            new SettingsChangedPayloadDto(
                MapGlobalSettings(_settings),
                BuildMailboxEntries(),
                ProviderPresets.GetAll(_settings.Language).Select(MapPreset).ToList()));
    }

    private void SendEvent(string type, object payload)
    {
        if (_disposed)
        {
            return;
        }

        var json = JsonSerializer.Serialize(new HostEventEnvelope(type, payload), JsonOptions);
        _postJsonToUi(json);
    }

    private void SendOk(string? requestId, object? data = null)
    {
        if (_disposed || string.IsNullOrWhiteSpace(requestId))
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
        if (_disposed || string.IsNullOrWhiteSpace(requestId))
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

    private static GlobalSettingsDto MapGlobalSettings(AppSettings settings) => new(
        settings.Language,
        settings.Skin,
        settings.PollIntervalSeconds,
        settings.SoundEnabled,
        settings.SystemNotificationsEnabled,
        settings.LaunchOnStartup);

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

    private static AggregatedMailStateDto MapState(AggregatedMailState state) => new(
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
            m.HasError)).ToList());

    private void CancelActiveConnectionTest()
    {
        var previous = _testConnectionCts;
        if (previous is null)
        {
            return;
        }

        try
        {
            previous.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Previous connection test already ended.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        CancelActiveConnectionTest();
        _testConnectionCts = null;
    }

    private sealed class ClientEnvelope
    {
        public string? Type { get; set; }
        public string? RequestId { get; set; }
        public JsonElement? Payload { get; set; }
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

    private sealed class UpdateGlobalSettingsPayload
    {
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
        int PollIntervalSeconds,
        bool SoundEnabled,
        bool SystemNotificationsEnabled,
        bool LaunchOnStartup);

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
        bool HasError);

    private sealed record AggregatedMailStateDto(
        int TotalUnread,
        int ErrorCount,
        int ActiveMailboxCount,
        bool IsAnyChecking,
        IReadOnlyList<MailboxSnapshotDto> Mailboxes);

    private sealed record PendingActionDto(string Type, string PresetId);

    private sealed record BootstrapPayloadDto(
        GlobalSettingsDto Settings,
        IReadOnlyList<ProviderPresetDto> Presets,
        IReadOnlyList<MailboxEntryDto> Mailboxes,
        AggregatedMailStateDto State,
        PendingActionDto? PendingAction,
        WebViewHostCapabilities Host);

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
}
