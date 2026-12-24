using MailChecker.Core.Icons;
using MailChecker.Core.Presets;

namespace MailChecker.Mac.UI;

/// <summary>
/// Retina-ready RGBA32 icon rendering for the macOS menu bar status item, native NSMenu
/// provider badges, and application icon.
/// Uses native template rendering in the neutral idle state and adapts bird ink contrast
/// automatically between dark and light macOS menu bars when showing unread/error indicators.
/// </summary>
public static class MacIconRenderer
{
    public const int MenuBarBackingPixels = 36; // 18 pt @2x Retina
    public const double MenuBarPointSize = 18.0;
    public const int ProviderMenuIconPixels = 36; // @2x source for crisp 14..18 pt menu icons

    public readonly record struct MenuBarIconBitmap(
        byte[] Rgba,
        int SizePx,
        double PointSize,
        bool IsTemplate);

    public static MenuBarIconBitmap RenderMenuBarIcon(
        int totalUnread,
        bool hasErrors,
        bool isChecking,
        bool isDarkMenuBar)
    {
        // Neutral idle state uses NSImage template mode so macOS automatically tints the bird
        // across light/dark wallpapers and multi-display menu bars.
        if (totalUnread <= 0 && !hasErrors && !isChecking)
        {
            return new MenuBarIconBitmap(
                Rgba: BirdIcon.RenderTemplateMaskRgba(MenuBarBackingPixels),
                SizePx: MenuBarBackingPixels,
                PointSize: MenuBarPointSize,
                IsTemplate: true);
        }

        // Colored states (unread dot, error bird, or checking dim) cannot use template mode
        // because template rendering strips color. Switch bird ink to dark charcoal on light
        // menu bars and white on dark menu bars so contrast stays crisp in both appearances.
        var rgba = BirdIcon.RenderTrayRgba(
            totalUnread: totalUnread,
            hasErrors: hasErrors,
            isChecking: isChecking,
            size: MenuBarBackingPixels,
            darkInk: !isDarkMenuBar);

        return new MenuBarIconBitmap(
            Rgba: rgba,
            SizePx: MenuBarBackingPixels,
            PointSize: MenuBarPointSize,
            IsTemplate: false);
    }

    public static byte[] RenderAppIconRgba() => BirdIcon.ReadAppIconRgba();

    public static byte[] ReadProviderMenuIconRgba(string? presetId, bool enabled) =>
        ProviderMenuIcon.ReadRgba(presetId, enabled, ProviderMenuIconPixels);
}
