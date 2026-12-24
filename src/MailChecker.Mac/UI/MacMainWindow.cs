using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.WebView;
using MailChecker.Mac.Native;

namespace MailChecker.Mac.UI;

/// <summary>
/// Native AppKit NSWindow + WKWebView settings window reusing the shared React/shadcn UI,
/// EmbeddedWebAssets (served over custom mailchecker:// scheme with zero HTTP server),
/// and WebViewBridge IPC.
/// </summary>
internal sealed class MacMainWindow : IDisposable
{
    private enum FallbackKind
    {
        None = 0,
        MissingWebDist = 1,
        InitFailed = 2,
        ProcessExited = 3
    }

    private readonly IAppLogger _logger;
    private readonly EmbeddedWebAssets _assets;
    private readonly WebViewBridge _bridge;
    private readonly WebViewIdleReleaseController _lifecycle;
    private readonly Action _onQuitApplication;
    private readonly McMacFileDialogCallback _fileDialogCallback;
    private readonly IntPtr _fileDialogCallbackPtr;

    private string _language;
    private AppSkin _skin;
    private bool _trayAvailable;
    private FallbackKind _activeFallback = FallbackKind.None;
    private int _crashReloadAttempts;
    private long _webViewSessionId;
    private bool _webViewAttached;
    private bool _loggedReadyHandshake;
    private bool _allowClose;
    private bool _windowCreated;
    private bool _disposed;

    public MacMainWindow(
        AppSettings initialSettings,
        AggregatedMailState initialState,
        ICredentialStore credentialStore,
        IWebLauncher webLauncher,
        MailMonitorCoordinator coordinator,
        IAppLogger logger,
        Action<AppSettings, string?, string?> onSettingsCommitted,
        Action onQuitApplication,
        bool trayAvailable,
        Func<AppSettings, string?, string?, Task>? onSettingsCommittedAsync = null,
        IUpdateChecker? updateChecker = null,
        Func<string, Task<TestNotificationResult>>? sendTestNotificationAsync = null)
    {
        _logger = logger;
        _onQuitApplication = onQuitApplication;
        _language = AppLanguages.Normalize(initialSettings.Language);
        _skin = initialSettings.Skin;
        _trayAvailable = trayAvailable;

        _fileDialogCallback = OnFileDialogCompleted;
        _fileDialogCallbackPtr = Marshal.GetFunctionPointerForDelegate(_fileDialogCallback);

        _assets = new EmbeddedWebAssets(
            assembly: typeof(MacMainWindow).Assembly,
            resourcePrefix: EmbeddedWebAssets.MacResourcePrefix,
            allowedScheme: EmbeddedWebAssets.MacScheme);

        WebViewIdleReleaseController? lifecycle = null;
        _bridge = new WebViewBridge(
            initialSettings: initialSettings,
            initialState: initialState,
            credentialStore: credentialStore,
            webLauncher: webLauncher,
            coordinator: coordinator,
            logger: logger,
            onSettingsCommitted: onSettingsCommitted,
            onHideWindow: HideToTrayIfPossible,
            postJsonToUi: PostJsonToWebView,
            hostCapabilities: new WebViewHostCapabilities("macos", _trayAvailable, CanExitFromWindow: true),
            onQuitApplication: _onQuitApplication,
            onSettingsCommittedAsync: onSettingsCommittedAsync,
            dispatchToUi: MacNative.PostToMainThread,
            chooseBackupFile: ChooseBackupFileAsync,
            updateChecker: updateChecker,
            sendTestNotificationAsync: sendTestNotificationAsync,
            onRetentionStateChanged: () => lifecycle?.NotifyRetentionStateChanged());

        _lifecycle = new WebViewIdleReleaseController(
            isRetentionActive: () => _bridge.ShouldRetainWebView,
            onReleaseRequested: OnIdleReleaseRequested,
            trayAvailable: _trayAvailable);
        lifecycle = _lifecycle;

        CreateNativeWindow();
    }

    /// <summary>
    /// Safely wraps a JSON host message into a JS invocation without raw interpolation or eval.
    /// </summary>
    public static string BuildReceiveScript(string rawJson)
    {
        var encoded = JsonSerializer.Serialize(rawJson)
            .Replace("\u2028", "\\u2028", StringComparison.Ordinal)
            .Replace("\u2029", "\\u2029", StringComparison.Ordinal)
            .Replace("</", "<\\/", StringComparison.Ordinal);
        return $"window.__mailCheckerReceive?.({encoded});";
    }

    public void AllowApplicationExit() => _allowClose = true;

    public void ShowAndFocus()
    {
        if (_disposed || !_windowCreated)
        {
            return;
        }

        _lifecycle.OnWindowShown();
        EnsureWebViewActive();
        MacNative.mc_mac_window_show();
    }

    public void HideWindow()
    {
        if (_disposed || !_windowCreated)
        {
            return;
        }

        MacNative.mc_mac_window_hide();
        if (_trayAvailable && !_allowClose)
        {
            _lifecycle.OnWindowHiddenToTray();
        }
    }

    public void UpdateTrayAvailability(bool trayAvailable)
    {
        if (_disposed)
        {
            return;
        }

        _trayAvailable = trayAvailable;
        _lifecycle.SetTrayAvailable(_trayAvailable);
        _bridge.UpdateHostCapabilities(new WebViewHostCapabilities("macos", _trayAvailable, CanExitFromWindow: true));
    }

    public void UpdateLiveState(AggregatedMailState state)
    {
        if (!_disposed)
        {
            _bridge.UpdateLiveState(state);
        }
    }

    public void SyncAutoStartToggle(bool enabled)
    {
        if (!_disposed)
        {
            _bridge.SyncAutoStartToggle(enabled);
        }
    }

    public void SyncGlobalNotificationToggles(
        bool soundEnabled,
        bool systemNotificationsEnabled,
        bool? restoreSoundEnabled = null,
        bool? restoreSystemNotificationsEnabled = null)
    {
        if (!_disposed)
        {
            _bridge.SyncGlobalNotificationToggles(
                soundEnabled,
                systemNotificationsEnabled,
                restoreSoundEnabled,
                restoreSystemNotificationsEnabled);
        }
    }

    public void SyncNotificationsPausedUntil(DateTimeOffset? pausedUntilUtc)
    {
        if (!_disposed)
        {
            _bridge.SyncNotificationsPausedUntil(pausedUntilUtc);
        }
    }

    public void ApplyLanguage(string language)
    {
        if (_disposed)
        {
            return;
        }

        _language = AppLanguages.Normalize(language);
        if (_windowCreated)
        {
            MacNative.mc_mac_window_set_title(AppStrings.AppName(_language));
        }

        if (_activeFallback != FallbackKind.None)
        {
            ShowFallbackPanel(_activeFallback);
        }
    }

    public void SyncLanguage(string language)
    {
        if (_disposed)
        {
            return;
        }

        ApplyLanguage(language);
        _bridge.SyncLanguage(_language);
    }

    public void ApplyTheme(AppSkin skin, bool fromTray = false)
    {
        if (_disposed)
        {
            return;
        }

        _skin = skin;
        if (_windowCreated)
        {
            MacNative.mc_mac_window_apply_theme((int)_skin);
        }

        if (fromTray)
        {
            _bridge.SyncTheme(_skin);
        }
    }

    public void OpenAddMailboxFlow(string presetId = ProviderPresets.GmailId)
    {
        if (!_disposed)
        {
            _bridge.RequestAddMailboxFlow(presetId);
        }
    }

    internal int HandleWindowShouldClose()
    {
        if (_allowClose)
        {
            return 1;
        }

        if (_trayAvailable)
        {
            _lifecycle.OnWindowHiddenToTray();
            return 0; // Native window hides and switches back to Accessory mode.
        }

        // Without a menu bar status item, closing the window exits cleanly instead of leaving
        // an unreachable background process.
        MacNative.PostToMainThread(_onQuitApplication);
        return 0;
    }

    internal int HandleSchemeRequest(
        IntPtr urlUtf8,
        out IntPtr outBytes,
        out int outLength,
        out IntPtr outContentTypeUtf8,
        out int outStatusCode)
    {
        outBytes = IntPtr.Zero;
        outLength = 0;
        outContentTypeUtf8 = IntPtr.Zero;
        outStatusCode = 404;

        if (_disposed)
        {
            outStatusCode = 499;
            return 0;
        }

        var rawUri = urlUtf8 != IntPtr.Zero ? Marshal.PtrToStringUTF8(urlUtf8) : null;
        if (!_assets.IsTrustedRequestUri(rawUri, out var parsedUri) || parsedUri is null)
        {
            outStatusCode = 403;
            outContentTypeUtf8 = AllocNativeUtf8("text/plain; charset=utf-8");
            return 0;
        }

        if (!_assets.TryReadAssetBytes(parsedUri, out var bytes, out var contentType) || bytes is null)
        {
            outStatusCode = 404;
            outContentTypeUtf8 = AllocNativeUtf8("text/plain; charset=utf-8");
            return 0;
        }

        var nativeBuffer = MacNative.mc_mac_alloc(bytes.Length);
        if (nativeBuffer == IntPtr.Zero)
        {
            outStatusCode = 500;
            return 0;
        }

        if (bytes.Length > 0)
        {
            Marshal.Copy(bytes, 0, nativeBuffer, bytes.Length);
        }

        outBytes = nativeBuffer;
        outLength = bytes.Length;
        outContentTypeUtf8 = AllocNativeUtf8(contentType);
        outStatusCode = 200;
        return 1;
    }

    internal int HandleNavigationPolicy(IntPtr urlUtf8)
    {
        var rawUri = urlUtf8 != IntPtr.Zero ? Marshal.PtrToStringUTF8(urlUtf8) : null;
        if (_assets.IsAllowedNavigationUri(rawUri))
        {
            return 1;
        }

        _logger.Warn("WKWebView: blocked external or disallowed navigation.");
        return 0;
    }

    internal int HandleResponsePolicy(IntPtr urlUtf8)
    {
        var rawUri = urlUtf8 != IntPtr.Zero ? Marshal.PtrToStringUTF8(urlUtf8) : null;
        return _assets.IsTrustedRequestUri(rawUri, out _) ? 1 : 0;
    }

    internal void HandleScriptMessage(IntPtr sourceUrlUtf8, IntPtr bodyUtf8)
    {
        if (_disposed)
        {
            return;
        }

        var sourceUrl = sourceUrlUtf8 != IntPtr.Zero ? Marshal.PtrToStringUTF8(sourceUrlUtf8) : null;
        if (!_assets.IsTrustedIpcUri(sourceUrl))
        {
            _logger.Warn("IPC: rejected message from untrusted WKWebView origin.");
            return;
        }

        var rawMessage = bodyUtf8 != IntPtr.Zero ? Marshal.PtrToStringUTF8(bodyUtf8) : null;
        if (string.IsNullOrWhiteSpace(rawMessage))
        {
            return;
        }

        if (!_loggedReadyHandshake && IsReadyEnvelope(rawMessage))
        {
            _loggedReadyHandshake = true;
            _logger.Info("WKWebView IPC ready handshake succeeded.");
        }

        _ = DispatchBridgeMessageAsync(rawMessage);
    }

    internal void HandleWebProcessTerminated()
    {
        _logger.Error("WKWebView web content process terminated unexpectedly.");
        _bridge.ResetUiReady();

        if (_disposed || !_webViewAttached)
        {
            return;
        }

        var failedSessionId = Volatile.Read(ref _webViewSessionId);
        if (_crashReloadAttempts == 0)
        {
            _crashReloadAttempts++;
            _loggedReadyHandshake = false;
            MacNative.mc_mac_window_reload_url(EmbeddedWebAssets.MacEntryUrl);
            return;
        }

        MacNative.PostToMainThread(() =>
        {
            if (!_disposed && _webViewAttached && Volatile.Read(ref _webViewSessionId) == failedSessionId)
            {
                DetachWebView();
                ShowFallbackPanel(FallbackKind.ProcessExited);
            }
        });
    }

    internal void HandleFallbackRetry()
    {
        if (!_disposed)
        {
            InitializeContent();
        }
    }

    private void CreateNativeWindow()
    {
        _windowCreated = MacNative.mc_mac_window_create(AppStrings.AppName(_language), (int)_skin) != 0;
        if (!_windowCreated)
        {
            _logger.Error("Failed to create macOS NSWindow for settings UI.");
        }
    }

    private void EnsureWebViewActive()
    {
        if (_disposed || !_windowCreated || _webViewAttached)
        {
            return;
        }

        InitializeContent();
    }

    private void OnIdleReleaseRequested(long releaseToken)
    {
        MacNative.PostToMainThread(() =>
        {
            if (_disposed || _allowClose || !_windowCreated)
            {
                return;
            }

            if (!_lifecycle.TryConsumeRelease(releaseToken))
            {
                return;
            }

            DetachWebView(notifyLifecycleDetached: false);
            _logger.Info("WKWebView released after hiding settings window to menu bar.");
        });
    }

    private void DetachWebView(bool notifyLifecycleDetached = true)
    {
        Interlocked.Increment(ref _webViewSessionId);
        _webViewAttached = false;
        _loggedReadyHandshake = false;
        if (notifyLifecycleDetached)
        {
            _lifecycle.OnWebViewDetached();
        }

        _bridge.ResetUiReady();

        if (_windowCreated)
        {
            MacNative.mc_mac_window_detach_webview();
        }
    }

    private void InitializeContent()
    {
        if (!_windowCreated || _disposed)
        {
            return;
        }

        _activeFallback = FallbackKind.None;
        DetachWebView();

        if (!_assets.HasIndexHtml)
        {
            _logger.Error("Embedded frontend build (dist/index.html) is missing from MailChecker.Mac resources.");
            ShowFallbackPanel(FallbackKind.MissingWebDist);
            return;
        }

        _crashReloadAttempts = 0;
        Interlocked.Increment(ref _webViewSessionId);
        if (MacNative.mc_mac_window_init_webview(EmbeddedWebAssets.MacEntryUrl) == 0)
        {
            _logger.Error("Failed to initialize WKWebView.");
            ShowFallbackPanel(FallbackKind.InitFailed);
            return;
        }

        _webViewAttached = true;
        _lifecycle.OnWebViewAttached();
        _logger.Info("WKWebView initialized.");
    }

    private void ShowFallbackPanel(FallbackKind kind)
    {
        if (_disposed || !_windowCreated)
        {
            return;
        }

        _activeFallback = kind;
        var (title, description) = kind switch
        {
            FallbackKind.MissingWebDist => (
                AppStrings.FallbackMissingDistTitle(_language),
                AppStrings.MacFallbackMissingDistDescription(_language)),
            FallbackKind.ProcessExited => (
                AppStrings.MacFallbackProcessExitedTitle(_language),
                AppStrings.MacFallbackProcessExitedDescription(_language)),
            _ => (
                AppStrings.FallbackInitFailedTitle(_language),
                AppStrings.MacFallbackInitFailedDescription(_language))
        };

        MacNative.mc_mac_window_show_fallback(
            title,
            description,
            AppStrings.FallbackRetryButton(_language),
            AppStrings.TrayMenuExit(_language));
    }

    private Task<string?> ChooseBackupFileAsync(bool export)
    {
        if (_disposed)
        {
            return Task.FromResult<string?>(null);
        }

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var handle = GCHandle.Alloc(tcs);
        var defaultName = export ? $"MailChecker-{DateTime.Now:yyyy-MM-dd}.json" : string.Empty;

        try
        {
            MacNative.mc_mac_choose_backup_file(
                export ? 1 : 0,
                AppStrings.BackupTitle(export, _language),
                defaultName,
                _fileDialogCallbackPtr,
                GCHandle.ToIntPtr(handle));
            return tcs.Task;
        }
        catch
        {
            handle.Free();
            return Task.FromResult<string?>(null);
        }
    }

    private static void OnFileDialogCompleted(IntPtr pathUtf8, IntPtr ctx)
    {
        if (ctx == IntPtr.Zero)
        {
            return;
        }

        var handle = GCHandle.FromIntPtr(ctx);
        try
        {
            if (handle.Target is TaskCompletionSource<string?> tcs)
            {
                var path = pathUtf8 != IntPtr.Zero ? Marshal.PtrToStringUTF8(pathUtf8) : null;
                tcs.TrySetResult(string.IsNullOrWhiteSpace(path) ? null : path);
            }
        }
        finally
        {
            handle.Free();
        }
    }

    private async Task DispatchBridgeMessageAsync(string rawMessage)
    {
        try
        {
            await _bridge.HandleIncomingMessageAsync(rawMessage);
        }
        catch (Exception ex)
        {
            _logger.Error("IPC: unhandled exception in WebViewBridge.", ex);
        }
    }

    private void PostJsonToWebView(string json)
    {
        if (_disposed || !_windowCreated || !_webViewAttached)
        {
            return;
        }

        var sessionId = Volatile.Read(ref _webViewSessionId);
        var script = BuildReceiveScript(json);
        MacNative.PostToMainThread(() =>
        {
            if (!_disposed &&
                _windowCreated &&
                _webViewAttached &&
                Volatile.Read(ref _webViewSessionId) == sessionId)
            {
                MacNative.mc_mac_window_eval_js(script);
            }
        });
    }

    private void HideToTrayIfPossible()
    {
        if (_disposed || !_windowCreated)
        {
            return;
        }

        if (_trayAvailable)
        {
            MacNative.PostToMainThread(HideWindow);
        }
    }

    private static IntPtr AllocNativeUtf8(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        var ptr = MacNative.mc_mac_alloc(bytes.Length + 1);
        if (ptr == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        if (bytes.Length > 0)
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
        }

        Marshal.WriteByte(ptr, bytes.Length, 0);
        return ptr;
    }

    private static bool IsReadyEnvelope(string rawMessage)
    {
        try
        {
            using var doc = JsonDocument.Parse(rawMessage);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("type", out var typeEl) &&
                   typeEl.ValueKind == JsonValueKind.String &&
                   string.Equals(typeEl.GetString(), "ready", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _allowClose = true;
        _webViewAttached = false;
        Interlocked.Increment(ref _webViewSessionId);
        _lifecycle.Dispose();
        _bridge.Dispose();

        if (_windowCreated)
        {
            _windowCreated = false;
            MacNative.mc_mac_window_destroy();
        }
    }
}
