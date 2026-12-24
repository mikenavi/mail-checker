using MailChecker.Core.Presets;
using MailChecker.Core.Localization;
using MailChecker.Core.Models;
using MailChecker.Core.Services;
using MailChecker.Linux.Native;

namespace MailChecker.Linux.UI;

/// <summary>
/// Manages native GTK 3 mailbox/service popup menus (supporting both X11 GtkMenu and Wayland toplevel popups)
/// as well as the X11 GtkStatusIcon fallback when org.kde.StatusNotifierWatcher is absent.
/// </summary>
internal sealed class GtkTrayPopupPresenter : IDisposable
{
    private readonly Action<TrayMenuNode> _onMenuAction;
    private readonly Action _onLeftClick;
    private readonly Action _onMiddleClick;
    private readonly Action _onRightClick;
    private readonly Action<bool> _onStatusIconEmbeddedChanged;
    private readonly bool _isX11;

    private IntPtr _cssScreen;
    private IntPtr _cssProvider;
    private IntPtr _activeGtkMenu;
    private IntPtr _activeWaylandPopup;
    private bool _activeWaylandPopupIsMailbox;
    private long _waylandMailboxFocusOutAtMs = -1000;
    private IntPtr _statusIcon;
    private nuint _statusIconButtonPressSignalId;
    private nuint _statusIconPopupMenuSignalId;
    private nuint _statusIconNotifyEmbeddedSignalId;
    private bool _statusIconActive;
    private bool _disposed;

    public bool IsStatusIconEmbedded =>
        _statusIconActive && _statusIcon != IntPtr.Zero && GtkNative.gtk_status_icon_is_embedded(_statusIcon) != 0;

    public GtkTrayPopupPresenter(
        Action<TrayMenuNode> onMenuAction,
        Action onLeftClick,
        Action onMiddleClick,
        Action onRightClick,
        Action<bool> onStatusIconEmbeddedChanged)
    {
        _onMenuAction = onMenuAction;
        _onLeftClick = onLeftClick;
        _onMiddleClick = onMiddleClick;
        _onRightClick = onRightClick;
        _onStatusIconEmbeddedChanged = onStatusIconEmbeddedChanged;
        _isX11 = GtkNative.IsX11Display();

        _cssProvider = GtkNative.gtk_css_provider_new();
        _cssScreen = GtkNative.gdk_screen_get_default();
        if (_cssScreen != IntPtr.Zero && _cssProvider != IntPtr.Zero)
        {
            GtkNative.gtk_style_context_add_provider_for_screen(
                _cssScreen,
                _cssProvider,
                GtkNative.GtkStyleProviderPriorityApplication);
        }
    }

    public void ApplyThemeAndMenuSize(AppSettings settings)
    {
        if (_disposed || _cssProvider == IntPtr.Zero)
        {
            return;
        }

        var spec = TrayMenuSizes.GetSpec(settings.TrayMenuSize);
        var (bg, hoverBg, border, fg, fgMuted, errFg) = settings.Skin switch
        {
            AppSkin.White => ("#ffffff", "#ededf0", "#cfd0d5", "#18181b", "#575760", "#b91c1c"),
            AppSkin.Dark => ("#3a3a37", "#4a4945", "#4a4945", "#f3f2ee", "#a8a69e", "#f4abab"),
            _ => ("#18181b", "#27272a", "#3f3f46", "#fafafa", "#a1a1aa", "#fca5a5")
        };
        var fontPt = spec.FontSizePt.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
        var padY = Math.Max(3, spec.ItemVerticalPadding96 + 2);

        var css = $$"""
            window.mc-popup {
                background-color: {{bg}};
                color: {{fg}};
                border: 1px solid {{border}};
                border-radius: 8px;
            }
            window.mc-popup button.mc-popup-row {
                background: transparent;
                border: none;
                border-radius: 6px;
                padding: {{padY}}px 10px;
                color: {{fg}};
                font-size: {{fontPt}}pt;
                min-height: 0;
            }
            window.mc-popup button.mc-popup-row:hover {
                background-color: {{hoverBg}};
            }
            window.mc-popup label.mc-count-muted {
                color: {{fgMuted}};
            }
            window.mc-popup label.mc-count-error {
                color: {{errFg}};
            }
            menu.mc-tray-menu {
                background-color: {{bg}};
                color: {{fg}};
                border: 1px solid {{border}};
                border-radius: 8px;
                padding: {{spec.MenuVerticalPadding96}}px 4px;
            }
            menu.mc-tray-menu menuitem {
                border-radius: 6px;
                margin: 1px 0;
                padding: {{padY}}px 10px;
                font-size: {{fontPt}}pt;
                color: {{fg}};
            }
            menu.mc-tray-menu menuitem:hover {
                background-color: {{hoverBg}};
            }
            """;

        _ = GtkNative.gtk_css_provider_load_from_data(_cssProvider, css, -1, out var errPtr);
        if (errPtr != IntPtr.Zero)
        {
            _ = GLibNative.ConsumeGError(ref errPtr);
        }
    }

    public void SetX11StatusIconEnabled(bool enabled, AggregatedMailState state, string language)
    {
        if (_disposed || !_isX11)
        {
            return;
        }

        if (!enabled)
        {
            _statusIconActive = false;
            if (_statusIcon != IntPtr.Zero)
            {
                GtkNative.gtk_status_icon_set_visible(_statusIcon, 0);
            }

            return;
        }

        if (_statusIcon == IntPtr.Zero)
        {
            var rgba = LinuxIconRenderer.RenderTrayIconRgba(state.TotalUnread, state.ErrorCount > 0, state.IsAnyChecking, 24);
            var pixbuf = GtkNative.CreatePixbufFromRgba(rgba, 24, 24);
            try
            {
                _statusIcon = GtkNative.gtk_status_icon_new_from_pixbuf(pixbuf);
            }
            finally
            {
                if (pixbuf != IntPtr.Zero)
                {
                    GLibNative.g_object_unref(pixbuf);
                }
            }

            if (_statusIcon == IntPtr.Zero)
            {
                return;
            }

            _statusIconButtonPressSignalId = GLibNative.ConnectSignal(
                _statusIcon,
                "button-press-event",
                new GtkEventCallback(OnStatusIconButtonPress));

            _statusIconPopupMenuSignalId = GLibNative.ConnectSignal(
                _statusIcon,
                "popup-menu",
                new GtkStatusIconPopupMenuCallback(OnStatusIconPopupMenu));

            _statusIconNotifyEmbeddedSignalId = GLibNative.ConnectSignal(
                _statusIcon,
                "notify::embedded",
                new GObjectNotifyCallback(OnStatusIconNotifyEmbedded));
        }

        _statusIconActive = true;
        UpdateX11StatusIcon(state, language);
        GtkNative.gtk_status_icon_set_visible(_statusIcon, 1);
    }

    public void UpdateX11StatusIcon(AggregatedMailState state, string language)
    {
        if (_disposed || !_statusIconActive || _statusIcon == IntPtr.Zero)
        {
            return;
        }

        var rgba = LinuxIconRenderer.RenderTrayIconRgba(state.TotalUnread, state.ErrorCount > 0, state.IsAnyChecking, 24);
        var pixbuf = GtkNative.CreatePixbufFromRgba(rgba, 24, 24);
        try
        {
            if (pixbuf != IntPtr.Zero)
            {
                GtkNative.gtk_status_icon_set_from_pixbuf(_statusIcon, pixbuf);
            }
        }
        finally
        {
            if (pixbuf != IntPtr.Zero)
            {
                GLibNative.g_object_unref(pixbuf);
            }
        }

        GtkNative.gtk_status_icon_set_tooltip_text(
            _statusIcon,
            UnreadNotificationEngine.FormatTrayTooltip(state, language));
    }

    public void ShowMailboxPopup(AggregatedMailState state, AppSettings settings, int anchorX = 0, int anchorY = 0)
    {
        if (_disposed)
        {
            return;
        }

        if (!_isX11 &&
            _activeWaylandPopup == IntPtr.Zero &&
            Environment.TickCount64 - _waylandMailboxFocusOutAtMs < 180)
        {
            return;
        }

        var wasMailboxPopupVisible =
            _activeWaylandPopup != IntPtr.Zero &&
            _activeWaylandPopupIsMailbox &&
            GtkNative.gtk_widget_get_visible(_activeWaylandPopup) != 0;
        ClosePopups();
        if (wasMailboxPopupVisible)
        {
            return;
        }

        _waylandMailboxFocusOutAtMs = -1000;
        var items = TrayMenuModelBuilder.BuildMailboxPopupItems(state, settings.Language);
        if (_isX11)
        {
            ShowGtkMenu(items, settings.TrayMenuSize);
        }
        else
        {
            ShowWaylandPopupWindow(items, settings, anchorX, anchorY, isMailboxPopup: true);
        }
    }

    public void ShowServiceMenu(AppSettings settings, AggregatedMailState state, int anchorX = 0, int anchorY = 0)
    {
        if (_disposed)
        {
            return;
        }

        _waylandMailboxFocusOutAtMs = -1000;
        ClosePopups();
        var items = TrayMenuModelBuilder.BuildServiceMenuItems(settings, state);
        if (_isX11)
        {
            ShowGtkMenu(items, settings.TrayMenuSize);
        }
        else
        {
            ShowWaylandPopupWindow(FlattenForCompactWindow(items), settings, anchorX, anchorY, isMailboxPopup: false);
        }
    }

    public void ClosePopups()
    {
        CloseGtkMenu(_activeGtkMenu);
        CloseWaylandPopup(_activeWaylandPopup);
    }

    private void CloseGtkMenu(IntPtr menu)
    {
        if (menu == IntPtr.Zero || _activeGtkMenu != menu)
        {
            return;
        }

        _activeGtkMenu = IntPtr.Zero;
        GtkNative.gtk_menu_popdown(menu);
        GtkNative.gtk_widget_destroy(menu);
    }

    private void CloseWaylandPopup(IntPtr popup)
    {
        if (popup == IntPtr.Zero || _activeWaylandPopup != popup)
        {
            return;
        }

        _activeWaylandPopup = IntPtr.Zero;
        _activeWaylandPopupIsMailbox = false;
        GtkNative.gtk_widget_destroy(popup);
    }

    private void ShowGtkMenu(IReadOnlyList<TrayMenuNode> items, string menuSize)
    {
        var spec = TrayMenuSizes.GetSpec(menuSize);
        var menu = BuildGtkMenu(items, spec.IconSize96);
        _activeGtkMenu = menu;

        GLibNative.ConnectSignal(menu, "destroy", new GtkCallback0((_, _) =>
        {
            if (_activeGtkMenu == menu)
            {
                _activeGtkMenu = IntPtr.Zero;
            }
        }));

        GLibNative.ConnectSignal(menu, "deactivate", new GtkCallback0((_, _) =>
        {
            GLibNative.PostToMainLoop(() => CloseGtkMenu(menu));
        }));

        GtkNative.gtk_widget_show_all(menu);
        // A D-Bus activation has no GdkEvent for gtk_menu_popup_at_pointer.
        GtkNative.gtk_menu_popup(menu, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, 0);
    }

    private IntPtr BuildGtkMenu(IReadOnlyList<TrayMenuNode> items, int iconSize)
    {
        var menu = GtkNative.gtk_menu_new();
        var ctx = GtkNative.gtk_widget_get_style_context(menu);
        if (ctx != IntPtr.Zero)
        {
            GtkNative.gtk_style_context_add_class(ctx, "mc-tray-menu");
        }

        foreach (var node in items)
        {
            if (node.IsSeparator)
            {
                GtkNative.gtk_menu_shell_append(menu, GtkNative.gtk_separator_menu_item_new());
                continue;
            }

            IntPtr menuItem;
            if (node.ActionKind == TrayMenuActionKind.OpenMailbox)
            {
                menuItem = CreateMailboxMenuItem(node, iconSize);
            }
            else if (node.ToggleType != TrayMenuToggleType.None)
            {
                menuItem = GtkNative.gtk_check_menu_item_new_with_label(node.Label);
                GtkNative.gtk_check_menu_item_set_active(menuItem, node.IsChecked ? 1 : 0);
            }
            else
            {
                menuItem = GtkNative.gtk_menu_item_new_with_label(node.Label);
            }

            GtkNative.gtk_widget_set_sensitive(menuItem, node.Enabled ? 1 : 0);

            if (node.Children is { Count: > 0 })
            {
                var subMenu = BuildGtkMenu(node.Children, iconSize);
                GtkNative.gtk_menu_item_set_submenu(menuItem, subMenu);
            }
            else if (node.ActionKind != TrayMenuActionKind.None)
            {
                var captured = node;
                GLibNative.ConnectSignal(menuItem, "activate", new GtkCallback0((_, _) =>
                {
                    if (!_disposed)
                    {
                        _onMenuAction(captured);
                    }
                }));
            }

            GtkNative.gtk_menu_shell_append(menu, menuItem);
        }

        return menu;
    }

    private static IntPtr CreateMailboxMenuItem(TrayMenuNode node, int iconSize)
    {
        var item = GtkNative.gtk_menu_item_new();
        var row = GtkNative.gtk_box_new(GtkNative.GtkOrientationHorizontal, 8);

        var logoSize = Math.Clamp(iconSize, 12, 20);
        var logoRgba = ProviderMenuIcon.ReadRgba(node.PresetId, node.IsMailboxEnabled, logoSize);
        var pixbuf = GtkNative.CreatePixbufFromRgba(logoRgba, logoSize, logoSize);
        if (pixbuf != IntPtr.Zero)
        {
            var image = GtkNative.gtk_image_new_from_pixbuf(pixbuf);
            GLibNative.g_object_unref(pixbuf);
            GtkNative.gtk_box_pack_start(row, image, 0, 0, 0);
        }

        var nameText = StripCountSuffix(node.Label, node.CountBadge);
        var nameLabel = GtkNative.gtk_label_new(nameText);
        GtkNative.gtk_label_set_xalign(nameLabel, 0f);
        GtkNative.gtk_label_set_ellipsize(nameLabel, GtkNative.PangoEllipsizeEnd);
        GtkNative.gtk_widget_set_hexpand(nameLabel, 1);
        GtkNative.gtk_box_pack_start(row, nameLabel, 1, 1, 0);

        if (!string.IsNullOrEmpty(node.CountBadge))
        {
            var countLabel = GtkNative.gtk_label_new(node.CountBadge);
            GtkNative.gtk_label_set_xalign(countLabel, 1f);
            GtkNative.gtk_box_pack_start(row, countLabel, 0, 0, 0);
        }

        GtkNative.gtk_container_add(item, row);
        return item;
    }

    /// <summary>
    /// Wayland-compatible compact toplevel popup window for left-click mailbox selection
    /// (Wayland forbids unparented xdg_popup menus when the main window is hidden).
    /// </summary>
    private void ShowWaylandPopupWindow(
        IReadOnlyList<TrayMenuNode> items,
        AppSettings settings,
        int anchorX,
        int anchorY,
        bool isMailboxPopup)
    {
        var popup = GtkNative.gtk_window_new(GtkNative.GtkWindowToplevel);
        _activeWaylandPopup = popup;
        _activeWaylandPopupIsMailbox = isMailboxPopup;

        GLibNative.ConnectSignal(popup, "destroy", new GtkCallback0((_, _) =>
        {
            if (_activeWaylandPopup == popup)
            {
                _activeWaylandPopup = IntPtr.Zero;
                _activeWaylandPopupIsMailbox = false;
            }
        }));

        GtkNative.gtk_window_set_title(popup, AppStrings.AppName(settings.Language));
        GtkNative.gtk_window_set_decorated(popup, 0);
        GtkNative.gtk_window_set_skip_taskbar_hint(popup, 1);
        GtkNative.gtk_window_set_skip_pager_hint(popup, 1);
        GtkNative.gtk_window_set_keep_above(popup, 1);
        GtkNative.gtk_window_set_resizable(popup, 0);
        GtkNative.gtk_window_set_type_hint(popup, GtkNative.GdkWindowTypeHintPopupMenu);
        GtkNative.gtk_window_set_position(popup, GtkNative.GtkWinPosMouse);

        if (anchorX > 0 && anchorY > 0)
        {
            GtkNative.gtk_window_move(popup, anchorX, anchorY);
        }

        var ctx = GtkNative.gtk_widget_get_style_context(popup);
        if (ctx != IntPtr.Zero)
        {
            GtkNative.gtk_style_context_add_class(ctx, "mc-popup");
        }

        var scrolled = GtkNative.gtk_scrolled_window_new(IntPtr.Zero, IntPtr.Zero);
        GtkNative.gtk_scrolled_window_set_policy(scrolled, GtkNative.GtkPolicyNever, GtkNative.GtkPolicyAutomatic);
        GtkNative.gtk_scrolled_window_set_propagate_natural_height(scrolled, 1);
        GtkNative.gtk_scrolled_window_set_max_content_height(scrolled, 420);
        GtkNative.gtk_widget_set_size_request(scrolled, 270, -1);

        var listBox = GtkNative.gtk_box_new(GtkNative.GtkOrientationVertical, 2);
        GtkNative.gtk_widget_set_margin_top(listBox, 6);
        GtkNative.gtk_widget_set_margin_bottom(listBox, 6);
        GtkNative.gtk_widget_set_margin_start(listBox, 6);
        GtkNative.gtk_widget_set_margin_end(listBox, 6);

        var iconSize = Math.Clamp(TrayMenuSizes.GetSpec(settings.TrayMenuSize).IconSize96, 12, 20);

        foreach (var node in items)
        {
            if (node.IsSeparator)
            {
                var sep = GtkNative.gtk_separator_new(GtkNative.GtkOrientationHorizontal);
                GtkNative.gtk_widget_set_margin_top(sep, 3);
                GtkNative.gtk_widget_set_margin_bottom(sep, 3);
                GtkNative.gtk_box_pack_start(listBox, sep, 0, 0, 0);
                continue;
            }

            var btn = GtkNative.gtk_button_new();
            GtkNative.gtk_button_set_relief(btn, GtkNative.GtkReliefNone);
            GtkNative.gtk_widget_set_sensitive(btn, node.Enabled ? 1 : 0);
            var btnCtx = GtkNative.gtk_widget_get_style_context(btn);
            if (btnCtx != IntPtr.Zero)
            {
                GtkNative.gtk_style_context_add_class(btnCtx, "mc-popup-row");
            }

            var row = GtkNative.gtk_box_new(GtkNative.GtkOrientationHorizontal, 8);
            if (node.ActionKind == TrayMenuActionKind.OpenMailbox)
            {
                var logoRgba = ProviderMenuIcon.ReadRgba(node.PresetId, node.IsMailboxEnabled, iconSize);
                var pixbuf = GtkNative.CreatePixbufFromRgba(logoRgba, iconSize, iconSize);
                if (pixbuf != IntPtr.Zero)
                {
                    var img = GtkNative.gtk_image_new_from_pixbuf(pixbuf);
                    GLibNative.g_object_unref(pixbuf);
                    GtkNative.gtk_box_pack_start(row, img, 0, 0, 0);
                }
            }

            var text = node.ActionKind == TrayMenuActionKind.OpenMailbox
                ? StripCountSuffix(node.Label, node.CountBadge)
                : (node.ToggleType != TrayMenuToggleType.None && node.IsChecked ? $"✓ {node.Label}" : node.Label);
            var titleLabel = GtkNative.gtk_label_new(text);
            GtkNative.gtk_label_set_xalign(titleLabel, 0f);
            GtkNative.gtk_label_set_ellipsize(titleLabel, GtkNative.PangoEllipsizeEnd);
            GtkNative.gtk_widget_set_hexpand(titleLabel, 1);
            GtkNative.gtk_box_pack_start(row, titleLabel, 1, 1, 0);

            if (!string.IsNullOrEmpty(node.CountBadge))
            {
                var countLabel = GtkNative.gtk_label_new(node.CountBadge);
                var countCtx = GtkNative.gtk_widget_get_style_context(countLabel);
                if (countCtx != IntPtr.Zero)
                {
                    if (node.IsError)
                    {
                        GtkNative.gtk_style_context_add_class(countCtx, "mc-count-error");
                    }
                    else if (!node.IsUnreadHighlight)
                    {
                        GtkNative.gtk_style_context_add_class(countCtx, "mc-count-muted");
                    }
                }

                GtkNative.gtk_box_pack_start(row, countLabel, 0, 0, 0);
            }

            GtkNative.gtk_container_add(btn, row);

            var captured = node;
            GLibNative.ConnectSignal(btn, "clicked", new GtkCallback0((_, _) =>
            {
                CloseWaylandPopup(popup);
                if (!_disposed)
                {
                    _onMenuAction(captured);
                }
            }));

            GtkNative.gtk_box_pack_start(listBox, btn, 0, 0, 0);
        }

        GtkNative.gtk_container_add(scrolled, listBox);
        GtkNative.gtk_container_add(popup, scrolled);

        GLibNative.ConnectSignal(popup, "focus-out-event", new GtkEventCallback((_, _, _) =>
        {
            GLibNative.PostToMainLoop(() =>
            {
                if (_activeWaylandPopup == popup)
                {
                    if (isMailboxPopup)
                    {
                        _waylandMailboxFocusOutAtMs = Environment.TickCount64;
                    }

                    CloseWaylandPopup(popup);
                }
            });
            return 0;
        }));

        GLibNative.ConnectSignal(popup, "key-press-event", new GtkEventCallback((_, ev, _) =>
        {
            if (GtkNative.gdk_event_get_keyval(ev, out var keyval) != 0 && keyval == GtkNative.GdkKeyEscape)
            {
                CloseWaylandPopup(popup);
                return 1;
            }

            return 0;
        }));

        GtkNative.gtk_widget_show_all(popup);
        GtkNative.gtk_window_present(popup);
    }

    private int OnStatusIconButtonPress(IntPtr widget, IntPtr gdkEvent, IntPtr userData)
    {
        if (GtkNative.gdk_event_get_button(gdkEvent, out var button) == 0)
        {
            return 0;
        }

        switch (button)
        {
            case 1:
                _onLeftClick();
                return 1;
            case 2:
                _onMiddleClick();
                return 1;
            case 3:
                _onRightClick();
                return 1;
            default:
                return 0;
        }
    }

    private void OnStatusIconPopupMenu(IntPtr statusIcon, uint button, uint activateTime, IntPtr userData)
    {
        _onRightClick();
    }

    private void OnStatusIconNotifyEmbedded(IntPtr obj, IntPtr pspec, IntPtr userData)
    {
        _onStatusIconEmbeddedChanged(IsStatusIconEmbedded);
    }

    private static IReadOnlyList<TrayMenuNode> FlattenForCompactWindow(IReadOnlyList<TrayMenuNode> items)
    {
        var flat = new List<TrayMenuNode>();
        foreach (var item in items)
        {
            if (item.Children is { Count: > 0 })
            {
                foreach (var child in item.Children)
                {
                    flat.Add(child with { Label = $"{item.Label}: {child.Label}" });
                }
            }
            else
            {
                flat.Add(item);
            }
        }

        return flat;
    }

    private static string StripCountSuffix(string fullLabel, string? countBadge)
    {
        if (string.IsNullOrEmpty(countBadge))
        {
            return fullLabel;
        }

        var suffix = $"  ({countBadge})";
        return fullLabel.EndsWith(suffix, StringComparison.Ordinal)
            ? fullLabel[..^suffix.Length]
            : fullLabel;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        ClosePopups();

        if (_statusIcon != IntPtr.Zero)
        {
            GLibNative.DisconnectSignal(_statusIcon, ref _statusIconButtonPressSignalId);
            GLibNative.DisconnectSignal(_statusIcon, ref _statusIconPopupMenuSignalId);
            GLibNative.DisconnectSignal(_statusIcon, ref _statusIconNotifyEmbeddedSignalId);
            GtkNative.gtk_status_icon_set_visible(_statusIcon, 0);
            GLibNative.g_object_unref(_statusIcon);
            _statusIcon = IntPtr.Zero;
        }

        if (_cssProvider != IntPtr.Zero)
        {
            if (_cssScreen != IntPtr.Zero)
            {
                GtkNative.gtk_style_context_remove_provider_for_screen(_cssScreen, _cssProvider);
                _cssScreen = IntPtr.Zero;
            }

            GLibNative.g_object_unref(_cssProvider);
            _cssProvider = IntPtr.Zero;
        }
    }
}
