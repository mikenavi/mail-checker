using System.Runtime.InteropServices;

namespace MailChecker.Linux.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct GError
{
    public uint Domain;
    public int Code;
    public IntPtr Message;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GValue
{
    public nuint GType;
    public ulong Data0;
    public ulong Data1;
}

[StructLayout(LayoutKind.Sequential)]
internal struct GDBusInterfaceVTable
{
    public IntPtr MethodCall;
    public IntPtr GetProperty;
    public IntPtr SetProperty;
    public IntPtr Reserved0;
    public IntPtr Reserved1;
    public IntPtr Reserved2;
    public IntPtr Reserved3;
    public IntPtr Reserved4;
    public IntPtr Reserved5;
    public IntPtr Reserved6;
    public IntPtr Reserved7;
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate int GSourceFunc(IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GDestroyNotify(IntPtr data);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GClosureNotify(IntPtr data, IntPtr closure);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GAsyncReadyCallback(IntPtr sourceObject, IntPtr asyncResult, IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GBusNameAppearedCallback(
    IntPtr connection,
    IntPtr name,
    IntPtr nameOwner,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GBusNameVanishedCallback(
    IntPtr connection,
    IntPtr name,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GBusNameAcquiredCallback(
    IntPtr connection,
    IntPtr name,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GBusNameLostCallback(
    IntPtr connection,
    IntPtr name,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GDBusInterfaceMethodCallFunc(
    IntPtr connection,
    IntPtr sender,
    IntPtr objectPath,
    IntPtr interfaceName,
    IntPtr methodName,
    IntPtr parameters,
    IntPtr invocation,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate IntPtr GDBusInterfaceGetPropertyFunc(
    IntPtr connection,
    IntPtr sender,
    IntPtr objectPath,
    IntPtr interfaceName,
    IntPtr propertyName,
    out IntPtr error,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GDBusSignalCallback(
    IntPtr connection,
    IntPtr senderName,
    IntPtr objectPath,
    IntPtr interfaceName,
    IntPtr signalName,
    IntPtr parameters,
    IntPtr userData);

/// <summary>
/// Minimal, ABI-stable non-variadic P/Invoke bindings for GLib, GObject, and GIO/GDBus.
/// </summary>
internal static class GLibNative
{
    public const string LibGLib = "libglib-2.0.so.0";
    public const string LibGObject = "libgobject-2.0.so.0";
    public const string LibGio = "libgio-2.0.so.0";

    public const int GBusTypeSession = 2;
    public const nuint GTypeBoolean = 20;
    public const int GSourceRemove = 0;
    public const int GSourceContinue = 1;

    private static readonly GSourceFunc IdleCallback = OnIdleInvoke;
    private static readonly IntPtr IdleCallbackPtr = Marshal.GetFunctionPointerForDelegate(IdleCallback);
    private static readonly GSourceFunc TimeoutCallback = OnTimeoutInvoke;
    private static readonly IntPtr TimeoutCallbackPtr = Marshal.GetFunctionPointerForDelegate(TimeoutCallback);
    private static readonly GDestroyNotify DestroyNotifyCallback = OnFreeGCHandle;
    public static readonly IntPtr DestroyNotifyFreeHandlePtr = Marshal.GetFunctionPointerForDelegate(DestroyNotifyCallback);
    private static readonly GClosureNotify ClosureNotifyCallback = OnClosureNotifyFreeGCHandle;
    public static readonly IntPtr ClosureNotifyFreeHandlePtr = Marshal.GetFunctionPointerForDelegate(ClosureNotifyCallback);

    // GLib memory & error helpers
    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_malloc(nuint nBytes);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_free(IntPtr mem);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_strdup([MarshalAs(UnmanagedType.LPUTF8Str)] string str);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_error_free(IntPtr error);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_quark_from_string([MarshalAs(UnmanagedType.LPUTF8Str)] string str);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_error_new_literal(
        uint domain,
        int code,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string message);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_bytes_new(IntPtr data, nuint size);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_bytes_unref(IntPtr bytes);

    // GLib main loop scheduling
    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_idle_add(IntPtr function, IntPtr data);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_timeout_add(uint intervalMs, IntPtr function, IntPtr data);

    // GLib hash table (used for libsecret non-variadic APIs)
    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_hash_table_new_full(
        IntPtr hashFunc,
        IntPtr keyEqualFunc,
        IntPtr keyDestroyFunc,
        IntPtr valueDestroyFunc);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int g_hash_table_insert(IntPtr hashTable, IntPtr key, IntPtr value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_hash_table_unref(IntPtr hashTable);

    // GVariant construction & reading (all non-variadic)
    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_type_new([MarshalAs(UnmanagedType.LPUTF8Str)] string typeString);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_variant_type_free(IntPtr type);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_builder_new(IntPtr type);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_variant_builder_add_value(IntPtr builder, IntPtr value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_builder_end(IntPtr builder);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_variant_builder_unref(IntPtr builder);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_new_string([MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_new_object_path([MarshalAs(UnmanagedType.LPUTF8Str)] string objectPath);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_new_boolean(int value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_new_int32(int value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_new_uint32(uint value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_new_byte(byte value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_new_variant(IntPtr value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_new_fixed_array(
        IntPtr elementType,
        IntPtr elements,
        nuint nElements,
        nuint elementSize);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_new_tuple(IntPtr[] children, nuint nChildren);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_new_dict_entry(IntPtr key, IntPtr value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern nuint g_variant_n_children(IntPtr value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_get_child_value(IntPtr value, nuint index);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_get_string(IntPtr value, out nuint length);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int g_variant_get_int32(IntPtr value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_variant_get_uint32(IntPtr value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern int g_variant_get_boolean(IntPtr value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_get_variant(IntPtr value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_variant_classify(IntPtr value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_variant_ref_sink(IntPtr value);

    [DllImport(LibGLib, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_variant_unref(IntPtr value);

    // GObject
    [DllImport(LibGObject, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_object_unref(IntPtr obj);

    [DllImport(LibGObject, CallingConvention = CallingConvention.Cdecl)]
    public static extern nuint g_signal_connect_data(
        IntPtr instance,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string detailedSignal,
        IntPtr cHandler,
        IntPtr data,
        IntPtr destroyData,
        int connectFlags);

    [DllImport(LibGObject, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_signal_handler_disconnect(IntPtr instance, nuint handlerId);

    [DllImport(LibGObject, CallingConvention = CallingConvention.Cdecl)]
    public static extern int g_type_check_instance_is_a(IntPtr instance, nuint ifaceType);

    [DllImport(LibGObject, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_value_init(ref GValue value, nuint gType);

    [DllImport(LibGObject, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_value_set_boolean(ref GValue value, int vBoolean);

    [DllImport(LibGObject, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_value_unset(ref GValue value);

    [DllImport(LibGObject, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_object_set_property(
        IntPtr obj,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string propertyName,
        ref GValue value);

    // GIO / GDBus
    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_memory_input_stream_new_from_bytes(IntPtr bytes);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_bus_get_sync(int busType, IntPtr cancellable, out IntPtr error);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_bus_own_name_on_connection(
        IntPtr connection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int flags,
        IntPtr nameAcquiredHandler,
        IntPtr nameLostHandler,
        IntPtr userData,
        IntPtr userDataFreeFunc);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_bus_unown_name(uint ownerId);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_bus_watch_name_on_connection(
        IntPtr connection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int flags,
        IntPtr nameAppearedHandler,
        IntPtr nameVanishedHandler,
        IntPtr userData,
        IntPtr userDataFreeFunc);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_bus_unwatch_name(uint watcherId);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_dbus_node_info_new_for_xml(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string xmlData,
        out IntPtr error);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_dbus_node_info_lookup_interface(
        IntPtr info,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_dbus_node_info_unref(IntPtr info);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_dbus_connection_register_object(
        IntPtr connection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string objectPath,
        IntPtr interfaceInfo,
        ref GDBusInterfaceVTable vtable,
        IntPtr userData,
        IntPtr userDataFreeFunc,
        out IntPtr error);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern int g_dbus_connection_unregister_object(IntPtr connection, uint registrationId);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_dbus_connection_call(
        IntPtr connection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? busName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string objectPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string interfaceName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string methodName,
        IntPtr parameters,
        IntPtr replyType,
        int flags,
        int timeoutMsec,
        IntPtr cancellable,
        IntPtr callback,
        IntPtr userData);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr g_dbus_connection_call_finish(
        IntPtr connection,
        IntPtr res,
        out IntPtr error);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern int g_dbus_connection_emit_signal(
        IntPtr connection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? destinationBusName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string objectPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string interfaceName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string signalName,
        IntPtr parameters,
        out IntPtr error);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern uint g_dbus_connection_signal_subscribe(
        IntPtr connection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? sender,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? interfaceName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? member,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? objectPath,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string? arg0,
        int flags,
        IntPtr callback,
        IntPtr userData,
        IntPtr userDataFreeFunc);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_dbus_connection_signal_unsubscribe(IntPtr connection, uint subscriptionId);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_dbus_method_invocation_return_value(IntPtr invocation, IntPtr parameters);

    [DllImport(LibGio, CallingConvention = CallingConvention.Cdecl)]
    public static extern void g_dbus_method_invocation_return_dbus_error(
        IntPtr invocation,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string errorName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string errorMessage);

    public static void SetBooleanProperty(IntPtr obj, string propertyName, bool value)
    {
        var gValue = default(GValue);
        g_value_init(ref gValue, GTypeBoolean);
        try
        {
            g_value_set_boolean(ref gValue, value ? 1 : 0);
            g_object_set_property(obj, propertyName, ref gValue);
        }
        finally
        {
            g_value_unset(ref gValue);
        }
    }

    public static string? ConsumeGError(ref IntPtr errorPtr)
    {
        if (errorPtr == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            var err = Marshal.PtrToStructure<GError>(errorPtr);
            return err.Message != IntPtr.Zero ? Marshal.PtrToStringUTF8(err.Message) : $"GLib error {err.Code}";
        }
        finally
        {
            g_error_free(errorPtr);
            errorPtr = IntPtr.Zero;
        }
    }

    public static IntPtr CreateOwnedGBytes(byte[] data)
    {
        if (data.Length == 0)
        {
            return g_bytes_new(IntPtr.Zero, 0);
        }

        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        try
        {
            return g_bytes_new(pinned.AddrOfPinnedObject(), (nuint)data.Length);
        }
        finally
        {
            pinned.Free();
        }
    }

    public static void PostToMainLoop(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var handle = GCHandle.Alloc(action);
        g_idle_add(IdleCallbackPtr, GCHandle.ToIntPtr(handle));
    }

    public static Task RunOnMainLoopAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        PostToMainLoop(() =>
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

    /// <summary>
    /// Connects a GObject signal while binding the managed delegate lifetime directly to
    /// GLib's GClosureNotify callback, preventing premature GC or leaks on disconnect/destroy.
    /// </summary>
    public static nuint ConnectSignal(IntPtr instance, string detailedSignal, Delegate handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        if (instance == IntPtr.Zero)
        {
            return 0;
        }

        var handle = GCHandle.Alloc(handler);
        var handlerId = g_signal_connect_data(
            instance,
            detailedSignal,
            Marshal.GetFunctionPointerForDelegate(handler),
            GCHandle.ToIntPtr(handle),
            ClosureNotifyFreeHandlePtr,
            0);

        if (handlerId == 0)
        {
            handle.Free();
        }

        return handlerId;
    }

    public static void DisconnectSignal(IntPtr instance, ref nuint handlerId)
    {
        if (instance != IntPtr.Zero && handlerId != 0)
        {
            var id = handlerId;
            handlerId = 0;
            g_signal_handler_disconnect(instance, id);
        }
        else
        {
            handlerId = 0;
        }
    }

    public static void ScheduleOnceOnMainLoop(uint delayMs, Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var handle = GCHandle.Alloc(action);
        g_timeout_add(delayMs, TimeoutCallbackPtr, GCHandle.ToIntPtr(handle));
    }

    private static readonly Lazy<IntPtr> LibGLibHandle = new(() => NativeLibrary.Load(LibGLib));
    private static readonly Lazy<IntPtr> GStrHashPtr = new(() => NativeLibrary.GetExport(LibGLibHandle.Value, "g_str_hash"));
    private static readonly Lazy<IntPtr> GStrEqualPtr = new(() => NativeLibrary.GetExport(LibGLibHandle.Value, "g_str_equal"));
    private static readonly Lazy<IntPtr> GFreePtr = new(() => NativeLibrary.GetExport(LibGLibHandle.Value, "g_free"));

    public static IntPtr BuildByteArrayVariant(byte[] bytes)
    {
        var byteType = g_variant_type_new("y");
        try
        {
            if (bytes.Length == 0)
            {
                return g_variant_new_fixed_array(byteType, IntPtr.Zero, 0, 1);
            }

            var pinned = GCHandle.Alloc(bytes, GCHandleType.Pinned);
            try
            {
                return g_variant_new_fixed_array(byteType, pinned.AddrOfPinnedObject(), (nuint)bytes.Length, 1);
            }
            finally
            {
                pinned.Free();
            }
        }
        finally
        {
            g_variant_type_free(byteType);
        }
    }

    public static IntPtr BuildArrayVariant(string arrayTypeSignature, IReadOnlyList<IntPtr> items)
    {
        var type = g_variant_type_new(arrayTypeSignature);
        try
        {
            var builder = g_variant_builder_new(type);
            try
            {
                for (var i = 0; i < items.Count; i++)
                {
                    g_variant_builder_add_value(builder, items[i]);
                }

                return g_variant_builder_end(builder);
            }
            finally
            {
                g_variant_builder_unref(builder);
            }
        }
        finally
        {
            g_variant_type_free(type);
        }
    }

    public static IntPtr BuildTupleVariant(params IntPtr[] children) =>
        g_variant_new_tuple(children, (nuint)children.Length);

    public static IntPtr BuildStringVariantDict(IReadOnlyList<(string Key, IntPtr Value)> entries)
    {
        var dictEntries = new IntPtr[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            dictEntries[i] = g_variant_new_dict_entry(
                g_variant_new_string(entries[i].Key),
                g_variant_new_variant(entries[i].Value));
        }

        return BuildArrayVariant("a{sv}", dictEntries);
    }

    public static string ReadVariantString(IntPtr variant)
    {
        if (variant == IntPtr.Zero)
        {
            return string.Empty;
        }

        var ptr = g_variant_get_string(variant, out _);
        return ptr != IntPtr.Zero ? (Marshal.PtrToStringUTF8(ptr) ?? string.Empty) : string.Empty;
    }

    public static IntPtr CreateStringHashTable(IReadOnlyDictionary<string, string> values)
    {
        var table = g_hash_table_new_full(GStrHashPtr.Value, GStrEqualPtr.Value, GFreePtr.Value, GFreePtr.Value);
        foreach (var pair in values)
        {
            g_hash_table_insert(table, g_strdup(pair.Key), g_strdup(pair.Value));
        }

        return table;
    }

    public static IntPtr CreateSchemaAttributeTypeHashTable(IReadOnlyList<(string Name, int Type)> attributes)
    {
        // Values are GINT_TO_POINTER(SecretSchemaAttributeType), so valueDestroyFunc is NULL.
        var table = g_hash_table_new_full(GStrHashPtr.Value, GStrEqualPtr.Value, GFreePtr.Value, IntPtr.Zero);
        foreach (var (name, type) in attributes)
        {
            g_hash_table_insert(table, g_strdup(name), new IntPtr(type));
        }

        return table;
    }

    private static int OnIdleInvoke(IntPtr userData)
    {
        InvokeAndFreeHandle(userData);
        return GSourceRemove;
    }

    private static int OnTimeoutInvoke(IntPtr userData)
    {
        InvokeAndFreeHandle(userData);
        return GSourceRemove;
    }

    private static void OnFreeGCHandle(IntPtr data)
    {
        if (data != IntPtr.Zero)
        {
            GCHandle.FromIntPtr(data).Free();
        }
    }

    private static void OnClosureNotifyFreeGCHandle(IntPtr data, IntPtr closure)
    {
        OnFreeGCHandle(data);
    }

    private static void InvokeAndFreeHandle(IntPtr userData)
    {
        var handle = GCHandle.FromIntPtr(userData);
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
}
