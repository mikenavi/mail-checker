using System.Runtime.InteropServices;

namespace MailChecker.App.UI;

/// <summary>
/// Поддержка нативного тёмного оформления заголовка и рамки окна через Windows DWM (Windows 10/11).
/// </summary>
internal static class NativeDarkMode
{
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int DwmwcpRound = 2;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    /// <summary>
    /// Включает тёмную рамку и заголовок окна через DWM (Windows 10 1809+ и Windows 11).
    /// </summary>
    public static void ApplyWindowDarkChrome(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            return;
        }

        try
        {
            var enabled = Theme.Light ? 0 : 1;
            var hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int));
            if (hr != 0)
            {
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref enabled, sizeof(int));
            }

            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                var captionColor = ColorTranslator.ToWin32(Theme.Surface);
                var textColor = ColorTranslator.ToWin32(Theme.TextPrimary);
                var borderColor = ColorTranslator.ToWin32(Theme.Border);

                _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));
                _ = DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref textColor, sizeof(int));
                _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
            }
            else
            {
                // Force non-client titlebar repaint immediately on Windows 10 runtime theme changes.
                _ = SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
        }
        catch
        {
            // Игнорируем на неподдерживаемых сборках Windows или без композитора DWM.
        }
    }

    /// <summary>
    /// Applies Windows 11 DWM rounded corners, matching border color, and shadow to floating popups
    /// (tray context menus, mailbox list, and submenus). Returns true if DWM rounded border succeeded.
    /// </summary>
    public static bool ApplyRoundedPopupChrome(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            return false;
        }

        try
        {
            var darkEnabled = Theme.Light ? 0 : 1;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref darkEnabled, sizeof(int));

            var corner = DwmwcpRound;
            var hrCorner = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

            var borderColor = ColorTranslator.ToWin32(Theme.BorderStrong);
            var hrBorder = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));

            return hrCorner == 0 && hrBorder == 0;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
}
