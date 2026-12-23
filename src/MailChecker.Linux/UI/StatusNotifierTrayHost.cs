using MailChecker.Core.Presets;
using System.Runtime.InteropServices;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Security;
using MailChecker.Core.Services;
using MailChecker.Linux.Native;

namespace MailChecker.Linux.UI;

/// <summary>
/// Pure state machine coordinating org.kde.StatusNotifierWatcher registration and availability:
/// waits for bus name ownership resolution before registering (avoiding duplicate tray items)
/// and reports tray availability only after RegisterStatusNotifierItem succeeds and a host is present.
/// </summary>
internal sealed class StatusNotifierRegistrationState
{
    private readonly string _serviceName;
    private readonly string _objectPath;

    private bool _watcherPresent;
    private bool _nameResolved;
    private bool _nameOwned;
    private long _watcherGeneration;
    private bool _registrationSentForGeneration;
    private bool _registeredForGeneration;
    private bool _isAvailable;

    public bool IsAvailable => _isAvailable;
    public long WatcherGeneration => _watcherGeneration;

    public StatusNotifierRegistrationState(string serviceName, string objectPath)
    {
        _serviceName = serviceName;
        _objectPath = objectPath;
    }

    public (string? ServiceArg, long Generation) OnBusNameAcquired()
    {
        _nameOwned = true;
        _nameResolved = true;
        return TryBeginRegistration();
    }

    public (string? ServiceArg, long Generation) OnBusNameLost()
    {
        _nameOwned = false;
        _nameResolved = true;
        return TryBeginRegistration();
    }

    public (string? ServiceArg, long Generation, bool? AvailabilityChanged) OnWatcherAppeared()
    {
        _watcherGeneration++;
        _watcherPresent = true;
        _registrationSentForGeneration = false;
        _registeredForGeneration = false;

        var availabilityChanged = SetAvailability(false);
        var (serviceArg, gen) = TryBeginRegistration();
        return (serviceArg, gen, availabilityChanged);
    }

    public bool? OnWatcherVanished()
    {
        _watcherGeneration++;
        _watcherPresent = false;
        _registrationSentForGeneration = false;
        _registeredForGeneration = false;
        return SetAvailability(false);
    }

    public (bool ShouldQueryHost, bool? AvailabilityChanged) OnRegisterCompleted(long generation, bool succeeded)
    {
        if (!_watcherPresent || generation != _watcherGeneration)
        {
            return (false, null);
        }

        if (!succeeded)
        {
            _registeredForGeneration = false;
            return (false, SetAvailability(false));
        }

        _registeredForGeneration = true;
        return (true, null);
    }

    public bool? OnHostRegisteredPropertyResult(long generation, bool? isHostRegistered)
    {
        if (!_watcherPresent || !_registeredForGeneration || generation != _watcherGeneration)
        {
            return null;
        }

        // If the watcher explicitly reports no StatusNotifierHost is registered, do not claim tray availability.
        // If the Properties.Get call failed on a minimal watcher, trust the successful RegisterStatusNotifierItem reply.
        return SetAvailability(isHostRegistered ?? true);
    }

    public bool? OnHostRegisteredSignal()
    {
        if (!_watcherPresent || !_registeredForGeneration)
        {
            return null;
        }

        return SetAvailability(true);
    }

    public bool ShouldQueryHostOnUnregisteredSignal() =>
        _watcherPresent && _registeredForGeneration;

    private (string? ServiceArg, long Generation) TryBeginRegistration()
    {
        if (!_watcherPresent || !_nameResolved || _registrationSentForGeneration)
        {
            return (null, _watcherGeneration);
        }

        _registrationSentForGeneration = true;
        return (_nameOwned ? _serviceName : _objectPath, _watcherGeneration);
    }

    private bool? SetAvailability(bool next)
    {
        if (_isAvailable == next)
        {
            return null;
        }

        _isAvailable = next;
        return next;
    }
}

/// <summary>
/// Exports org.kde.StatusNotifierItem (/StatusNotifierItem) and com.canonical.dbusmenu (/MenuBar)
/// over GDBus on the user session bus, with dynamic org.kde.StatusNotifierWatcher tracking.
/// </summary>
internal sealed class StatusNotifierTrayHost : IDisposable
{
    private const string WatcherBusName = "org.kde.StatusNotifierWatcher";
    private const string WatcherObjectPath = "/StatusNotifierWatcher";
    private const string WatcherInterface = "org.kde.StatusNotifierWatcher";
    private const string PropertiesInterface = "org.freedesktop.DBus.Properties";

    private const string SniObjectPath = "/StatusNotifierItem";
    private const string SniInterface = "org.kde.StatusNotifierItem";

    private const string MenuObjectPath = "/MenuBar";
    private const string MenuInterface = "com.canonical.dbusmenu";

    private const string SniIntrospectionXml = """
        <node>
          <interface name="org.kde.StatusNotifierItem">
            <property name="Category" type="s" access="read"/>
            <property name="Id" type="s" access="read"/>
            <property name="Title" type="s" access="read"/>
            <property name="Status" type="s" access="read"/>
            <property name="WindowId" type="u" access="read"/>
            <property name="IconName" type="s" access="read"/>
            <property name="IconPixmap" type="a(iiay)" access="read"/>
            <property name="OverlayIconName" type="s" access="read"/>
            <property name="OverlayIconPixmap" type="a(iiay)" access="read"/>
            <property name="AttentionIconName" type="s" access="read"/>
            <property name="AttentionIconPixmap" type="a(iiay)" access="read"/>
            <property name="AttentionMovieName" type="s" access="read"/>
            <property name="ToolTip" type="(sa(iiay)ss)" access="read"/>
            <property name="ItemIsMenu" type="b" access="read"/>
            <property name="Menu" type="o" access="read"/>
            <method name="ContextMenu">
              <arg name="x" type="i" direction="in"/>
              <arg name="y" type="i" direction="in"/>
            </method>
            <method name="Activate">
              <arg name="x" type="i" direction="in"/>
              <arg name="y" type="i" direction="in"/>
            </method>
            <method name="SecondaryActivate">
              <arg name="x" type="i" direction="in"/>
              <arg name="y" type="i" direction="in"/>
            </method>
            <method name="Scroll">
              <arg name="delta" type="i" direction="in"/>
              <arg name="orientation" type="s" direction="in"/>
            </method>
            <signal name="NewTitle"/>
            <signal name="NewIcon"/>
            <signal name="NewAttentionIcon"/>
            <signal name="NewOverlayIcon"/>
            <signal name="NewToolTip"/>
            <signal name="NewStatus">
              <arg name="status" type="s"/>
            </signal>
          </interface>
        </node>
        """;

    private const string DbusMenuIntrospectionXml = """
        <node>
          <interface name="com.canonical.dbusmenu">
            <property name="Version" type="u" access="read"/>
            <property name="TextDirection" type="s" access="read"/>
            <property name="Status" type="s" access="read"/>
            <property name="IconThemePath" type="as" access="read"/>
            <method name="GetLayout">
              <arg name="parentId" type="i" direction="in"/>
              <arg name="recursionDepth" type="i" direction="in"/>
              <arg name="propertyNames" type="as" direction="in"/>
              <arg name="revision" type="u" direction="out"/>
              <arg name="layout" type="(ia{sv}av)" direction="out"/>
            </method>
            <method name="GetGroupProperties">
              <arg name="ids" type="ai" direction="in"/>
              <arg name="propertyNames" type="as" direction="in"/>
              <arg name="properties" type="a(ia{sv})" direction="out"/>
            </method>
            <method name="GetProperty">
              <arg name="id" type="i" direction="in"/>
              <arg name="name" type="s" direction="in"/>
              <arg name="value" type="v" direction="out"/>
            </method>
            <method name="Event">
              <arg name="id" type="i" direction="in"/>
              <arg name="eventId" type="s" direction="in"/>
              <arg name="data" type="v" direction="in"/>
              <arg name="timestamp" type="u" direction="in"/>
            </method>
            <method name="EventGroup">
              <arg name="events" type="a(isvu)" direction="in"/>
              <arg name="idErrors" type="ai" direction="out"/>
            </method>
            <method name="AboutToShow">
              <arg name="id" type="i" direction="in"/>
              <arg name="needUpdate" type="b" direction="out"/>
            </method>
            <method name="AboutToShowGroup">
              <arg name="ids" type="ai" direction="in"/>
              <arg name="updatesNeeded" type="ai" direction="out"/>
              <arg name="idErrors" type="ai" direction="out"/>
            </method>
            <signal name="ItemsPropertiesUpdated">
              <arg name="updatedProps" type="a(ia{sv})"/>
              <arg name="removedProps" type="a(ias)"/>
            </signal>
            <signal name="LayoutUpdated">
              <arg name="revision" type="u"/>
              <arg name="parent" type="i"/>
            </signal>
            <signal name="ItemActivationRequested">
              <arg name="id" type="i"/>
              <arg name="timestamp" type="u"/>
            </signal>
          </interface>
        </node>
        """;

    private readonly IntPtr _busConnection;
    private readonly string _serviceName;
    private readonly StatusNotifierRegistrationState _registrationState;
    private readonly bool _embedMailboxesAtTop;
    private readonly Action<int, int> _onActivate;
    private readonly Action<int, int> _onSecondaryActivate;
    private readonly Action<int, int> _onContextMenu;
    private readonly Action<TrayMenuNode> _onMenuAction;
    private readonly Action<bool> _onWatcherAvailabilityChanged;
    private readonly IAppLogger _logger;

    private readonly GDBusInterfaceMethodCallFunc _sniMethodCall;
    private readonly GDBusInterfaceGetPropertyFunc _sniGetProperty;
    private readonly GDBusInterfaceMethodCallFunc _menuMethodCall;
    private readonly GDBusInterfaceGetPropertyFunc _menuGetProperty;
    private readonly GBusNameAppearedCallback _watcherAppeared;
    private readonly GBusNameVanishedCallback _watcherVanished;
    private readonly GBusNameAcquiredCallback _nameAcquired;
    private readonly GBusNameLostCallback _nameLost;
    private readonly GAsyncReadyCallback _registerReplyCallback;
    private readonly IntPtr _registerReplyCallbackPtr;
    private readonly GAsyncReadyCallback _hostQueryReplyCallback;
    private readonly IntPtr _hostQueryReplyCallbackPtr;
    private readonly GDBusSignalCallback _hostRegisteredCallback;
    private readonly GDBusSignalCallback _hostUnregisteredCallback;

    private IntPtr _sniNodeInfo;
    private IntPtr _menuNodeInfo;
    private uint _sniRegistrationId;
    private uint _menuRegistrationId;
    private uint _nameOwnerId;
    private uint _watcherId;
    private uint _hostRegisteredSubId;
    private uint _hostUnregisteredSubId;

    private AppSettings _settings;
    private AggregatedMailState _state;
    private string _title = "Mail Checker";
    private string _tooltipTitle = "Mail Checker";
    private string _tooltipBody = string.Empty;
    private byte[] _iconArgb24 = Array.Empty<byte>();
    private byte[] _iconArgb32 = Array.Empty<byte>();
    private TrayMenuNode _menuRoot = new(0, string.Empty, Children: Array.Empty<TrayMenuNode>());
    private Dictionary<int, TrayMenuNode> _menuIndex = new();
    private uint _menuRevision = 1;
    private bool _disposed;

    public bool IsWatcherAvailable => _registrationState.IsAvailable;

    public StatusNotifierTrayHost(
        IntPtr sessionBusConnection,
        AppSettings initialSettings,
        AggregatedMailState initialState,
        Action<int, int> onActivate,
        Action<int, int> onSecondaryActivate,
        Action<int, int> onContextMenu,
        Action<TrayMenuNode> onMenuAction,
        Action<bool> onWatcherAvailabilityChanged,
        IAppLogger logger)
    {
        _busConnection = sessionBusConnection;
        _serviceName = $"org.kde.StatusNotifierItem-{Environment.ProcessId}-1";
        _registrationState = new StatusNotifierRegistrationState(_serviceName, SniObjectPath);
        _embedMailboxesAtTop = TrayMenuModelBuilder.ShouldEmbedMailboxesAtTopOfDbusMenu(
            Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP"));
        _settings = initialSettings.Clone();
        _state = initialState;
        _onActivate = onActivate;
        _onSecondaryActivate = onSecondaryActivate;
        _onContextMenu = onContextMenu;
        _onMenuAction = onMenuAction;
        _onWatcherAvailabilityChanged = onWatcherAvailabilityChanged;
        _logger = logger;

        _sniMethodCall = OnSniMethodCall;
        _sniGetProperty = OnSniGetProperty;
        _menuMethodCall = OnMenuMethodCall;
        _menuGetProperty = OnMenuGetProperty;
        _watcherAppeared = OnWatcherAppeared;
        _watcherVanished = OnWatcherVanished;
        _nameAcquired = OnBusNameAcquired;
        _nameLost = OnBusNameLost;
        _registerReplyCallback = OnRegisterWatcherReply;
        _registerReplyCallbackPtr = Marshal.GetFunctionPointerForDelegate(_registerReplyCallback);
        _hostQueryReplyCallback = OnQueryHostRegisteredReply;
        _hostQueryReplyCallbackPtr = Marshal.GetFunctionPointerForDelegate(_hostQueryReplyCallback);
        _hostRegisteredCallback = OnHostRegisteredSignal;
        _hostUnregisteredCallback = OnHostUnregisteredSignal;

        RebuildCachedState();
    }

    public bool Start()
    {
        if (_disposed || _busConnection == IntPtr.Zero)
        {
            return false;
        }

        _sniNodeInfo = GLibNative.g_dbus_node_info_new_for_xml(SniIntrospectionXml, out var sniXmlErr);
        if (_sniNodeInfo == IntPtr.Zero)
        {
            _logger.Warn($"Failed to parse SNI XML: {GLibNative.ConsumeGError(ref sniXmlErr)}");
            return false;
        }

        _menuNodeInfo = GLibNative.g_dbus_node_info_new_for_xml(DbusMenuIntrospectionXml, out var menuXmlErr);
        if (_menuNodeInfo == IntPtr.Zero)
        {
            _logger.Warn($"Failed to parse DBusMenu XML: {GLibNative.ConsumeGError(ref menuXmlErr)}");
            return false;
        }

        var sniIface = GLibNative.g_dbus_node_info_lookup_interface(_sniNodeInfo, SniInterface);
        var menuIface = GLibNative.g_dbus_node_info_lookup_interface(_menuNodeInfo, MenuInterface);
        if (sniIface == IntPtr.Zero || menuIface == IntPtr.Zero)
        {
            _logger.Warn("Failed to resolve SNI or DBusMenu interface definitions.");
            return false;
        }

        var sniVtable = new GDBusInterfaceVTable
        {
            MethodCall = Marshal.GetFunctionPointerForDelegate(_sniMethodCall),
            GetProperty = Marshal.GetFunctionPointerForDelegate(_sniGetProperty),
            SetProperty = IntPtr.Zero
        };

        _sniRegistrationId = GLibNative.g_dbus_connection_register_object(
            _busConnection,
            SniObjectPath,
            sniIface,
            ref sniVtable,
            IntPtr.Zero,
            IntPtr.Zero,
            out var sniRegErr);

        if (_sniRegistrationId == 0)
        {
            _logger.Warn($"Failed to register /StatusNotifierItem: {GLibNative.ConsumeGError(ref sniRegErr)}");
            return false;
        }

        var menuVtable = new GDBusInterfaceVTable
        {
            MethodCall = Marshal.GetFunctionPointerForDelegate(_menuMethodCall),
            GetProperty = Marshal.GetFunctionPointerForDelegate(_menuGetProperty),
            SetProperty = IntPtr.Zero
        };

        _menuRegistrationId = GLibNative.g_dbus_connection_register_object(
            _busConnection,
            MenuObjectPath,
            menuIface,
            ref menuVtable,
            IntPtr.Zero,
            IntPtr.Zero,
            out var menuRegErr);

        if (_menuRegistrationId == 0)
        {
            _logger.Warn($"Failed to register /MenuBar: {GLibNative.ConsumeGError(ref menuRegErr)}");
            return false;
        }

        _hostRegisteredSubId = GLibNative.g_dbus_connection_signal_subscribe(
            _busConnection,
            WatcherBusName,
            WatcherInterface,
            "StatusNotifierHostRegistered",
            WatcherObjectPath,
            null,
            0,
            Marshal.GetFunctionPointerForDelegate(_hostRegisteredCallback),
            IntPtr.Zero,
            IntPtr.Zero);

        _hostUnregisteredSubId = GLibNative.g_dbus_connection_signal_subscribe(
            _busConnection,
            WatcherBusName,
            WatcherInterface,
            "StatusNotifierHostUnregistered",
            WatcherObjectPath,
            null,
            0,
            Marshal.GetFunctionPointerForDelegate(_hostUnregisteredCallback),
            IntPtr.Zero,
            IntPtr.Zero);

        _nameOwnerId = GLibNative.g_bus_own_name_on_connection(
            _busConnection,
            _serviceName,
            0,
            Marshal.GetFunctionPointerForDelegate(_nameAcquired),
            Marshal.GetFunctionPointerForDelegate(_nameLost),
            IntPtr.Zero,
            IntPtr.Zero);

        _watcherId = GLibNative.g_bus_watch_name_on_connection(
            _busConnection,
            WatcherBusName,
            0,
            Marshal.GetFunctionPointerForDelegate(_watcherAppeared),
            Marshal.GetFunctionPointerForDelegate(_watcherVanished),
            IntPtr.Zero,
            IntPtr.Zero);

        return true;
    }

    public void Update(AppSettings settings, AggregatedMailState state)
    {
        if (_disposed)
        {
            return;
        }

        _settings = settings.Clone();
        _state = state;
        RebuildCachedState();
        _menuRevision++;

        if (_busConnection == IntPtr.Zero || _sniRegistrationId == 0)
        {
            return;
        }

        EmitSignal(SniObjectPath, SniInterface, "NewTitle", IntPtr.Zero);
        EmitSignal(SniObjectPath, SniInterface, "NewIcon", IntPtr.Zero);
        EmitSignal(SniObjectPath, SniInterface, "NewToolTip", IntPtr.Zero);

        if (_menuRegistrationId != 0)
        {
            var layoutUpdatedParams = GLibNative.BuildTupleVariant(
                GLibNative.g_variant_new_uint32(_menuRevision),
                GLibNative.g_variant_new_int32(TrayMenuModelBuilder.RootMenuId));
            EmitSignal(MenuObjectPath, MenuInterface, "LayoutUpdated", layoutUpdatedParams);
        }
    }

    private void RebuildCachedState()
    {
        var lang = AppLanguages.Normalize(_settings.Language);
        _title = AppStrings.AppName(lang);

        var tooltip = UnreadNotificationEngine.FormatTrayTooltip(_state, lang);
        var newlineIdx = tooltip.IndexOf('\n');
        if (newlineIdx >= 0)
        {
            _tooltipTitle = tooltip[..newlineIdx].Trim();
            _tooltipBody = tooltip[(newlineIdx + 1)..].Trim();
        }
        else
        {
            _tooltipTitle = tooltip.Trim();
            _tooltipBody = string.Empty;
        }

        var rgba24 = LinuxIconRenderer.RenderTrayIconRgba(_state.TotalUnread, _state.ErrorCount > 0, _state.IsAnyChecking, 24);
        var rgba32 = LinuxIconRenderer.RenderTrayIconRgba(_state.TotalUnread, _state.ErrorCount > 0, _state.IsAnyChecking, 32);
        _iconArgb24 = LinuxIconRenderer.RgbaToArgbNetworkOrder(rgba24);
        _iconArgb32 = LinuxIconRenderer.RgbaToArgbNetworkOrder(rgba32);

        _menuRoot = TrayMenuModelBuilder.BuildDbusMenuRoot(_settings, _state, _embedMailboxesAtTop);
        _menuIndex = TrayMenuModelBuilder.IndexNodes(_menuRoot);
    }

    private bool RefreshIfPauseExpired()
    {
        if (!_settings.NotificationsPausedUntilUtc.HasValue ||
            NotificationPauseSchedule.IsActive(_settings.NotificationsPausedUntilUtc, DateTimeOffset.UtcNow))
        {
            return false;
        }

        _settings.NotificationsPausedUntilUtc = null;
        _state = _state with { NotificationsPausedUntilUtc = null };
        RebuildCachedState();
        _menuRevision++;
        return true;
    }

    private sealed record AsyncWatcherCallState(StatusNotifierTrayHost Host, long Generation);

    private void OnBusNameAcquired(IntPtr connection, IntPtr name, IntPtr userData)
    {
        if (_disposed)
        {
            return;
        }

        var (serviceArg, generation) = _registrationState.OnBusNameAcquired();
        if (serviceArg is not null)
        {
            RegisterWithWatcher(serviceArg, generation);
        }
    }

    private void OnBusNameLost(IntPtr connection, IntPtr name, IntPtr userData)
    {
        if (_disposed)
        {
            return;
        }

        var (serviceArg, generation) = _registrationState.OnBusNameLost();
        if (serviceArg is not null)
        {
            RegisterWithWatcher(serviceArg, generation);
        }
    }

    private void OnWatcherAppeared(IntPtr connection, IntPtr name, IntPtr nameOwner, IntPtr userData)
    {
        if (_disposed)
        {
            return;
        }

        var (serviceArg, generation, availabilityChanged) = _registrationState.OnWatcherAppeared();
        if (availabilityChanged.HasValue)
        {
            _onWatcherAvailabilityChanged(availabilityChanged.Value);
        }

        if (serviceArg is not null)
        {
            RegisterWithWatcher(serviceArg, generation);
        }
    }

    private void OnWatcherVanished(IntPtr connection, IntPtr name, IntPtr userData)
    {
        if (_disposed)
        {
            return;
        }

        var availabilityChanged = _registrationState.OnWatcherVanished();
        if (availabilityChanged.HasValue)
        {
            _onWatcherAvailabilityChanged(availabilityChanged.Value);
        }
    }

    private void RegisterWithWatcher(string serviceArg, long generation)
    {
        if (_disposed || _busConnection == IntPtr.Zero)
        {
            return;
        }

        var parameters = GLibNative.BuildTupleVariant(GLibNative.g_variant_new_string(serviceArg));
        var stateHandle = GCHandle.Alloc(new AsyncWatcherCallState(this, generation));

        GLibNative.g_dbus_connection_call(
            _busConnection,
            WatcherBusName,
            WatcherObjectPath,
            WatcherInterface,
            "RegisterStatusNotifierItem",
            parameters,
            IntPtr.Zero,
            0,
            5000,
            IntPtr.Zero,
            _registerReplyCallbackPtr,
            GCHandle.ToIntPtr(stateHandle));
    }

    private void OnRegisterWatcherReply(IntPtr sourceObject, IntPtr asyncResult, IntPtr userData)
    {
        AsyncWatcherCallState? state = null;
        if (userData != IntPtr.Zero)
        {
            var handle = GCHandle.FromIntPtr(userData);
            try
            {
                state = handle.Target as AsyncWatcherCallState;
            }
            finally
            {
                handle.Free();
            }
        }

        if (_disposed || _busConnection == IntPtr.Zero || state is null)
        {
            return;
        }

        var res = GLibNative.g_dbus_connection_call_finish(_busConnection, asyncResult, out var errPtr);
        var succeeded = errPtr == IntPtr.Zero;
        if (errPtr != IntPtr.Zero)
        {
            var err = GLibNative.ConsumeGError(ref errPtr);
            _logger.Warn($"StatusNotifierWatcher registration failed: {err}");
        }

        if (res != IntPtr.Zero)
        {
            GLibNative.g_variant_unref(res);
        }

        var (shouldQueryHost, availabilityChanged) = _registrationState.OnRegisterCompleted(state.Generation, succeeded);
        if (availabilityChanged.HasValue)
        {
            _onWatcherAvailabilityChanged(availabilityChanged.Value);
        }

        if (shouldQueryHost)
        {
            QueryHostRegistered(state.Generation);
        }
    }

    private void QueryHostRegistered(long generation)
    {
        if (_disposed || _busConnection == IntPtr.Zero)
        {
            return;
        }

        var parameters = GLibNative.BuildTupleVariant(
            GLibNative.g_variant_new_string(WatcherInterface),
            GLibNative.g_variant_new_string("IsStatusNotifierHostRegistered"));
        var stateHandle = GCHandle.Alloc(new AsyncWatcherCallState(this, generation));

        GLibNative.g_dbus_connection_call(
            _busConnection,
            WatcherBusName,
            WatcherObjectPath,
            PropertiesInterface,
            "Get",
            parameters,
            IntPtr.Zero,
            0,
            5000,
            IntPtr.Zero,
            _hostQueryReplyCallbackPtr,
            GCHandle.ToIntPtr(stateHandle));
    }

    private void OnQueryHostRegisteredReply(IntPtr sourceObject, IntPtr asyncResult, IntPtr userData)
    {
        AsyncWatcherCallState? state = null;
        if (userData != IntPtr.Zero)
        {
            var handle = GCHandle.FromIntPtr(userData);
            try
            {
                state = handle.Target as AsyncWatcherCallState;
            }
            finally
            {
                handle.Free();
            }
        }

        if (_disposed || _busConnection == IntPtr.Zero || state is null)
        {
            return;
        }

        var res = GLibNative.g_dbus_connection_call_finish(_busConnection, asyncResult, out var errPtr);
        bool? hostRegistered = null;
        if (errPtr != IntPtr.Zero)
        {
            _ = GLibNative.ConsumeGError(ref errPtr);
        }
        else if (res != IntPtr.Zero)
        {
            try
            {
                if (GLibNative.g_variant_n_children(res) >= 1)
                {
                    var boxed = GLibNative.g_variant_get_child_value(res, 0);
                    try
                    {
                        var inner = GLibNative.g_variant_get_variant(boxed);
                        if (inner != IntPtr.Zero)
                        {
                            try
                            {
                                if (GLibNative.g_variant_classify(inner) == 'b')
                                {
                                    hostRegistered = GLibNative.g_variant_get_boolean(inner) != 0;
                                }
                            }
                            finally
                            {
                                GLibNative.g_variant_unref(inner);
                            }
                        }
                    }
                    finally
                    {
                        GLibNative.g_variant_unref(boxed);
                    }
                }
            }
            finally
            {
                GLibNative.g_variant_unref(res);
            }
        }

        var availabilityChanged = _registrationState.OnHostRegisteredPropertyResult(state.Generation, hostRegistered);
        if (availabilityChanged.HasValue)
        {
            _onWatcherAvailabilityChanged(availabilityChanged.Value);
        }
    }

    private void OnHostRegisteredSignal(
        IntPtr connection,
        IntPtr senderName,
        IntPtr objectPath,
        IntPtr interfaceName,
        IntPtr signalName,
        IntPtr parameters,
        IntPtr userData)
    {
        if (_disposed)
        {
            return;
        }

        var availabilityChanged = _registrationState.OnHostRegisteredSignal();
        if (availabilityChanged.HasValue)
        {
            _onWatcherAvailabilityChanged(availabilityChanged.Value);
        }
    }

    private void OnHostUnregisteredSignal(
        IntPtr connection,
        IntPtr senderName,
        IntPtr objectPath,
        IntPtr interfaceName,
        IntPtr signalName,
        IntPtr parameters,
        IntPtr userData)
    {
        if (_disposed)
        {
            return;
        }

        if (_registrationState.ShouldQueryHostOnUnregisteredSignal())
        {
            QueryHostRegistered(_registrationState.WatcherGeneration);
        }
    }

    private void OnSniMethodCall(
        IntPtr connection,
        IntPtr sender,
        IntPtr objectPath,
        IntPtr interfaceName,
        IntPtr methodNamePtr,
        IntPtr parameters,
        IntPtr invocation,
        IntPtr userData)
    {
        var methodName = Marshal.PtrToStringUTF8(methodNamePtr) ?? string.Empty;
        try
        {
            switch (methodName)
            {
                case "Activate":
                    ReadXY(parameters, out var ax, out var ay);
                    GLibNative.g_dbus_method_invocation_return_value(invocation, IntPtr.Zero);
                    _onActivate(ax, ay);
                    break;

                case "SecondaryActivate":
                    ReadXY(parameters, out var sx, out var sy);
                    GLibNative.g_dbus_method_invocation_return_value(invocation, IntPtr.Zero);
                    _onSecondaryActivate(sx, sy);
                    break;

                case "ContextMenu":
                    ReadXY(parameters, out var cx, out var cy);
                    GLibNative.g_dbus_method_invocation_return_value(invocation, IntPtr.Zero);
                    _onContextMenu(cx, cy);
                    break;

                case "Scroll":
                    GLibNative.g_dbus_method_invocation_return_value(invocation, IntPtr.Zero);
                    break;

                default:
                    GLibNative.g_dbus_method_invocation_return_dbus_error(
                        invocation,
                        "org.freedesktop.DBus.Error.UnknownMethod",
                        $"Unknown method {methodName}");
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"SNI method '{methodName}' error: {ex.Message}");
            GLibNative.g_dbus_method_invocation_return_dbus_error(
                invocation,
                "org.freedesktop.DBus.Error.Failed",
                "Internal error");
        }
    }

    private IntPtr OnSniGetProperty(
        IntPtr connection,
        IntPtr sender,
        IntPtr objectPath,
        IntPtr interfaceName,
        IntPtr propertyNamePtr,
        out IntPtr error,
        IntPtr userData)
    {
        error = IntPtr.Zero;
        var propertyName = Marshal.PtrToStringUTF8(propertyNamePtr) ?? string.Empty;

        IntPtr value = propertyName switch
        {
            "Category" => GLibNative.g_variant_new_string("Communications"),
            "Id" => GLibNative.g_variant_new_string("mailchecker"),
            "Title" => GLibNative.g_variant_new_string(_title),
            "Status" => GLibNative.g_variant_new_string("Active"),
            "WindowId" => GLibNative.g_variant_new_uint32(0),
            "IconName" => GLibNative.g_variant_new_string(string.Empty),
            "IconPixmap" => BuildIconPixmapArray(),
            "OverlayIconName" => GLibNative.g_variant_new_string(string.Empty),
            "OverlayIconPixmap" => GLibNative.BuildArrayVariant("a(iiay)", Array.Empty<IntPtr>()),
            "AttentionIconName" => GLibNative.g_variant_new_string(string.Empty),
            "AttentionIconPixmap" => GLibNative.BuildArrayVariant("a(iiay)", Array.Empty<IntPtr>()),
            "AttentionMovieName" => GLibNative.g_variant_new_string(string.Empty),
            "ToolTip" => GLibNative.BuildTupleVariant(
                GLibNative.g_variant_new_string(string.Empty),
                GLibNative.BuildArrayVariant("a(iiay)", Array.Empty<IntPtr>()),
                GLibNative.g_variant_new_string(_tooltipTitle),
                GLibNative.g_variant_new_string(_tooltipBody)),
            "ItemIsMenu" => GLibNative.g_variant_new_boolean(0),
            "Menu" => GLibNative.g_variant_new_object_path(MenuObjectPath),
            _ => IntPtr.Zero
        };

        // GDBusInterfaceGetPropertyFunc must return a full (non-floating) reference.
        return value != IntPtr.Zero ? GLibNative.g_variant_ref_sink(value) : IntPtr.Zero;
    }

    private IntPtr BuildIconPixmapArray()
    {
        var entry24 = GLibNative.BuildTupleVariant(
            GLibNative.g_variant_new_int32(24),
            GLibNative.g_variant_new_int32(24),
            GLibNative.BuildByteArrayVariant(_iconArgb24));

        var entry32 = GLibNative.BuildTupleVariant(
            GLibNative.g_variant_new_int32(32),
            GLibNative.g_variant_new_int32(32),
            GLibNative.BuildByteArrayVariant(_iconArgb32));

        return GLibNative.BuildArrayVariant("a(iiay)", [entry24, entry32]);
    }

    private void OnMenuMethodCall(
        IntPtr connection,
        IntPtr sender,
        IntPtr objectPath,
        IntPtr interfaceName,
        IntPtr methodNamePtr,
        IntPtr parameters,
        IntPtr invocation,
        IntPtr userData)
    {
        var methodName = Marshal.PtrToStringUTF8(methodNamePtr) ?? string.Empty;
        try
        {
            switch (methodName)
            {
                case "GetLayout":
                    HandleGetLayout(parameters, invocation);
                    break;

                case "GetGroupProperties":
                    HandleGetGroupProperties(parameters, invocation);
                    break;

                case "GetProperty":
                    HandleGetProperty(parameters, invocation);
                    break;

                case "Event":
                    HandleEvent(parameters, invocation);
                    break;

                case "EventGroup":
                    HandleEventGroup(parameters, invocation);
                    break;

                case "AboutToShow":
                    var needUpdate = RefreshIfPauseExpired();
                    GLibNative.g_dbus_method_invocation_return_value(
                        invocation,
                        GLibNative.BuildTupleVariant(GLibNative.g_variant_new_boolean(needUpdate ? 1 : 0)));
                    break;

                case "AboutToShowGroup":
                    GLibNative.g_dbus_method_invocation_return_value(
                        invocation,
                        GLibNative.BuildTupleVariant(
                            GLibNative.BuildArrayVariant("ai", Array.Empty<IntPtr>()),
                            GLibNative.BuildArrayVariant("ai", Array.Empty<IntPtr>())));
                    break;

                default:
                    GLibNative.g_dbus_method_invocation_return_dbus_error(
                        invocation,
                        "org.freedesktop.DBus.Error.UnknownMethod",
                        $"Unknown method {methodName}");
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"DBusMenu method '{methodName}' error: {ex.Message}");
            GLibNative.g_dbus_method_invocation_return_dbus_error(
                invocation,
                "org.freedesktop.DBus.Error.Failed",
                "Internal error");
        }
    }

    private IntPtr OnMenuGetProperty(
        IntPtr connection,
        IntPtr sender,
        IntPtr objectPath,
        IntPtr interfaceName,
        IntPtr propertyNamePtr,
        out IntPtr error,
        IntPtr userData)
    {
        error = IntPtr.Zero;
        var propertyName = Marshal.PtrToStringUTF8(propertyNamePtr) ?? string.Empty;

        IntPtr value = propertyName switch
        {
            "Version" => GLibNative.g_variant_new_uint32(3),
            "TextDirection" => GLibNative.g_variant_new_string("ltr"),
            "Status" => GLibNative.g_variant_new_string("normal"),
            "IconThemePath" => GLibNative.BuildArrayVariant("as", Array.Empty<IntPtr>()),
            _ => IntPtr.Zero
        };

        return value != IntPtr.Zero ? GLibNative.g_variant_ref_sink(value) : IntPtr.Zero;
    }

    private void HandleGetLayout(IntPtr parameters, IntPtr invocation)
    {
        var parentId = 0;
        var recursionDepth = -1;
        if (parameters != IntPtr.Zero && GLibNative.g_variant_n_children(parameters) >= 2)
        {
            var parentChild = GLibNative.g_variant_get_child_value(parameters, 0);
            var depthChild = GLibNative.g_variant_get_child_value(parameters, 1);
            try
            {
                parentId = GLibNative.g_variant_get_int32(parentChild);
                recursionDepth = GLibNative.g_variant_get_int32(depthChild);
            }
            finally
            {
                GLibNative.g_variant_unref(parentChild);
                GLibNative.g_variant_unref(depthChild);
            }
        }

        var targetNode = _menuIndex.TryGetValue(parentId, out var found) ? found : _menuRoot;
        var layoutVariant = BuildMenuNodeVariant(targetNode, recursionDepth);

        var reply = GLibNative.BuildTupleVariant(
            GLibNative.g_variant_new_uint32(_menuRevision),
            layoutVariant);
        GLibNative.g_dbus_method_invocation_return_value(invocation, reply);
    }

    private void HandleGetGroupProperties(IntPtr parameters, IntPtr invocation)
    {
        var results = new List<IntPtr>();
        if (parameters != IntPtr.Zero && GLibNative.g_variant_n_children(parameters) >= 1)
        {
            var idsArray = GLibNative.g_variant_get_child_value(parameters, 0);
            try
            {
                var count = GLibNative.g_variant_n_children(idsArray);
                for (nuint i = 0; i < count; i++)
                {
                    var idChild = GLibNative.g_variant_get_child_value(idsArray, i);
                    try
                    {
                        var id = GLibNative.g_variant_get_int32(idChild);
                        if (_menuIndex.TryGetValue(id, out var node))
                        {
                            results.Add(GLibNative.BuildTupleVariant(
                                GLibNative.g_variant_new_int32(id),
                                BuildNodePropertiesDict(node)));
                        }
                    }
                    finally
                    {
                        GLibNative.g_variant_unref(idChild);
                    }
                }
            }
            finally
            {
                GLibNative.g_variant_unref(idsArray);
            }
        }

        var reply = GLibNative.BuildTupleVariant(GLibNative.BuildArrayVariant("a(ia{sv})", results));
        GLibNative.g_dbus_method_invocation_return_value(invocation, reply);
    }

    private void HandleGetProperty(IntPtr parameters, IntPtr invocation)
    {
        var id = 0;
        var propName = string.Empty;
        if (parameters != IntPtr.Zero && GLibNative.g_variant_n_children(parameters) >= 2)
        {
            var idChild = GLibNative.g_variant_get_child_value(parameters, 0);
            var nameChild = GLibNative.g_variant_get_child_value(parameters, 1);
            try
            {
                id = GLibNative.g_variant_get_int32(idChild);
                propName = GLibNative.ReadVariantString(nameChild);
            }
            finally
            {
                GLibNative.g_variant_unref(idChild);
                GLibNative.g_variant_unref(nameChild);
            }
        }

        if (_menuIndex.TryGetValue(id, out var node))
        {
            var propValue = ResolveSingleNodeProperty(node, propName);
            if (propValue != IntPtr.Zero)
            {
                var reply = GLibNative.BuildTupleVariant(GLibNative.g_variant_new_variant(propValue));
                GLibNative.g_dbus_method_invocation_return_value(invocation, reply);
                return;
            }
        }

        var fallback = GLibNative.BuildTupleVariant(GLibNative.g_variant_new_variant(GLibNative.g_variant_new_string(string.Empty)));
        GLibNative.g_dbus_method_invocation_return_value(invocation, fallback);
    }

    private void HandleEvent(IntPtr parameters, IntPtr invocation)
    {
        var clickedId = -1;
        var isClick = false;
        if (parameters != IntPtr.Zero && GLibNative.g_variant_n_children(parameters) >= 2)
        {
            var idChild = GLibNative.g_variant_get_child_value(parameters, 0);
            var eventIdChild = GLibNative.g_variant_get_child_value(parameters, 1);
            try
            {
                clickedId = GLibNative.g_variant_get_int32(idChild);
                var eventId = GLibNative.ReadVariantString(eventIdChild);
                isClick = string.Equals(eventId, "clicked", StringComparison.Ordinal);
            }
            finally
            {
                GLibNative.g_variant_unref(idChild);
                GLibNative.g_variant_unref(eventIdChild);
            }
        }

        GLibNative.g_dbus_method_invocation_return_value(invocation, IntPtr.Zero);

        if (isClick && _menuIndex.TryGetValue(clickedId, out var node) && node.Enabled)
        {
            _onMenuAction(node);
        }
    }

    private void HandleEventGroup(IntPtr parameters, IntPtr invocation)
    {
        var toInvoke = new List<TrayMenuNode>();
        if (parameters != IntPtr.Zero && GLibNative.g_variant_n_children(parameters) >= 1)
        {
            var eventsArray = GLibNative.g_variant_get_child_value(parameters, 0);
            try
            {
                var count = GLibNative.g_variant_n_children(eventsArray);
                for (nuint i = 0; i < count; i++)
                {
                    var item = GLibNative.g_variant_get_child_value(eventsArray, i);
                    try
                    {
                        if (GLibNative.g_variant_n_children(item) >= 2)
                        {
                            var idChild = GLibNative.g_variant_get_child_value(item, 0);
                            var eventIdChild = GLibNative.g_variant_get_child_value(item, 1);
                            try
                            {
                                var id = GLibNative.g_variant_get_int32(idChild);
                                var eventId = GLibNative.ReadVariantString(eventIdChild);
                                if (string.Equals(eventId, "clicked", StringComparison.Ordinal) &&
                                    _menuIndex.TryGetValue(id, out var node) && node.Enabled)
                                {
                                    toInvoke.Add(node);
                                }
                            }
                            finally
                            {
                                GLibNative.g_variant_unref(idChild);
                                GLibNative.g_variant_unref(eventIdChild);
                            }
                        }
                    }
                    finally
                    {
                        GLibNative.g_variant_unref(item);
                    }
                }
            }
            finally
            {
                GLibNative.g_variant_unref(eventsArray);
            }
        }

        GLibNative.g_dbus_method_invocation_return_value(
            invocation,
            GLibNative.BuildTupleVariant(GLibNative.BuildArrayVariant("ai", Array.Empty<IntPtr>())));

        foreach (var node in toInvoke)
        {
            _onMenuAction(node);
        }
    }

    private static IntPtr BuildMenuNodeVariant(TrayMenuNode node, int recursionDepth)
    {
        var props = BuildNodePropertiesDict(node);
        var childVariants = new List<IntPtr>();

        if (node.Children is { Count: > 0 } && recursionDepth != 0)
        {
            var nextDepth = recursionDepth > 0 ? recursionDepth - 1 : -1;
            foreach (var child in node.Children)
            {
                childVariants.Add(GLibNative.g_variant_new_variant(BuildMenuNodeVariant(child, nextDepth)));
            }
        }

        return GLibNative.BuildTupleVariant(
            GLibNative.g_variant_new_int32(node.Id),
            props,
            GLibNative.BuildArrayVariant("av", childVariants));
    }

    private static IntPtr BuildNodePropertiesDict(TrayMenuNode node)
    {
        if (node.Id == TrayMenuModelBuilder.RootMenuId)
        {
            return GLibNative.BuildStringVariantDict(
            [
                ("children-display", GLibNative.g_variant_new_string("submenu"))
            ]);
        }

        if (node.IsSeparator)
        {
            return GLibNative.BuildStringVariantDict(
            [
                ("type", GLibNative.g_variant_new_string("separator")),
                ("visible", GLibNative.g_variant_new_boolean(1))
            ]);
        }

        var entries = new List<(string Key, IntPtr Value)>
        {
            ("label", GLibNative.g_variant_new_string(EscapeDbusMenuLabel(node.Label))),
            ("enabled", GLibNative.g_variant_new_boolean(node.Enabled ? 1 : 0)),
            ("visible", GLibNative.g_variant_new_boolean(1))
        };

        if (node.Children is { Count: > 0 })
        {
            entries.Add(("children-display", GLibNative.g_variant_new_string("submenu")));
        }

        if (node.ToggleType != TrayMenuToggleType.None)
        {
            var toggleType = node.ToggleType == TrayMenuToggleType.Radio ? "radio" : "checkmark";
            entries.Add(("toggle-type", GLibNative.g_variant_new_string(toggleType)));
            entries.Add(("toggle-state", GLibNative.g_variant_new_int32(node.IsChecked ? 1 : 0)));
        }

        if (node.ActionKind == TrayMenuActionKind.OpenMailbox)
        {
            var logoRgba = ProviderMenuIcon.ReadRgba(node.PresetId, node.IsMailboxEnabled, 16);
            var png = LinuxIconRenderer.EncodePng(logoRgba, 16, 16);
            entries.Add(("icon-data", GLibNative.BuildByteArrayVariant(png)));
        }

        return GLibNative.BuildStringVariantDict(entries);
    }

    private static IntPtr ResolveSingleNodeProperty(TrayMenuNode node, string propertyName) => propertyName switch
    {
        "label" => GLibNative.g_variant_new_string(EscapeDbusMenuLabel(node.Label)),
        "type" => GLibNative.g_variant_new_string(node.IsSeparator ? "separator" : "standard"),
        "enabled" => GLibNative.g_variant_new_boolean(node.Enabled ? 1 : 0),
        "visible" => GLibNative.g_variant_new_boolean(1),
        "children-display" => node.Children is { Count: > 0 } ? GLibNative.g_variant_new_string("submenu") : IntPtr.Zero,
        "toggle-type" => node.ToggleType switch
        {
            TrayMenuToggleType.Radio => GLibNative.g_variant_new_string("radio"),
            TrayMenuToggleType.Checkmark => GLibNative.g_variant_new_string("checkmark"),
            _ => IntPtr.Zero
        },
        "toggle-state" => node.ToggleType != TrayMenuToggleType.None
            ? GLibNative.g_variant_new_int32(node.IsChecked ? 1 : 0)
            : IntPtr.Zero,
        _ => IntPtr.Zero
    };

    private static string EscapeDbusMenuLabel(string label) =>
        (label ?? string.Empty).Replace("_", "__", StringComparison.Ordinal);

    private static void ReadXY(IntPtr parameters, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (parameters == IntPtr.Zero || GLibNative.g_variant_n_children(parameters) < 2)
        {
            return;
        }

        var xChild = GLibNative.g_variant_get_child_value(parameters, 0);
        var yChild = GLibNative.g_variant_get_child_value(parameters, 1);
        try
        {
            x = GLibNative.g_variant_get_int32(xChild);
            y = GLibNative.g_variant_get_int32(yChild);
        }
        finally
        {
            GLibNative.g_variant_unref(xChild);
            GLibNative.g_variant_unref(yChild);
        }
    }

    private void EmitSignal(string objectPath, string iface, string signalName, IntPtr parameters)
    {
        if (_disposed || _busConnection == IntPtr.Zero)
        {
            return;
        }

        _ = GLibNative.g_dbus_connection_emit_signal(
            _busConnection,
            null,
            objectPath,
            iface,
            signalName,
            parameters,
            out var errPtr);

        if (errPtr != IntPtr.Zero)
        {
            _ = GLibNative.ConsumeGError(ref errPtr);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_watcherId != 0)
        {
            GLibNative.g_bus_unwatch_name(_watcherId);
            _watcherId = 0;
        }

        if (_nameOwnerId != 0)
        {
            GLibNative.g_bus_unown_name(_nameOwnerId);
            _nameOwnerId = 0;
        }

        if (_busConnection != IntPtr.Zero)
        {
            if (_hostRegisteredSubId != 0)
            {
                GLibNative.g_dbus_connection_signal_unsubscribe(_busConnection, _hostRegisteredSubId);
                _hostRegisteredSubId = 0;
            }

            if (_hostUnregisteredSubId != 0)
            {
                GLibNative.g_dbus_connection_signal_unsubscribe(_busConnection, _hostUnregisteredSubId);
                _hostUnregisteredSubId = 0;
            }

            if (_sniRegistrationId != 0)
            {
                GLibNative.g_dbus_connection_unregister_object(_busConnection, _sniRegistrationId);
                _sniRegistrationId = 0;
            }

            if (_menuRegistrationId != 0)
            {
                GLibNative.g_dbus_connection_unregister_object(_busConnection, _menuRegistrationId);
                _menuRegistrationId = 0;
            }
        }

        if (_sniNodeInfo != IntPtr.Zero)
        {
            GLibNative.g_dbus_node_info_unref(_sniNodeInfo);
            _sniNodeInfo = IntPtr.Zero;
        }

        if (_menuNodeInfo != IntPtr.Zero)
        {
            GLibNative.g_dbus_node_info_unref(_menuNodeInfo);
            _menuNodeInfo = IntPtr.Zero;
        }
    }
}
