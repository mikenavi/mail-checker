using System.Runtime.InteropServices;

namespace MailChecker.Linux.Native;

/// <summary>
/// Non-variadic libsecret-1 P/Invoke bindings for Freedesktop Secret Service (GNOME Keyring, KWallet, etc.).
/// </summary>
internal static class LibSecretNative
{
    public const string LibSecret = "libsecret-1.so.0";

    public const string SecretCollectionDefault = "default";
    public const int SecretSchemaNone = 0;
    public const int SecretSchemaAttributeString = 0;

    public static bool IsLibraryAvailable()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        if (!NativeLibrary.TryLoad(LibSecret, out var handle))
        {
            return false;
        }

        NativeLibrary.Free(handle);
        return true;
    }

    [DllImport(LibSecret, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr secret_schema_newv(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        int flags,
        IntPtr attributeNamesAndTypes);

    [DllImport(LibSecret, CallingConvention = CallingConvention.Cdecl)]
    public static extern void secret_schema_unref(IntPtr schema);

    [DllImport(LibSecret, CallingConvention = CallingConvention.Cdecl)]
    public static extern int secret_password_storev_sync(
        IntPtr schema,
        IntPtr attributes,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string collection,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string label,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string password,
        IntPtr cancellable,
        out IntPtr error);

    [DllImport(LibSecret, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr secret_password_lookupv_sync(
        IntPtr schema,
        IntPtr attributes,
        IntPtr cancellable,
        out IntPtr error);

    [DllImport(LibSecret, CallingConvention = CallingConvention.Cdecl)]
    public static extern int secret_password_clearv_sync(
        IntPtr schema,
        IntPtr attributes,
        IntPtr cancellable,
        out IntPtr error);

    [DllImport(LibSecret, CallingConvention = CallingConvention.Cdecl)]
    public static extern void secret_password_free(IntPtr password);
}
