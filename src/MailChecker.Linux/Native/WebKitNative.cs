using System.Reflection;
using System.Runtime.InteropServices;

namespace MailChecker.Linux.Native;

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void WebKitUriSchemeRequestCallback(IntPtr request, IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void WebKitScriptMessageCallback(IntPtr manager, IntPtr jsResult, IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate int WebKitDecidePolicyCallback(
    IntPtr webView,
    IntPtr decision,
    int decisionType,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate int WebKitPermissionRequestCallback(
    IntPtr webView,
    IntPtr permissionRequest,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate int WebKitContextMenuCallback(
    IntPtr webView,
    IntPtr contextMenu,
    IntPtr gdkEvent,
    IntPtr hitTestResult,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void WebKitDownloadStartedCallback(
    IntPtr webContext,
    IntPtr download,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate IntPtr WebKitCreateCallback(
    IntPtr webView,
    IntPtr navigationAction,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void WebKitWebProcessTerminatedCallback(
    IntPtr webView,
    int reason,
    IntPtr userData);

/// <summary>
/// Dynamic WebKit2GTK + JavaScriptCoreGLib P/Invoke bindings supporting both
/// libwebkit2gtk-4.1.so.0 (preferred) and libwebkit2gtk-4.0.so.37 (fallback).
/// </summary>
internal static class WebKitNative
{
    public const string LogicalWebKit = "mailchecker_webkit2gtk";
    public const string LogicalJavaScriptCore = "mailchecker_javascriptcoregtk";

    public const int WebKitPolicyDecisionTypeNavigationAction = 0;
    public const int WebKitPolicyDecisionTypeNewWindowAction = 1;
    public const int WebKitPolicyDecisionTypeResponse = 2;

    private static readonly object Sync = new();
    private static bool _resolverRegistered;
    private static IntPtr _webKitHandle;
    private static IntPtr _jscHandle;
    private static string? _loadedWebKitName;

    public static string? LoadedLibraryName => _loadedWebKitName;

    public static bool EnsureLoaded()
    {
        lock (Sync)
        {
            if (_webKitHandle != IntPtr.Zero && _jscHandle != IntPtr.Zero)
            {
                return true;
            }

            RegisterResolverUnsafe();

            if (TryLoadPair("libwebkit2gtk-4.1.so.0", "libjavascriptcoregtk-4.1.so.0"))
            {
                return true;
            }

            if (TryLoadPair("libwebkit2gtk-4.0.so.37", "libjavascriptcoregtk-4.0.so.18"))
            {
                return true;
            }

            return false;
        }
    }

    private static void RegisterResolverUnsafe()
    {
        if (_resolverRegistered)
        {
            return;
        }

        _resolverRegistered = true;
        NativeLibrary.SetDllImportResolver(typeof(WebKitNative).Assembly, ResolveLibrary);
    }

    private static bool TryLoadPair(string webKitSoname, string jscSoname)
    {
        if (!NativeLibrary.TryLoad(webKitSoname, out var wk))
        {
            return false;
        }

        if (!NativeLibrary.TryLoad(jscSoname, out var jsc))
        {
            NativeLibrary.Free(wk);
            return false;
        }

        _webKitHandle = wk;
        _jscHandle = jsc;
        _loadedWebKitName = webKitSoname;
        return true;
    }

    private static IntPtr ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (string.Equals(libraryName, LogicalWebKit, StringComparison.Ordinal))
        {
            return _webKitHandle;
        }

        if (string.Equals(libraryName, LogicalJavaScriptCore, StringComparison.Ordinal))
        {
            return _jscHandle;
        }

        return IntPtr.Zero;
    }

    // WebContext & security manager
    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_context_new_ephemeral();

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_context_get_security_manager(IntPtr context);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_security_manager_register_uri_scheme_as_secure(
        IntPtr securityManager,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string scheme);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_security_manager_register_uri_scheme_as_cors_enabled(
        IntPtr securityManager,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string scheme);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_web_context_register_uri_scheme(
        IntPtr context,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string scheme,
        IntPtr callback,
        IntPtr userData,
        IntPtr destroyNotify);

    // WebView creation & navigation
    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_view_new_with_context(IntPtr context);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_view_get_user_content_manager(IntPtr webView);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_view_get_settings(IntPtr webView);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_web_view_set_background_color(IntPtr webView, ref GdkRGBA rgba);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_web_view_load_uri(
        IntPtr webView,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string uri);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_web_view_stop_loading(IntPtr webView);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_web_view_get_uri(IntPtr webView);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_web_view_run_javascript(
        IntPtr webView,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string script,
        IntPtr cancellable,
        IntPtr callback,
        IntPtr userData);

    // UserContentManager & JavaScriptCore
    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern int webkit_user_content_manager_register_script_message_handler(
        IntPtr manager,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_user_content_manager_unregister_script_message_handler(
        IntPtr manager,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_javascript_result_get_js_value(IntPtr jsResult);

    [DllImport(LogicalJavaScriptCore, CallingConvention = CallingConvention.Cdecl)]
    public static extern int jsc_value_is_string(IntPtr value);

    [DllImport(LogicalJavaScriptCore, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr jsc_value_to_string(IntPtr value);

    // URI scheme request handling
    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_uri_scheme_request_get_uri(IntPtr request);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_uri_scheme_request_finish(
        IntPtr request,
        IntPtr stream,
        long streamLength,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? contentType);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_uri_scheme_request_finish_error(IntPtr request, IntPtr error);

    // Policy, permissions, downloads, context menu
    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_navigation_policy_decision_get_navigation_action(IntPtr decision);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_navigation_action_get_request(IntPtr navigationAction);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_response_policy_decision_get_request(IntPtr decision);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr webkit_uri_request_get_uri(IntPtr request);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_policy_decision_ignore(IntPtr decision);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_policy_decision_use(IntPtr decision);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_permission_request_deny(IntPtr request);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_download_cancel(IntPtr download);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern int webkit_hit_test_result_context_is_editable(IntPtr hitTestResult);

    // Settings hardening (all non-variadic, ABI-stable in WebKit2GTK 4.0 and 4.1)
    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_settings_set_enable_javascript(IntPtr settings, int enabled);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_settings_set_enable_developer_extras(IntPtr settings, int enabled);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_settings_set_javascript_can_open_windows_automatically(IntPtr settings, int enabled);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_settings_set_allow_modal_dialogs(IntPtr settings, int allowed);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_settings_set_enable_dns_prefetching(IntPtr settings, int enabled);


    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_settings_set_enable_media_stream(IntPtr settings, int enabled);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_settings_set_enable_page_cache(IntPtr settings, int enabled);

    [DllImport(LogicalWebKit, CallingConvention = CallingConvention.Cdecl)]
    public static extern void webkit_settings_set_enable_back_forward_navigation_gestures(IntPtr settings, int enabled);
}
