using System.Runtime.InteropServices;

namespace MailChecker.Linux.Native;

[StructLayout(LayoutKind.Sequential)]
internal struct GdkRGBA
{
    public double Red;
    public double Green;
    public double Blue;
    public double Alpha;
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GdkPixbufDestroyNotify(IntPtr pixels, IntPtr data);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GtkCallback0(IntPtr sender, IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate int GtkEventCallback(IntPtr widget, IntPtr gdkEvent, IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GtkStatusIconPopupMenuCallback(
    IntPtr statusIcon,
    uint button,
    uint activateTime,
    IntPtr userData);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate void GObjectNotifyCallback(IntPtr obj, IntPtr pspec, IntPtr userData);

/// <summary>
/// Minimal GTK 3, GDK 3, and GdkPixbuf P/Invoke bindings for the Linux host window, popups, and X11 tray fallback.
/// </summary>
internal static class GtkNative
{
    public const string LibGtk3 = "libgtk-3.so.0";
    public const string LibGdk3 = "libgdk-3.so.0";
    public const string LibGdkPixbuf = "libgdk_pixbuf-2.0.so.0";

    public const int GtkWindowToplevel = 0;
    public const int GtkWinPosCenter = 1;
    public const int GtkWinPosMouse = 2;
    public const int GtkOrientationHorizontal = 0;
    public const int GtkOrientationVertical = 1;
    public const int GtkAlignFill = 0;
    public const int GtkAlignStart = 1;
    public const int GtkAlignEnd = 2;
    public const int GtkAlignCenter = 3;
    public const int GtkPolicyAutomatic = 1;
    public const int GtkPolicyNever = 2;
    public const int GtkReliefNone = 2;
    public const int GdkColorspaceRgb = 0;
    public const int GdkWindowTypeHintMenu = 2;
    public const int GdkWindowTypeHintPopupMenu = 9;
    public const int PangoEllipsizeEnd = 3;
    public const uint GtkStyleProviderPriorityApplication = 600;
    public const uint GdkKeyEscape = 0xff1b;

    private static readonly GdkPixbufDestroyNotify FreePixelsCallback = OnFreePixbufPixels;
    private static readonly IntPtr FreePixelsCallbackPtr = Marshal.GetFunctionPointerForDelegate(FreePixelsCallback);

    // GTK lifecycle
    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gtk_init_check(IntPtr argc, IntPtr argv);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_main();

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_main_quit();

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_file_chooser_native_new(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string title, IntPtr parent, int action, IntPtr accept, IntPtr cancel);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_file_chooser_set_current_name(IntPtr dialog, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_file_chooser_set_do_overwrite_confirmation(IntPtr dialog, int enabled);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gtk_native_dialog_run(IntPtr dialog);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_file_chooser_get_filename(IntPtr dialog);

    // Window & widgets
    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_window_new(int type);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_title(
        IntPtr window,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string title);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_default_size(IntPtr window, int width, int height);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_position(IntPtr window, int position);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_present(IntPtr window);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_deiconify(IntPtr window);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_icon(IntPtr window, IntPtr pixbuf);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_decorated(IntPtr window, int setting);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_skip_taskbar_hint(IntPtr window, int setting);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_skip_pager_hint(IntPtr window, int setting);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_keep_above(IntPtr window, int setting);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_type_hint(IntPtr window, int hint);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_set_resizable(IntPtr window, int resizable);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_window_move(IntPtr window, int x, int y);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_size_request(IntPtr widget, int width, int height);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_show_all(IntPtr widget);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_hide(IntPtr widget);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_destroy(IntPtr widget);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gtk_widget_get_visible(IntPtr widget);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_sensitive(IntPtr widget, int sensitive);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_halign(IntPtr widget, int align);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_hexpand(IntPtr widget, int expand);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_margin_top(IntPtr widget, int margin);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_margin_bottom(IntPtr widget, int margin);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_margin_start(IntPtr widget, int margin);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_widget_set_margin_end(IntPtr widget, int margin);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_widget_get_style_context(IntPtr widget);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_style_context_add_class(
        IntPtr context,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string className);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_style_context_add_provider_for_screen(
        IntPtr screen,
        IntPtr provider,
        uint priority);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_style_context_remove_provider_for_screen(
        IntPtr screen,
        IntPtr provider);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_css_provider_new();

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gtk_css_provider_load_from_data(
        IntPtr provider,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string data,
        nint length,
        out IntPtr error);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_settings_get_default();

    // Containers & controls
    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_container_add(IntPtr container, IntPtr widget);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_container_remove(IntPtr container, IntPtr widget);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_box_new(int orientation, int spacing);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_box_pack_start(
        IntPtr box,
        IntPtr child,
        int expand,
        int fill,
        uint padding);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_scrolled_window_new(IntPtr hadjustment, IntPtr vadjustment);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_scrolled_window_set_policy(IntPtr scrolledWindow, int hPolicy, int vPolicy);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_scrolled_window_set_propagate_natural_height(IntPtr scrolledWindow, int propagate);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_scrolled_window_set_max_content_height(IntPtr scrolledWindow, int height);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_separator_new(int orientation);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_label_new([MarshalAs(UnmanagedType.LPUTF8Str)] string text);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_label_set_line_wrap(IntPtr label, int wrap);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_label_set_max_width_chars(IntPtr label, int nChars);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_label_set_xalign(IntPtr label, float xalign);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_label_set_ellipsize(IntPtr label, int mode);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_button_new();

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_button_new_with_label([MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_button_set_relief(IntPtr button, int relief);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_image_new_from_pixbuf(IntPtr pixbuf);

    // Menus
    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_menu_new();

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_menu_shell_append(IntPtr menuShell, IntPtr child);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_menu_item_new();

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_menu_item_new_with_label([MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_check_menu_item_new_with_label([MarshalAs(UnmanagedType.LPUTF8Str)] string label);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_check_menu_item_set_active(IntPtr checkMenuItem, int isActive);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_separator_menu_item_new();

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_menu_item_set_submenu(IntPtr menuItem, IntPtr submenu);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_menu_popup(IntPtr menu, IntPtr parentMenuShell, IntPtr parentMenuItem,
        IntPtr positionFunc, IntPtr data, uint button, uint activateTime);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_menu_popdown(IntPtr menu);

    // GtkStatusIcon (X11 fallback when StatusNotifierWatcher is absent)
    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gtk_status_icon_new_from_pixbuf(IntPtr pixbuf);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_status_icon_set_from_pixbuf(IntPtr statusIcon, IntPtr pixbuf);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_status_icon_set_tooltip_text(
        IntPtr statusIcon,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string text);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gtk_status_icon_set_visible(IntPtr statusIcon, int visible);

    [DllImport(LibGtk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gtk_status_icon_is_embedded(IntPtr statusIcon);

    // GDK
    [DllImport(LibGdk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_display_get_default();

    [DllImport(LibGdk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_screen_get_default();

    [DllImport(LibGdk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern void gdk_display_beep(IntPtr display);

    [DllImport(LibGdk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gdk_event_get_button(IntPtr gdkEvent, out uint button);

    [DllImport(LibGdk3, CallingConvention = CallingConvention.Cdecl)]
    public static extern int gdk_event_get_keyval(IntPtr gdkEvent, out uint keyval);

    [DllImport(LibGdk3, CallingConvention = CallingConvention.Cdecl)]
    private static extern nuint gdk_x11_display_get_type();

    // GdkPixbuf
    [DllImport(LibGdkPixbuf, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr gdk_pixbuf_new_from_data(
        IntPtr data,
        int colorspace,
        int hasAlpha,
        int bitsPerSample,
        int width,
        int height,
        int rowstride,
        IntPtr destroyFn,
        IntPtr destroyFnData);

    public static bool IsX11Display()
    {
        try
        {
            var display = gdk_display_get_default();
            if (display == IntPtr.Zero)
            {
                return false;
            }

            var x11Type = gdk_x11_display_get_type();
            return x11Type != 0 && GLibNative.g_type_check_instance_is_a(display, x11Type) != 0;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
        catch (DllNotFoundException)
        {
            return false;
        }
    }

    public static IntPtr CreatePixbufFromRgba(byte[] rgba, int width, int height)
    {
        var byteCount = checked(width * height * 4);
        if (rgba.Length < byteCount)
        {
            throw new ArgumentException("RGBA buffer is smaller than width * height * 4.", nameof(rgba));
        }

        var nativePixels = GLibNative.g_malloc((nuint)byteCount);
        Marshal.Copy(rgba, 0, nativePixels, byteCount);

        return gdk_pixbuf_new_from_data(
            nativePixels,
            GdkColorspaceRgb,
            hasAlpha: 1,
            bitsPerSample: 8,
            width,
            height,
            rowstride: width * 4,
            FreePixelsCallbackPtr,
            IntPtr.Zero);
    }

    private static void OnFreePixbufPixels(IntPtr pixels, IntPtr data)
    {
        if (pixels != IntPtr.Zero)
        {
            GLibNative.g_free(pixels);
        }
    }
}
