using System.Runtime.InteropServices;

namespace MailChecker.Mac.Native;

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void McMacVoidCallback();

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void McMacIntCallback(int value);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate int McMacBoolCallback();

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void McMacStringCallback(IntPtr valueUtf8);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void McMacScriptMessageCallback(IntPtr sourceUrlUtf8, IntPtr bodyUtf8);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate int McMacUrlPolicyCallback(IntPtr urlUtf8);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void McMacDispatchCallback(IntPtr ctx);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void McMacFileDialogCallback(IntPtr pathUtf8, IntPtr ctx);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void McMacNotifyResultCallback(int ok, IntPtr errorUtf8, IntPtr ctx);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate int McMacSchemeRequestCallback(
    IntPtr urlUtf8,
    out IntPtr outBytes,
    out int outLength,
    out IntPtr outContentTypeUtf8,
    out int outStatusCode);

[StructLayout(LayoutKind.Sequential)]
internal struct McMacAppCallbacks
{
    public IntPtr OnLaunched;
    public IntPtr OnActivate;
    public IntPtr OnQuitRequested;
    public IntPtr OnSettingsShortcut;
    public IntPtr OnStatusClick;
    public IntPtr OnMenuItemClicked;
    public IntPtr OnAppearanceChanged;
    public IntPtr OnWindowShouldClose;
    public IntPtr OnScriptMessage;
    public IntPtr OnSchemeRequest;
    public IntPtr OnNavigationPolicy;
    public IntPtr OnResponsePolicy;
    public IntPtr OnWebProcessTerminated;
    public IntPtr OnFallbackRetry;
    public IntPtr OnFallbackQuit;
    public IntPtr OnNotificationClicked;
}

[StructLayout(LayoutKind.Sequential)]
internal struct McMacMenuItem
{
    public int Id;
    public int ParentId;
    public IntPtr Label;
    public IntPtr Badge;
    public IntPtr IconRgba;
    public int IconSize;
    public double IconPointSize;
    public int IsSeparator;
    public int Enabled;
    public int Checked;
    public int Bold;
    public int IsError;
    public int HasSubmenu;
}

internal static class MacNative
{
    public const string LibraryName = "MailCheckerMacNative";
    public const string DylibFileName = "libMailCheckerMacNative.dylib";

    public const int ErrSecSuccess = 0;
    public const int ErrSecItemNotFound = -25300;
    public const int ErrSecAuthFailed = -25293;
    public const int ErrSecUserCanceled = -128;

    private static readonly McMacDispatchCallback StaticDispatchTrampoline = OnMainDispatchTrampoline;
    private static readonly IntPtr StaticDispatchTrampolinePtr =
        Marshal.GetFunctionPointerForDelegate(StaticDispatchTrampoline);

    private static int _resolverRegistered;
    private static IntPtr _loadedHandle;

    static MacNative()
    {
        EnsureResolverRegistered();
    }

    public static void EnsureResolverRegistered()
    {
        if (Interlocked.Exchange(ref _resolverRegistered, 1) != 0)
        {
            return;
        }

        NativeLibrary.SetDllImportResolver(typeof(MacNative).Assembly, (libraryName, assembly, searchPath) =>
        {
            if (!string.Equals(libraryName, LibraryName, StringComparison.Ordinal))
            {
                return IntPtr.Zero;
            }

            if (_loadedHandle != IntPtr.Zero)
            {
                return _loadedHandle;
            }

            foreach (var candidate in GetCandidateLibraryPaths())
            {
                if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
                {
                    _loadedHandle = handle;
                    return handle;
                }
            }

            if (NativeLibrary.TryLoad(DylibFileName, assembly, searchPath, out var fallbackHandle))
            {
                _loadedHandle = fallbackHandle;
                return fallbackHandle;
            }

            return IntPtr.Zero;
        });
    }

    public static bool IsLibraryAvailable()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return false;
        }

        EnsureResolverRegistered();
        if (_loadedHandle != IntPtr.Zero)
        {
            return true;
        }

        foreach (var candidate in GetCandidateLibraryPaths())
        {
            if (File.Exists(candidate) && NativeLibrary.TryLoad(candidate, out var handle))
            {
                _loadedHandle = handle;
                return true;
            }
        }

        return NativeLibrary.TryLoad(DylibFileName, out _loadedHandle);
    }

    public static IEnumerable<string> GetCandidateLibraryPaths()
    {
        var baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(baseDir))
        {
            yield return Path.Combine(baseDir, DylibFileName);
            yield return Path.GetFullPath(Path.Combine(baseDir, "..", "Frameworks", DylibFileName));
        }

        var processDir = Path.GetDirectoryName(Environment.ProcessPath);
        if (!string.IsNullOrWhiteSpace(processDir) &&
            !string.Equals(processDir, baseDir, StringComparison.Ordinal))
        {
            yield return Path.Combine(processDir, DylibFileName);
            yield return Path.GetFullPath(Path.Combine(processDir, "..", "Frameworks", DylibFileName));
        }
    }

    public static void PostToMainThread(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var handle = GCHandle.Alloc(action);
        try
        {
            mc_mac_dispatch_main(StaticDispatchTrampolinePtr, GCHandle.ToIntPtr(handle));
        }
        catch
        {
            handle.Free();
            throw;
        }
    }

    public static Task RunOnMainThreadAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (OperatingSystem.IsMacOS() && mc_mac_is_main_thread() != 0)
        {
            try
            {
                action();
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }

        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        PostToMainThread(() =>
        {
            try
            {
                action();
                tcs.TrySetResult(null);
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    private static void OnMainDispatchTrampoline(IntPtr ctx)
    {
        if (ctx == IntPtr.Zero)
        {
            return;
        }

        var handle = GCHandle.FromIntPtr(ctx);
        try
        {
            if (handle.Target is Action action)
            {
                action();
            }
        }
        finally
        {
            handle.Free();
        }
    }

    public static string ReadAndFreeUtf8(IntPtr ptr)
    {
        if (ptr == IntPtr.Zero)
        {
            return string.Empty;
        }

        try
        {
            return Marshal.PtrToStringUTF8(ptr) ?? string.Empty;
        }
        finally
        {
            mc_mac_free(ptr);
        }
    }

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr mc_mac_alloc(int size);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_free(IntPtr ptr);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_secure_free(IntPtr ptr, int length);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_is_main_thread();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_dispatch_main(IntPtr callback, IntPtr ctx);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_app_init(
        ref McMacAppCallbacks callbacks,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string appNameUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string cspHeaderUtf8,
        byte[]? appIconRgba,
        int appIconWidth,
        int appIconHeight);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_app_run();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_app_stop();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_update_main_menu_titles(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string appName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string settingsTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string hideTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string quitTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string editTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string undoTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string redoTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string cutTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string copyTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string pasteTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string selectAllTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string windowTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string minimizeTitle,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string closeTitle);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_status_item_create();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_status_item_is_dark_appearance();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_status_item_set_icon(
        byte[] rgba,
        int width,
        int height,
        double pointSize,
        int isTemplate);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_status_item_set_tooltip(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string tooltipUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_status_item_popup_menu(
        McMacMenuItem[] items,
        int count,
        double fontSizePt);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_status_item_destroy();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_window_create(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string titleUtf8,
        int skinCode);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_window_set_title(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string titleUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_window_apply_theme(int skinCode);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_window_show();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_window_hide();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_window_detach_webview();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_window_clear_fallback();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_window_init_webview(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string entryUrlUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_window_reload_url(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string entryUrlUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_window_eval_js(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string scriptUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_window_show_fallback(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string titleUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string bodyUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string retryLabelUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string quitLabelUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_window_destroy();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_choose_backup_file(
        int isExport,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string titleUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string defaultFileNameUtf8,
        IntPtr callback,
        IntPtr ctx);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_keychain_set(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string serviceUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string accountUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string labelUtf8,
        byte[] secretBytes,
        int secretLen);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_keychain_get(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string serviceUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string accountUtf8,
        out IntPtr outBytes,
        out int outLen);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_keychain_has(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string serviceUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string accountUtf8,
        out int outFound);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_keychain_delete(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string serviceUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string accountUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern IntPtr mc_mac_keychain_copy_error_message(int status);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_notifications_available();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_notifications_request_auth();

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void mc_mac_notifications_show(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string idUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string titleUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string bodyUtf8,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? webmailUrlUtf8,
        IntPtr callback,
        IntPtr ctx);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_sound_play(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? customSoundPathUtf8);

    [DllImport(LibraryName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int mc_mac_open_url(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string urlUtf8);
}
