using System.Runtime.InteropServices;
using System.Text.Json;
using MailChecker.Core.Imap;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Presets;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Core.WebView;
using MailChecker.Linux.Native;

namespace MailChecker.Linux.UI;

/// <summary>
/// Native GTK 3 + WebKit2GTK settings window reusing the shared React/shadcn UI,
/// EmbeddedWebAssets (served via custom mailchecker:// scheme with zero HTTP server),
/// and WebViewBridge IPC.
/// </summary>
internal sealed class LinuxMainWindow : IDisposable
{
    public const string ScriptMessageHandlerName = "mailchecker";

    private enum FallbackKind
    {
        None = 0,
        MissingWebDist = 1,
        WebKitMissing = 2,
        InitFailed = 3,
        ProcessExited = 4
    }

    private sealed class WebViewSession
    {
        public volatile bool Detached;
    }

    private readonly IAppLogger _logger;
    private readonly EmbeddedWebAssets _assets;
    private readonly WebViewBridge _bridge;
    private readonly WebViewIdleReleaseController _lifecycle;
    private readonly Action _onQuitApplication;
    private readonly List<(IntPtr Instance, nuint HandlerId)> _webViewSignals = new();
    private readonly List<(IntPtr Instance, nuint HandlerId)> _fallbackSignals = new();

    private IntPtr _window;
    private nuint _windowDeleteSignalId;
    private IntPtr _rootContainer;
    private IntPtr _webContext;
    private IntPtr _userContentManager;
    private IntPtr _webView;
    private WebViewSession? _activeSession;
    private IntPtr _fallbackBox;
    private static uint _assetsErrorQuark;
    private string _language;
    private AppSkin _skin;
    private bool _trayAvailable;
    private FallbackKind _activeFallback = FallbackKind.None;
    private int _crashReloadAttempts;
    private bool _allowClose;
    private bool _disposed;

    public bool IsVisible => !_disposed && _window != IntPtr.Zero && GtkNative.gtk_widget_get_visible(_window) != 0;

    public LinuxMainWindow(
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

        _assets = new EmbeddedWebAssets(
            assembly: typeof(LinuxMainWindow).Assembly,
            resourcePrefix: EmbeddedWebAssets.LinuxResourcePrefix,
            allowedScheme: EmbeddedWebAssets.LinuxScheme);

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
            hostCapabilities: new WebViewHostCapabilities("linux", _trayAvailable, CanExitFromWindow: true),
            onQuitApplication: _onQuitApplication,
            onSettingsCommittedAsync: onSettingsCommittedAsync,
            dispatchToUi: GLibNative.PostToMainLoop,
            chooseBackupFile: export => Task.FromResult(ChooseBackupFile(export)),
            updateChecker: updateChecker,
            sendTestNotificationAsync: sendTestNotificationAsync,
            onRetentionStateChanged: () => lifecycle?.NotifyRetentionStateChanged());

        _lifecycle = new WebViewIdleReleaseController(
            isRetentionActive: () => _bridge.ShouldRetainWebView,
            onReleaseRequested: OnIdleReleaseRequested,
            trayAvailable: _trayAvailable);
        lifecycle = _lifecycle;

        BuildGtkWindow();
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
        if (_disposed || _window == IntPtr.Zero)
        {
            return;
        }

        _lifecycle.OnWindowShown();
        EnsureWebViewActive();

        GtkNative.gtk_widget_show_all(_window);
        GtkNative.gtk_window_deiconify(_window);
        GtkNative.gtk_window_present(_window);
    }

    public void HideWindow()
    {
        if (_disposed || _window == IntPtr.Zero)
        {
            return;
        }

        GtkNative.gtk_widget_hide(_window);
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
        _bridge.UpdateHostCapabilities(new WebViewHostCapabilities("linux", _trayAvailable, CanExitFromWindow: true));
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
        if (_window != IntPtr.Zero)
        {
            GtkNative.gtk_window_set_title(_window, AppStrings.AppName(_language));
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
        ApplyNativeGtkTheme(_skin == AppSkin.White);

        if (_webView != IntPtr.Zero)
        {
            var bg = GetCanvasRgba();
            WebKitNative.webkit_web_view_set_background_color(_webView, ref bg);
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

    private void BuildGtkWindow()
    {
        _window = GtkNative.gtk_window_new(GtkNative.GtkWindowToplevel);
        GtkNative.gtk_window_set_title(_window, AppStrings.AppName(_language));
        GtkNative.gtk_window_set_default_size(_window, 960, 766);
        GtkNative.gtk_widget_set_size_request(_window, 800, 540);
        GtkNative.gtk_window_set_position(_window, GtkNative.GtkWinPosCenter);

        var iconRgba = LinuxIconRenderer.RenderAppIconRgba();
        var iconPixbuf = GtkNative.CreatePixbufFromRgba(iconRgba, 48, 48);
        if (iconPixbuf != IntPtr.Zero)
        {
            GtkNative.gtk_window_set_icon(_window, iconPixbuf);
            GLibNative.g_object_unref(iconPixbuf);
        }

        _rootContainer = GtkNative.gtk_box_new(GtkNative.GtkOrientationVertical, 0);
        GtkNative.gtk_container_add(_window, _rootContainer);

        ApplyNativeGtkTheme(_skin == AppSkin.White);

        GtkEventCallback onDeleteEvent = OnWindowDeleteEvent;
        _windowDeleteSignalId = GLibNative.ConnectSignal(_window, "delete-event", onDeleteEvent);
    }

    private void EnsureWebViewActive()
    {
        if (_disposed || _window == IntPtr.Zero || _webView != IntPtr.Zero)
        {
            return;
        }

        InitializeContent();
    }

    private void OnIdleReleaseRequested(long releaseToken)
    {
        GLibNative.PostToMainLoop(() =>
        {
            if (_disposed || _allowClose || IsVisible)
            {
                return;
            }

            if (!_lifecycle.TryConsumeRelease(releaseToken))
            {
                return;
            }

            DetachWebView(notifyLifecycleDetached: false);
            _logger.Info("WebKitGTK view released after hiding settings window to tray.");
        });
    }

    private void InitializeContent()
    {
        ClearFallbackPanel();
        DetachWebView();

        if (!_assets.HasIndexHtml)
        {
            _logger.Error("Embedded frontend build (dist/index.html) is missing from MailChecker.Linux resources.");
            ShowFallbackPanel(FallbackKind.MissingWebDist);
            return;
        }

        if (!WebKitNative.EnsureLoaded())
        {
            _logger.Warn("WebKit2GTK runtime library (libwebkit2gtk-4.1.so.0 / 4.0.so.37) was not found.");
            ShowFallbackPanel(FallbackKind.WebKitMissing);
            return;
        }

        try
        {
            _webContext = WebKitNative.webkit_web_context_new_ephemeral();
            if (_webContext == IntPtr.Zero)
            {
                throw new InvalidOperationException("webkit_web_context_new_ephemeral returned NULL.");
            }

            var session = new WebViewSession();
            _activeSession = session;

            var secMgr = WebKitNative.webkit_web_context_get_security_manager(_webContext);
            if (secMgr != IntPtr.Zero)
            {
                WebKitNative.webkit_security_manager_register_uri_scheme_as_secure(secMgr, EmbeddedWebAssets.LinuxScheme);
                WebKitNative.webkit_security_manager_register_uri_scheme_as_cors_enabled(secMgr, EmbeddedWebAssets.LinuxScheme);
            }

            WebKitUriSchemeRequestCallback schemeHandler = (request, _) => OnUriSchemeRequest(request, session);
            var schemeHandle = GCHandle.Alloc(schemeHandler);
            WebKitNative.webkit_web_context_register_uri_scheme(
                _webContext,
                EmbeddedWebAssets.LinuxScheme,
                Marshal.GetFunctionPointerForDelegate(schemeHandler),
                GCHandle.ToIntPtr(schemeHandle),
                GLibNative.DestroyNotifyFreeHandlePtr);

            ConnectWebViewSignal(_webContext, "download-started", new WebKitDownloadStartedCallback(OnDownloadStarted));

            _webView = WebKitNative.webkit_web_view_new_with_context(_webContext);
            if (_webView == IntPtr.Zero)
            {
                throw new InvalidOperationException("webkit_web_view_new_with_context returned NULL.");
            }

            ConfigureWebKitSecurity(_webView);

            var ucm = WebKitNative.webkit_web_view_get_user_content_manager(_webView);
            if (ucm == IntPtr.Zero)
            {
                throw new InvalidOperationException("webkit_web_view_get_user_content_manager returned NULL.");
            }

            _userContentManager = ucm;
            WebKitNative.webkit_user_content_manager_register_script_message_handler(ucm, ScriptMessageHandlerName);

            ConnectWebViewSignal(
                ucm,
                $"script-message-received::{ScriptMessageHandlerName}",
                new WebKitScriptMessageCallback(OnScriptMessageReceived));
            ConnectWebViewSignal(_webView, "decide-policy", new WebKitDecidePolicyCallback(OnDecidePolicy));
            ConnectWebViewSignal(_webView, "permission-request", new WebKitPermissionRequestCallback(OnPermissionRequest));
            ConnectWebViewSignal(_webView, "context-menu", new WebKitContextMenuCallback(OnContextMenu));
            ConnectWebViewSignal(_webView, "create", new WebKitCreateCallback(OnCreateNewWindow));
            ConnectWebViewSignal(_webView, "web-process-terminated", new WebKitWebProcessTerminatedCallback(OnWebProcessTerminated));

            var bg = GetCanvasRgba();
            WebKitNative.webkit_web_view_set_background_color(_webView, ref bg);

            GtkNative.gtk_box_pack_start(_rootContainer, _webView, 1, 1, 0);
            GtkNative.gtk_widget_show_all(_rootContainer);

            _crashReloadAttempts = 0;
            _lifecycle.OnWebViewAttached();
            WebKitNative.webkit_web_view_load_uri(_webView, EmbeddedWebAssets.LinuxEntryUrl);
            _logger.Info($"WebKitGTK initialized ({WebKitNative.LoadedLibraryName}).");
        }
        catch (Exception ex)
        {
            _logger.Error("Failed to initialize WebKitGTK window.", ex);
            DetachWebView();
            ShowFallbackPanel(FallbackKind.InitFailed);
        }
    }

    private void ConnectWebViewSignal(IntPtr instance, string signal, Delegate handler)
    {
        var id = GLibNative.ConnectSignal(instance, signal, handler);
        if (id != 0)
        {
            _webViewSignals.Add((instance, id));
        }
    }

    private static void ConfigureWebKitSecurity(IntPtr webView)
    {
        var settings = WebKitNative.webkit_web_view_get_settings(webView);
        if (settings == IntPtr.Zero)
        {
            return;
        }

        WebKitNative.webkit_settings_set_enable_javascript(settings, 1);
        WebKitNative.webkit_settings_set_enable_developer_extras(settings, 0);
        WebKitNative.webkit_settings_set_javascript_can_open_windows_automatically(settings, 0);
        WebKitNative.webkit_settings_set_allow_modal_dialogs(settings, 0);
        WebKitNative.webkit_settings_set_enable_dns_prefetching(settings, 0);
        WebKitNative.webkit_settings_set_enable_media_stream(settings, 0);
        WebKitNative.webkit_settings_set_enable_page_cache(settings, 0);
        WebKitNative.webkit_settings_set_enable_back_forward_navigation_gestures(settings, 0);
    }

    private void OnUriSchemeRequest(IntPtr request, WebViewSession session)
    {
        if (_disposed || session.Detached)
        {
            FailSchemeRequest(request, 499, "Request cancelled");
            return;
        }

        var uriPtr = WebKitNative.webkit_uri_scheme_request_get_uri(request);
        var rawUri = uriPtr != IntPtr.Zero ? Marshal.PtrToStringUTF8(uriPtr) : null;

        if (!_assets.IsTrustedRequestUri(rawUri, out var parsedUri) || parsedUri is null)
        {
            FailSchemeRequest(request, 403, "Forbidden origin");
            return;
        }

        if (!_assets.TryReadAssetBytes(parsedUri, out var bytes, out var contentType) || bytes is null)
        {
            FailSchemeRequest(request, 404, "Asset not found");
            return;
        }

        var gBytes = GLibNative.CreateOwnedGBytes(bytes);
        var stream = GLibNative.g_memory_input_stream_new_from_bytes(gBytes);
        try
        {
            WebKitNative.webkit_uri_scheme_request_finish(request, stream, bytes.Length, contentType);
        }
        finally
        {
            GLibNative.g_object_unref(stream);
            GLibNative.g_bytes_unref(gBytes);
        }
    }

    private static void FailSchemeRequest(IntPtr request, int code, string message)
    {
        var domain = _assetsErrorQuark;
        if (domain == 0)
        {
            domain = GLibNative.g_quark_from_string("mailchecker-assets-error");
            _assetsErrorQuark = domain;
        }

        var err = GLibNative.g_error_new_literal(domain, code, message);
        try
        {
            WebKitNative.webkit_uri_scheme_request_finish_error(request, err);
        }
        finally
        {
            GLibNative.g_error_free(err);
        }
    }

    private int OnDecidePolicy(IntPtr webView, IntPtr decision, int decisionType, IntPtr userData)
    {
        if (decisionType == WebKitNative.WebKitPolicyDecisionTypeNewWindowAction)
        {
            WebKitNative.webkit_policy_decision_ignore(decision);
            return 1;
        }

        if (decisionType == WebKitNative.WebKitPolicyDecisionTypeNavigationAction)
        {
            var navAction = WebKitNative.webkit_navigation_policy_decision_get_navigation_action(decision);
            var req = navAction != IntPtr.Zero ? WebKitNative.webkit_navigation_action_get_request(navAction) : IntPtr.Zero;
            var uriPtr = req != IntPtr.Zero ? WebKitNative.webkit_uri_request_get_uri(req) : IntPtr.Zero;
            var uri = uriPtr != IntPtr.Zero ? Marshal.PtrToStringUTF8(uriPtr) : null;

            if (_assets.IsAllowedNavigationUri(uri))
            {
                WebKitNative.webkit_policy_decision_use(decision);
            }
            else
            {
                WebKitNative.webkit_policy_decision_ignore(decision);
                _logger.Warn("WebKitGTK: blocked external or disallowed navigation.");
            }

            return 1;
        }

        if (decisionType == WebKitNative.WebKitPolicyDecisionTypeResponse)
        {
            var req = WebKitNative.webkit_response_policy_decision_get_request(decision);
            var uriPtr = req != IntPtr.Zero ? WebKitNative.webkit_uri_request_get_uri(req) : IntPtr.Zero;
            var uri = uriPtr != IntPtr.Zero ? Marshal.PtrToStringUTF8(uriPtr) : null;

            if (_assets.IsTrustedRequestUri(uri, out _))
            {
                WebKitNative.webkit_policy_decision_use(decision);
            }
            else
            {
                WebKitNative.webkit_policy_decision_ignore(decision);
            }

            return 1;
        }

        WebKitNative.webkit_policy_decision_ignore(decision);
        return 1;
    }

    private static int OnPermissionRequest(IntPtr webView, IntPtr permissionRequest, IntPtr userData)
    {
        WebKitNative.webkit_permission_request_deny(permissionRequest);
        return 1;
    }

    private static int OnContextMenu(IntPtr webView, IntPtr contextMenu, IntPtr gdkEvent, IntPtr hitTestResult, IntPtr userData)
    {
        if (hitTestResult == IntPtr.Zero)
        {
            return 1;
        }

        var isEditable = WebKitNative.webkit_hit_test_result_context_is_editable(hitTestResult) != 0;
        // Return TRUE (1) to suppress context menu on non-editable regions; FALSE (0) allows standard text editing menu.
        return isEditable ? 0 : 1;
    }

    private static IntPtr OnCreateNewWindow(IntPtr webView, IntPtr navigationAction, IntPtr userData)
    {
        // Returning NULL prevents popup/new-window creation.
        return IntPtr.Zero;
    }

    private string? ChooseBackupFile(bool export)
    {
        var dialog = GtkNative.gtk_file_chooser_native_new(AppStrings.BackupTitle(export, _language),
            _window, export ? 1 : 0, IntPtr.Zero, IntPtr.Zero);
        if (dialog == IntPtr.Zero) return null;
        try
        {
            if (export)
            {
                GtkNative.gtk_file_chooser_set_current_name(dialog, $"MailChecker-{DateTime.Now:yyyy-MM-dd}.json");
                GtkNative.gtk_file_chooser_set_do_overwrite_confirmation(dialog, 1);
            }
            if (GtkNative.gtk_native_dialog_run(dialog) != -3) return null; // GTK_RESPONSE_ACCEPT
            var path = GtkNative.gtk_file_chooser_get_filename(dialog);
            try { return Marshal.PtrToStringUTF8(path); }
            finally { GLibNative.g_free(path); }
        }
        finally { GLibNative.g_object_unref(dialog); }
    }

    private void OnDownloadStarted(IntPtr webContext, IntPtr download, IntPtr userData)
    {
        if (download != IntPtr.Zero)
        {
            WebKitNative.webkit_download_cancel(download);
            _logger.Warn("WebKitGTK: blocked download request.");
        }
    }

    private void OnWebProcessTerminated(IntPtr webView, int reason, IntPtr userData)
    {
        _logger.Error($"WebKitGTK web process terminated (reason={reason}).");
        _bridge.ResetUiReady();

        var failedSession = _activeSession;
        if (_disposed || _webView != webView || failedSession is null || failedSession.Detached)
        {
            return;
        }

        if (_crashReloadAttempts == 0)
        {
            _crashReloadAttempts++;
            WebKitNative.webkit_web_view_load_uri(_webView, EmbeddedWebAssets.LinuxEntryUrl);
            return;
        }

        GLibNative.PostToMainLoop(() =>
        {
            if (!_disposed && !failedSession.Detached && ReferenceEquals(_activeSession, failedSession))
            {
                DetachWebView();
                ShowFallbackPanel(FallbackKind.ProcessExited);
            }
        });
    }

    private void OnScriptMessageReceived(IntPtr manager, IntPtr jsResult, IntPtr userData)
    {
        if (_disposed || _webView == IntPtr.Zero || jsResult == IntPtr.Zero)
        {
            return;
        }

        var currentUriPtr = WebKitNative.webkit_web_view_get_uri(_webView);
        var currentUri = currentUriPtr != IntPtr.Zero ? Marshal.PtrToStringUTF8(currentUriPtr) : null;
        if (!_assets.IsTrustedIpcUri(currentUri))
        {
            _logger.Warn("IPC: rejected message from untrusted WebKitGTK origin.");
            return;
        }

        var jsValue = WebKitNative.webkit_javascript_result_get_js_value(jsResult);
        if (jsValue == IntPtr.Zero || WebKitNative.jsc_value_is_string(jsValue) == 0)
        {
            return;
        }

        var strPtr = WebKitNative.jsc_value_to_string(jsValue);
        if (strPtr == IntPtr.Zero)
        {
            return;
        }

        string? rawMessage;
        try
        {
            rawMessage = Marshal.PtrToStringUTF8(strPtr);
        }
        finally
        {
            GLibNative.g_free(strPtr);
        }

        if (string.IsNullOrWhiteSpace(rawMessage))
        {
            return;
        }

        _ = DispatchBridgeMessageAsync(rawMessage);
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
        if (_disposed)
        {
            return;
        }

        var targetSession = _activeSession;
        if (targetSession is null || targetSession.Detached)
        {
            return;
        }

        var script = BuildReceiveScript(json);
        GLibNative.PostToMainLoop(() =>
        {
            if (_disposed ||
                _webView == IntPtr.Zero ||
                targetSession.Detached ||
                !ReferenceEquals(_activeSession, targetSession))
            {
                return;
            }

            WebKitNative.webkit_web_view_run_javascript(_webView, script, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        });
    }

    private void HideToTrayIfPossible()
    {
        if (_disposed || _window == IntPtr.Zero)
        {
            return;
        }

        if (_trayAvailable)
        {
            HideWindow();
        }
    }

    private int OnWindowDeleteEvent(IntPtr widget, IntPtr gdkEvent, IntPtr userData)
    {
        if (_allowClose)
        {
            return 0;
        }

        if (_trayAvailable)
        {
            HideWindow();
            return 1;
        }

        // Without a system tray, closing the settings window performs a clean application exit
        // instead of stranding an unreachable background process.
        _onQuitApplication();
        return 1;
    }

    private void ShowFallbackPanel(FallbackKind kind)
    {
        if (_disposed || _rootContainer == IntPtr.Zero)
        {
            return;
        }

        ClearFallbackPanel();
        _activeFallback = kind;

        var (title, description) = kind switch
        {
            FallbackKind.MissingWebDist => (
                AppStrings.FallbackMissingDistTitle(_language),
                AppStrings.LinuxFallbackMissingDistDescription(_language)),
            FallbackKind.WebKitMissing => (
                AppStrings.LinuxFallbackWebKitMissingTitle(_language),
                AppStrings.LinuxFallbackWebKitMissingDescription(_language)),
            FallbackKind.ProcessExited => (
                AppStrings.LinuxFallbackProcessExitedTitle(_language),
                AppStrings.LinuxFallbackProcessExitedDescription(_language)),
            _ => (
                AppStrings.FallbackInitFailedTitle(_language),
                AppStrings.LinuxFallbackInitFailedDescription(_language))
        };

        var outer = GtkNative.gtk_box_new(GtkNative.GtkOrientationVertical, 14);
        GtkNative.gtk_widget_set_margin_top(outer, 48);
        GtkNative.gtk_widget_set_margin_bottom(outer, 48);
        GtkNative.gtk_widget_set_margin_start(outer, 48);
        GtkNative.gtk_widget_set_margin_end(outer, 48);
        GtkNative.gtk_widget_set_halign(outer, GtkNative.GtkAlignCenter);

        var heading = GtkNative.gtk_label_new(title);
        GtkNative.gtk_label_set_xalign(heading, 0f);
        GtkNative.gtk_label_set_line_wrap(heading, 1);
        GtkNative.gtk_label_set_max_width_chars(heading, 64);

        var body = GtkNative.gtk_label_new(description);
        GtkNative.gtk_label_set_xalign(body, 0f);
        GtkNative.gtk_label_set_line_wrap(body, 1);
        GtkNative.gtk_label_set_max_width_chars(body, 68);

        var buttons = GtkNative.gtk_box_new(GtkNative.GtkOrientationHorizontal, 10);
        GtkNative.gtk_widget_set_halign(buttons, GtkNative.GtkAlignStart);

        var retryBtn = GtkNative.gtk_button_new_with_label(AppStrings.FallbackRetryButton(_language));
        var retrySignalId = GLibNative.ConnectSignal(retryBtn, "clicked", new GtkCallback0((_, _) => InitializeContent()));
        if (retrySignalId != 0)
        {
            _fallbackSignals.Add((retryBtn, retrySignalId));
        }

        var quitBtn = GtkNative.gtk_button_new_with_label(AppStrings.LinuxFallbackQuitButton(_language));
        var quitSignalId = GLibNative.ConnectSignal(quitBtn, "clicked", new GtkCallback0((_, _) => _onQuitApplication()));
        if (quitSignalId != 0)
        {
            _fallbackSignals.Add((quitBtn, quitSignalId));
        }

        GtkNative.gtk_box_pack_start(buttons, retryBtn, 0, 0, 0);
        GtkNative.gtk_box_pack_start(buttons, quitBtn, 0, 0, 0);

        GtkNative.gtk_box_pack_start(outer, heading, 0, 0, 0);
        GtkNative.gtk_box_pack_start(outer, body, 0, 0, 0);
        GtkNative.gtk_box_pack_start(outer, buttons, 0, 0, 0);

        _fallbackBox = outer;
        GtkNative.gtk_box_pack_start(_rootContainer, outer, 1, 1, 0);
        GtkNative.gtk_widget_show_all(_rootContainer);
    }

    private void ClearFallbackPanel()
    {
        _activeFallback = FallbackKind.None;

        foreach (var (instance, handlerId) in _fallbackSignals)
        {
            var id = handlerId;
            GLibNative.DisconnectSignal(instance, ref id);
        }
        _fallbackSignals.Clear();

        if (_fallbackBox != IntPtr.Zero)
        {
            var box = _fallbackBox;
            _fallbackBox = IntPtr.Zero;
            if (_rootContainer != IntPtr.Zero)
            {
                GtkNative.gtk_container_remove(_rootContainer, box);
            }
        }
    }

    private void DetachWebView(bool notifyLifecycleDetached = true)
    {
        if (notifyLifecycleDetached)
        {
            _lifecycle.OnWebViewDetached();
        }

        _bridge.ResetUiReady();

        if (_activeSession is not null)
        {
            _activeSession.Detached = true;
            _activeSession = null;
        }

        foreach (var (instance, handlerId) in _webViewSignals)
        {
            var id = handlerId;
            GLibNative.DisconnectSignal(instance, ref id);
        }
        _webViewSignals.Clear();

        if (_userContentManager != IntPtr.Zero)
        {
            WebKitNative.webkit_user_content_manager_unregister_script_message_handler(
                _userContentManager,
                ScriptMessageHandlerName);
            _userContentManager = IntPtr.Zero;
        }

        if (_webView != IntPtr.Zero)
        {
            var view = _webView;
            _webView = IntPtr.Zero;

            WebKitNative.webkit_web_view_stop_loading(view);
            GtkNative.gtk_widget_destroy(view);
        }

        if (_webContext != IntPtr.Zero)
        {
            var ctx = _webContext;
            _webContext = IntPtr.Zero;
            GLibNative.g_object_unref(ctx);
        }
    }

    private static void ApplyNativeGtkTheme(bool lightTheme)
    {
        var gtkSettings = GtkNative.gtk_settings_get_default();
        if (gtkSettings != IntPtr.Zero)
        {
            GLibNative.SetBooleanProperty(gtkSettings, "gtk-application-prefer-dark-theme", !lightTheme);
        }
    }

    private GdkRGBA GetCanvasRgba() => _skin switch
    {
        AppSkin.Dark => new GdkRGBA { Red = 45 / 255.0, Green = 45 / 255.0, Blue = 43 / 255.0, Alpha = 1.0 },
        AppSkin.White => new GdkRGBA { Red = 250 / 255.0, Green = 250 / 255.0, Blue = 250 / 255.0, Alpha = 1.0 },
        _ => new GdkRGBA { Red = 9 / 255.0, Green = 9 / 255.0, Blue = 11 / 255.0, Alpha = 1.0 }
    };

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _allowClose = true;

        _lifecycle.Dispose();
        ClearFallbackPanel();
        DetachWebView(notifyLifecycleDetached: false);
        _bridge.Dispose();

        if (_window != IntPtr.Zero)
        {
            GLibNative.DisconnectSignal(_window, ref _windowDeleteSignalId);
            var win = _window;
            _window = IntPtr.Zero;
            _rootContainer = IntPtr.Zero;
            GtkNative.gtk_widget_destroy(win);
        }
    }
}
