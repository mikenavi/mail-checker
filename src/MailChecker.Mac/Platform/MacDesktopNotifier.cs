using System.Runtime.InteropServices;
using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Mac.Native;

namespace MailChecker.Mac.Platform;

/// <summary>
/// Delivers native macOS UserNotifications (UNUserNotificationCenter) when running inside
/// a bundled .app with a CFBundleIdentifier, reporting clear localized errors if unavailable
/// or denied in macOS System Settings.
/// </summary>
internal sealed class MacDesktopNotifier
{
    private readonly IAppLogger _logger;
    private readonly McMacNotifyResultCallback _notifyResultCallback;
    private readonly IntPtr _notifyResultCallbackPtr;

    public MacDesktopNotifier(IAppLogger logger)
    {
        _logger = logger ?? NullAppLogger.Instance;
        _notifyResultCallback = OnNotificationDeliveryCompleted;
        _notifyResultCallbackPtr = Marshal.GetFunctionPointerForDelegate(_notifyResultCallback);
    }

    public bool IsAvailable => OperatingSystem.IsMacOS() && MacNative.IsLibraryAvailable() &&
                               MacNative.mc_mac_notifications_available() != 0;

    public void RequestAuthorizationIfAvailable()
    {
        if (IsAvailable)
        {
            MacNative.mc_mac_notifications_request_auth();
        }
    }

    public void ShowFireAndForget(string title, string body, string? clickWebmailUrl, string language)
    {
        _ = ShowAsync(title, body, clickWebmailUrl, language).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully && !t.Result.Success && !string.IsNullOrWhiteSpace(t.Result.ErrorMessage))
            {
                _logger.Warn($"macOS notification not delivered: {t.Result.ErrorMessage}");
            }
        }, TaskScheduler.Default);
    }

    public Task<TestNotificationResult> ShowAsync(
        string title,
        string body,
        string? clickWebmailUrl,
        string language)
    {
        if (!IsAvailable)
        {
            return Task.FromResult(new TestNotificationResult(
                false,
                AppStrings.MacNotificationBundleRequired(language)));
        }

        var state = new DeliveryState(language);
        var handle = GCHandle.Alloc(state);
        try
        {
            var id = $"mailchecker-{Guid.NewGuid():N}";
            MacNative.mc_mac_notifications_show(
                id,
                title,
                body,
                string.IsNullOrWhiteSpace(clickWebmailUrl) ? null : clickWebmailUrl,
                _notifyResultCallbackPtr,
                GCHandle.ToIntPtr(handle));
            return state.Tcs.Task;
        }
        catch (Exception ex)
        {
            handle.Free();
            _logger.Warn($"macOS notification call failed: {ex.Message}");
            return Task.FromResult(new TestNotificationResult(
                false,
                AppStrings.TestNotificationUnavailable(language)));
        }
    }

    private sealed class DeliveryState(string language)
    {
        public string Language { get; } = language;
        public TaskCompletionSource<TestNotificationResult> Tcs { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static void OnNotificationDeliveryCompleted(int ok, IntPtr errorUtf8, IntPtr ctx)
    {
        if (ctx == IntPtr.Zero)
        {
            return;
        }

        var handle = GCHandle.FromIntPtr(ctx);
        try
        {
            if (handle.Target is not DeliveryState state)
            {
                return;
            }

            if (ok != 0)
            {
                state.Tcs.TrySetResult(new TestNotificationResult(true));
                return;
            }

            var rawError = errorUtf8 != IntPtr.Zero ? Marshal.PtrToStringUTF8(errorUtf8) : null;
            var localized = rawError switch
            {
                "bundle_required" => AppStrings.MacNotificationBundleRequired(state.Language),
                "permission_denied" => AppStrings.MacNotificationPermissionDenied(state.Language),
                _ => string.IsNullOrWhiteSpace(rawError)
                    ? AppStrings.TestNotificationUnavailable(state.Language)
                    : rawError
            };
            state.Tcs.TrySetResult(new TestNotificationResult(false, localized));
        }
        finally
        {
            handle.Free();
        }
    }
}
