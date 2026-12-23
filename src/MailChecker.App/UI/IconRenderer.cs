using MailChecker.Core.Icons;
using MailChecker.Core.Presets;
using System.Runtime.InteropServices;

namespace MailChecker.App.UI;

/// <summary>
/// Иконки для системного трея, меню трея и окна приложения.
/// </summary>
internal static class IconRenderer
{
    private const string AppIconResourceName = "MailChecker.App.Assets.MailChecker.ico";

    /// <summary>
    /// Рисует иконку трея: прозрачная птица-оригами (белая в обычном состоянии, красная при ошибке)
    /// и точка непрочитанных внизу справа (оранжевая при 1–9, красная при 10+, отсутствует при 0).
    /// Возвращает собственный экземпляр Icon, которым безопасно владеет вызывающий код.
    /// </summary>
    public static Icon CreateTrayIcon(int totalUnread, bool hasErrors, bool isChecking, int size = 32)
    {
        var pixelSize = Math.Clamp(size, 16, 64);
        var pixels = BirdIcon.RenderTrayRgba(totalUnread, hasErrors, isChecking, pixelSize);
        using var bitmap = new Bitmap(pixelSize, pixelSize);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var alpha = pixels[i + 3];
            if (alpha == 0)
            {
                continue;
            }

            var index = i / 4;
            bitmap.SetPixel(index % pixelSize, index / pixelSize,
                Color.FromArgb(alpha, pixels[i], pixels[i + 1], pixels[i + 2]));
        }

        return CreateOwnedIcon(bitmap);
    }

    public static Icon CreateAppWindowIcon()
    {
        using var stream = typeof(IconRenderer).Assembly.GetManifestResourceStream(AppIconResourceName)!;
        using var icon = new Icon(stream, SystemInformation.IconSize);
        return (Icon)icon.Clone();
    }

    public static Bitmap CreateProviderBitmap(string? presetId, bool enabled, int size)
    {
        var sourceSize = size is 14 or 16 or 18 ? size : 36;
        var pixels = ProviderMenuIcon.ReadRgba(presetId, enabled, sourceSize);
        var bitmap = new Bitmap(sourceSize, sourceSize);
        for (var i = 0; i < pixels.Length; i += 4)
        {
            bitmap.SetPixel(i / 4 % sourceSize, i / 4 / sourceSize,
                Color.FromArgb(pixels[i + 3], Theme.TextSecondary));
        }
        if (size == sourceSize) return bitmap;
        using (bitmap) return new Bitmap(bitmap, size, size);
    }

    private static Icon CreateOwnedIcon(Bitmap bitmap)
    {
        var hIcon = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);
}
