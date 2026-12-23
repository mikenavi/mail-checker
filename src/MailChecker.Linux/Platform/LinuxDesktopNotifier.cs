using System.Runtime.InteropServices;
using MailChecker.Core.Localization;
using MailChecker.Core.Security;
using MailChecker.Linux.Native;
using MailChecker.Linux.UI;

namespace MailChecker.Linux.Platform;

/// <summary>
/// Sends desktop notifications via org.freedesktop.Notifications over GDBus
/// and routes click actions ("default") to open the corresponding mailbox webmail URL.
/// </summary>
internal sealed class LinuxDesktopNotifier : IDisposable
{
    private const string BusName = "org.freedesktop.Notifications";
    private const string ObjectPath = "/org/freedesktop/Notifications";
    private const string InterfaceName = "org.freedesktop.Notifications";
    private const int MaxTrackedNotifications = 64;

    private readonly IntPtr _busConnection;
    private readonly Action<string?> _onNotificationActivated;
    private readonly IAppLogger _logger;
    private readonly byte[] _appIconRgba;
    private readonly Dictionary<uint, string?> _notificationUrls = new();
    private readonly Queue<uint> _notificationOrder = new();

    private readonly GDBusSignalCallback _actionInvokedCallback;
    private readonly GDBusSignalCallback _notificationClosedCallback;
    private readonly GAsyncReadyCallback _notifyReplyCallback;
    private readonly IntPtr _notifyReplyCallbackPtr;
    private uint _actionSubId;
    private uint _closedSubId;
    private bool _disposed;

    public LinuxDesktopNotifier(
        IntPtr sessionBusConnection,
        Action<string?> onNotificationActivated,
        IAppLogger logger)
    {
        _busConnection = sessionBusConnection;
        _onNotificationActivated = onNotificationActivated ?? throw new ArgumentNullException(nameof(onNotificationActivated));
        _logger = logger ?? NullAppLogger.Instance;
        _appIconRgba = LinuxIconRenderer.RenderAppIconRgba(48);

        _actionInvokedCallback = OnActionInvoked;
        _notificationClosedCallback = OnNotificationClosed;
        _notifyReplyCallback = OnNotifyReply;
        _notifyReplyCallbackPtr = Marshal.GetFunctionPointerForDelegate(_notifyReplyCallback);

        if (_busConnection != IntPtr.Zero)
        {
            _actionSubId = GLibNative.g_dbus_connection_signal_subscribe(
                _busConnection,
                BusName,
                InterfaceName,
                "ActionInvoked",
                ObjectPath,
                null,
                0,
                Marshal.GetFunctionPointerForDelegate(_actionInvokedCallback),
                IntPtr.Zero,
                IntPtr.Zero);

            _closedSubId = GLibNative.g_dbus_connection_signal_subscribe(
                _busConnection,
                BusName,
                InterfaceName,
                "NotificationClosed",
                ObjectPath,
                null,
                0,
                Marshal.GetFunctionPointerForDelegate(_notificationClosedCallback),
                IntPtr.Zero,
                IntPtr.Zero);
        }
    }

    public void Show(
        string title,
        string body,
        string? clickWebmailUrl,
        string language,
        bool isWarning = false,
        int timeoutMs = 5000)
    {
        if (_disposed || _busConnection == IntPtr.Zero)
        {
            return;
        }

        try
        {
            var actions = string.IsNullOrWhiteSpace(clickWebmailUrl)
                ? GLibNative.BuildArrayVariant("as", Array.Empty<IntPtr>())
                : GLibNative.BuildArrayVariant("as",
                [
                    GLibNative.g_variant_new_string("default"),
                    GLibNative.g_variant_new_string(AppStrings.NotificationOpenAction(language))
                ]);

            var imageData = GLibNative.BuildTupleVariant(
                GLibNative.g_variant_new_int32(48),
                GLibNative.g_variant_new_int32(48),
                GLibNative.g_variant_new_int32(48 * 4),
                GLibNative.g_variant_new_boolean(1),
                GLibNative.g_variant_new_int32(8),
                GLibNative.g_variant_new_int32(4),
                GLibNative.BuildByteArrayVariant(_appIconRgba));

            var hints = GLibNative.BuildStringVariantDict(
            [
                ("category", GLibNative.g_variant_new_string(isWarning ? "email.warning" : "email.arrived")),
                ("desktop-entry", GLibNative.g_variant_new_string("mailchecker")),
                ("urgency", GLibNative.g_variant_new_byte(1)),
                ("image-data", imageData)
            ]);

            var parameters = GLibNative.BuildTupleVariant(
                GLibNative.g_variant_new_string(AppStrings.AppName(language)),
                GLibNative.g_variant_new_uint32(0),
                GLibNative.g_variant_new_string(isWarning ? "dialog-warning" : "mail-unread"),
                GLibNative.g_variant_new_string(title),
                GLibNative.g_variant_new_string(body),
                actions,
                hints,
                GLibNative.g_variant_new_int32(timeoutMs));

            var stateHandle = GCHandle.Alloc(clickWebmailUrl ?? string.Empty);

            GLibNative.g_dbus_connection_call(
                _busConnection,
                BusName,
                ObjectPath,
                InterfaceName,
                "Notify",
                parameters,
                IntPtr.Zero,
                0,
                5000,
                IntPtr.Zero,
                _notifyReplyCallbackPtr,
                GCHandle.ToIntPtr(stateHandle));
        }
        catch (Exception ex)
        {
            _logger.Warn($"Desktop notification failed: {ex.Message}");
        }
    }

    private void OnNotifyReply(IntPtr sourceObject, IntPtr asyncResult, IntPtr userData)
    {
        string? clickUrl = null;
        if (userData != IntPtr.Zero)
        {
            var handle = GCHandle.FromIntPtr(userData);
            try
            {
                var raw = handle.Target as string;
                clickUrl = string.IsNullOrWhiteSpace(raw) ? null : raw;
            }
            finally
            {
                handle.Free();
            }
        }

        if (_disposed || _busConnection == IntPtr.Zero)
        {
            return;
        }

        var result = GLibNative.g_dbus_connection_call_finish(_busConnection, asyncResult, out var errorPtr);
        if (errorPtr != IntPtr.Zero)
        {
            var msg = GLibNative.ConsumeGError(ref errorPtr);
            _logger.Warn($"org.freedesktop.Notifications.Notify error: {msg}");
            return;
        }

        if (result == IntPtr.Zero)
        {
            return;
        }

        try
        {
            if (GLibNative.g_variant_n_children(result) >= 1)
            {
                var idVariant = GLibNative.g_variant_get_child_value(result, 0);
                try
                {
                    var notificationId = GLibNative.g_variant_get_uint32(idVariant);
                    if (notificationId != 0 && clickUrl is not null)
                    {
                        TrackNotification(notificationId, clickUrl);
                    }
                }
                finally
                {
                    GLibNative.g_variant_unref(idVariant);
                }
            }
        }
        finally
        {
            GLibNative.g_variant_unref(result);
        }
    }

    private void TrackNotification(uint id, string? url)
    {
        _notificationUrls[id] = url;
        _notificationOrder.Enqueue(id);

        while (_notificationOrder.Count > MaxTrackedNotifications)
        {
            var oldest = _notificationOrder.Dequeue();
            _notificationUrls.Remove(oldest);
        }
    }

    private void OnActionInvoked(
        IntPtr connection,
        IntPtr senderName,
        IntPtr objectPath,
        IntPtr interfaceName,
        IntPtr signalName,
        IntPtr parameters,
        IntPtr userData)
    {
        if (_disposed || parameters == IntPtr.Zero || GLibNative.g_variant_n_children(parameters) < 2)
        {
            return;
        }

        var idChild = GLibNative.g_variant_get_child_value(parameters, 0);
        var keyChild = GLibNative.g_variant_get_child_value(parameters, 1);
        try
        {
            var id = GLibNative.g_variant_get_uint32(idChild);
            var actionKey = GLibNative.ReadVariantString(keyChild);

            if (string.Equals(actionKey, "default", StringComparison.Ordinal) &&
                _notificationUrls.Remove(id, out var url))
            {
                _onNotificationActivated(url);
            }
        }
        finally
        {
            GLibNative.g_variant_unref(idChild);
            GLibNative.g_variant_unref(keyChild);
        }
    }

    private void OnNotificationClosed(
        IntPtr connection,
        IntPtr senderName,
        IntPtr objectPath,
        IntPtr interfaceName,
        IntPtr signalName,
        IntPtr parameters,
        IntPtr userData)
    {
        if (_disposed || parameters == IntPtr.Zero || GLibNative.g_variant_n_children(parameters) < 1)
        {
            return;
        }

        var idChild = GLibNative.g_variant_get_child_value(parameters, 0);
        try
        {
            var id = GLibNative.g_variant_get_uint32(idChild);
            _notificationUrls.Remove(id);
        }
        finally
        {
            GLibNative.g_variant_unref(idChild);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_busConnection != IntPtr.Zero)
        {
            if (_actionSubId != 0)
            {
                GLibNative.g_dbus_connection_signal_unsubscribe(_busConnection, _actionSubId);
                _actionSubId = 0;
            }

            if (_closedSubId != 0)
            {
                GLibNative.g_dbus_connection_signal_unsubscribe(_busConnection, _closedSubId);
                _closedSubId = 0;
            }
        }

        _notificationUrls.Clear();
        _notificationOrder.Clear();
    }
}
