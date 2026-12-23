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

    private readonly IAppLogger _logger;
    private readonly EmbeddedWebAssets _assets;
    private readonly WebViewBridge _bridge;
    private readonly Action _onQuitApplication;
    private readonly List<Delegate> _windowDelegates = new();
    private readonly List<Delegate> _webViewDelegates = new();
    private readonly List<Delegate> _fallbackDelegates = new();

    private IntPtr _window;
    private IntPtr _rootContainer;
    private IntPtr _webContext;
    private IntPtr _webView;
    private IntPtr _fallbackBox;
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
        bool trayAvailable)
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
            onQuitApplication: _onQuitApplication);

        BuildGtkWindow();
        InitializeContent();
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
    }

    public void UpdateTrayAvailability(bool trayAvailable)
    {
        if (_disposed)
        {
            return;
        }

        _trayAvailable = trayAvailable;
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

    public void SyncGlobalNotificationToggles(bool soundEnabled, bool systemNotificationsEnabled)
    {
        if (!_disposed)
        {
            _bridge.SyncGlobalNotificationToggles(soundEnabled, systemNotificationsEnabled);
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

    public void SyncTrayMenuSize(string menuSize)
    {
        if (!_disposed)
        {
            _bridge.SyncTrayMenuSize(menuSize);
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
        _windowDelegates.Add(onDeleteEvent);
        GLibNative.g_signal_connect_data(
            _window,
            "delete-event",
            Marshal.GetFunctionPointerForDelegate(onDeleteEvent),
            IntPtr.Zero,
            IntPtr.Zero,
            0);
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

            var secMgr = WebKitNative.webkit_web_context_get_security_manager(_webContext);
            if (secMgr != IntPtr.Zero)
            {
                WebKitNative.webkit_security_manager_register_uri_scheme_as_secure(secMgr, EmbeddedWebAssets.LinuxScheme);
                WebKitNative.webkit_security_manager_register_uri_scheme_as_cors_enabled(secMgr, EmbeddedWebAssets.LinuxScheme);
            }

            WebKitUriSchemeRequestCallback schemeHandler = OnUriSchemeRequest;
            WebKitDownloadStartedCallback downloadHandler = OnDownloadStarted;
            _webViewDelegates.Add(schemeHandler);
            _webViewDelegates.Add(downloadHandler);

            WebKitNative.webkit_web_context_register_uri_scheme(
                _webContext,
                EmbeddedWebAssets.LinuxScheme,
                Marshal.GetFunctionPointerForDelegate(schemeHandler),
                IntPtr.Zero,
                IntPtr.Zero);

            GLibNative.g_signal_connect_data(
                _webContext,
                "download-started",
                Marshal.GetFunctionPointerForDelegate(downloadHandler),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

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

            WebKitNative.webkit_user_content_manager_register_script_message_handler(ucm, ScriptMessageHandlerName);

            WebKitScriptMessageCallback scriptMsgHandler = OnScriptMessageReceived;
            WebKitDecidePolicyCallback policyHandler = OnDecidePolicy;
            WebKitPermissionRequestCallback permissionHandler = OnPermissionRequest;
            WebKitContextMenuCallback contextMenuHandler = OnContextMenu;
            WebKitCreateCallback createHandler = OnCreateNewWindow;
            WebKitWebProcessTerminatedCallback processTerminatedHandler = OnWebProcessTerminated;

            _webViewDelegates.Add(scriptMsgHandler);
            _webViewDelegates.Add(policyHandler);
            _webViewDelegates.Add(permissionHandler);
            _webViewDelegates.Add(contextMenuHandler);
            _webViewDelegates.Add(createHandler);
            _webViewDelegates.Add(processTerminatedHandler);

            GLibNative.g_signal_connect_data(
                ucm,
                $"script-message-received::{ScriptMessageHandlerName}",
                Marshal.GetFunctionPointerForDelegate(scriptMsgHandler),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            GLibNative.g_signal_connect_data(
                _webView,
                "decide-policy",
                Marshal.GetFunctionPointerForDelegate(policyHandler),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            GLibNative.g_signal_connect_data(
                _webView,
                "permission-request",
                Marshal.GetFunctionPointerForDelegate(permissionHandler),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            GLibNative.g_signal_connect_data(
                _webView,
                "context-menu",
                Marshal.GetFunctionPointerForDelegate(contextMenuHandler),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            GLibNative.g_signal_connect_data(
                _webView,
                "create",
                Marshal.GetFunctionPointerForDelegate(createHandler),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            GLibNative.g_signal_connect_data(
                _webView,
                "web-process-terminated",
                Marshal.GetFunctionPointerForDelegate(processTerminatedHandler),
                IntPtr.Zero,
                IntPtr.Zero,
                0);

            var bg = GetCanvasRgba();
            WebKitNative.webkit_web_view_set_background_color(_webView, ref bg);

            GtkNative.gtk_box_pack_start(_rootContainer, _webView, 1, 1, 0);
            GtkNative.gtk_widget_show_all(_rootContainer);

            _crashReloadAttempts = 0;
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

    private void OnUriSchemeRequest(IntPtr request, IntPtr userData)
    {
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
        var domain = GLibNative.g_quark_from_static_string("mailchecker-assets-error");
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

        if (_disposed || _webView != webView)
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
            if (!_disposed)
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

        var script = BuildReceiveScript(json);
        GLibNative.PostToMainLoop(() =>
        {
            if (_disposed || _webView == IntPtr.Zero)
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
            GtkNative.gtk_widget_hide(_window);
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
            GtkNative.gtk_widget_hide(_window);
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
        GtkCallback0 onRetry = (_, _) => InitializeContent();
        _fallbackDelegates.Add(onRetry);
        GLibNative.g_signal_connect_data(
            retryBtn,
            "clicked",
            Marshal.GetFunctionPointerForDelegate(onRetry),
            IntPtr.Zero,
            IntPtr.Zero,
            0);

        var quitBtn = GtkNative.gtk_button_new_with_label(AppStrings.LinuxFallbackQuitButton(_language));
        GtkCallback0 onQuit = (_, _) => _onQuitApplication();
        _fallbackDelegates.Add(onQuit);
        GLibNative.g_signal_connect_data(
            quitBtn,
            "clicked",
            Marshal.GetFunctionPointerForDelegate(onQuit),
            IntPtr.Zero,
            IntPtr.Zero,
            0);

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
        if (_fallbackBox != IntPtr.Zero)
        {
            if (_rootContainer != IntPtr.Zero)
            {
                GtkNative.gtk_container_remove(_rootContainer, _fallbackBox);
            }

            _fallbackBox = IntPtr.Zero;
        }

        _fallbackDelegates.Clear();
    }

    private void DetachWebView()
    {
        _bridge.ResetUiReady();

        if (_webView != IntPtr.Zero)
        {
            if (_rootContainer != IntPtr.Zero)
            {
                GtkNative.gtk_container_remove(_rootContainer, _webView);
            }

            _webView = IntPtr.Zero;
        }

        if (_webContext != IntPtr.Zero)
        {
            GLibNative.g_object_unref(_webContext);
            _webContext = IntPtr.Zero;
        }

        _webViewDelegates.Clear();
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

        ClearFallbackPanel();
        DetachWebView();
        _bridge.Dispose();

        if (_window != IntPtr.Zero)
        {
            GtkNative.gtk_widget_destroy(_window);
            _window = IntPtr.Zero;
            _rootContainer = IntPtr.Zero;
        }

        _windowDelegates.Clear();
    }
}
