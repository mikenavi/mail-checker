using System.Runtime.InteropServices;

namespace MailChecker.App.UI;

/// <summary>
/// Поддержка нативного тёмного оформления заголовка и рамки окна через Windows DWM (Windows 10/11).
/// </summary>
internal static class NativeDarkMode
{
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;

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
        }
        catch
        {
            // Игнорируем на неподдерживаемых сборках Windows или без композитора DWM.
        }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
