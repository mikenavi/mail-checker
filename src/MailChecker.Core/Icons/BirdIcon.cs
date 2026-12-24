namespace MailChecker.Core.Icons;

public static class BirdIcon
{
    public const int AppIconSize = 48;
    public const int HighUnreadDotThreshold = 10;

    private static readonly int[] TraySizes = [16, 20, 24, 32, 40, 48, 64];

    private readonly record struct RgbaColor(byte R, byte G, byte B);

    private static readonly RgbaColor BirdWhite = new(255, 255, 255);      // #FFFFFF
    private static readonly RgbaColor BirdDarkInk = new(24, 24, 27);       // #18181B (light macOS menu bar)
    private static readonly RgbaColor ErrorRed = new(239, 68, 68);         // #EF4444
    private static readonly RgbaColor ErrorRedLightBg = new(220, 38, 38);  // #DC2626 (higher contrast on light menu bar)
    private static readonly RgbaColor UnreadOrange = new(251, 140, 0);     // #FB8C00

    /// <summary>
    /// Renders the system tray icon as straight RGBA32 pixels: a full-width right-facing origami bird
    /// on a transparent canvas without strokes (white normally, red on error), plus an optional
    /// bottom-right unread dot (orange for 1–9, red for 10+, absent for 0) independent of errors.
    /// </summary>
    public static byte[] RenderTrayRgba(int totalUnread, bool hasErrors, bool isChecking = false, int size = 32) =>
        RenderTrayRgba(totalUnread, hasErrors, isChecking, size, darkInk: false);

    /// <summary>
    /// Renders the tray/menu-bar bird icon with selectable light or dark bird ink for adaptive
    /// dark/light surfaces such as the macOS menu bar while preserving unread/error semantics.
    /// </summary>
    public static byte[] RenderTrayRgba(int totalUnread, bool hasErrors, bool isChecking, int size, bool darkInk)
    {
        var px = Math.Clamp(size, 16, 64);
        var frame = ResolveTrayFrame(px);
        var mask = ReadTrayMask(frame);

        var birdColor = hasErrors
            ? (darkInk ? ErrorRedLightBg : ErrorRed)
            : (darkInk ? BirdDarkInk : BirdWhite);
        var pixels = new byte[px * px * 4];

        for (var y = 0; y < px; y++)
        {
            for (var x = 0; x < px; x++)
            {
                var alpha = px == frame
                    ? mask[y * frame + x]
                    : SampleMaskBilinear(mask, frame, px, x, y);

                if (alpha == 0)
                {
                    continue;
                }

                if (isChecking && !hasErrors)
                {
                    alpha = (byte)(alpha * 3 / 4);
                }

                var dst = (y * px + x) * 4;
                pixels[dst] = birdColor.R;
                pixels[dst + 1] = birdColor.G;
                pixels[dst + 2] = birdColor.B;
                pixels[dst + 3] = alpha;
            }
        }

        if (totalUnread > 0)
        {
            var dotColor = totalUnread >= HighUnreadDotThreshold
                ? (darkInk ? ErrorRedLightBg : ErrorRed)
                : UnreadOrange;
            var radius = px * 0.17f;
            var center = px - radius - 0.25f;
            FillCircle(pixels, px, center, center, radius, dotColor);
        }

        return pixels;
    }

    /// <summary>
    /// Renders a monochrome black-ink alpha mask suitable for macOS NSImage template rendering
    /// when the menu bar icon is in the neutral idle state.
    /// </summary>
    public static byte[] RenderTemplateMaskRgba(int size = 36)
    {
        var px = Math.Clamp(size, 16, 64);
        var frame = ResolveTrayFrame(px);
        var mask = ReadTrayMask(frame);
        var pixels = new byte[px * px * 4];

        for (var y = 0; y < px; y++)
        {
            for (var x = 0; x < px; x++)
            {
                var alpha = px == frame
                    ? mask[y * frame + x]
                    : SampleMaskBilinear(mask, frame, px, x, y);
                if (alpha == 0)
                {
                    continue;
                }

                var dst = (y * px + x) * 4;
                pixels[dst] = 0;
                pixels[dst + 1] = 0;
                pixels[dst + 2] = 0;
                pixels[dst + 3] = alpha;
            }
        }

        return pixels;
    }

    /// <summary>
    /// Reads the pre-rendered 48x48 application window/notification icon (straight RGBA32).
    /// </summary>
    public static byte[] ReadAppIconRgba()
    {
        using var stream = typeof(BirdIcon).Assembly.GetManifestResourceStream($"Icons.Bird.{AppIconSize}.rgba")
            ?? throw new InvalidOperationException($"Embedded app icon 'Icons.Bird.{AppIconSize}.rgba' was not found.");
        var pixels = new byte[AppIconSize * AppIconSize * 4];
        stream.ReadExactly(pixels);
        return pixels;
    }

    private static int ResolveTrayFrame(int size)
    {
        foreach (var candidate in TraySizes)
        {
            if (candidate >= size)
            {
                return candidate;
            }
        }

        return 64;
    }

    private static byte[] ReadTrayMask(int frame)
    {
        using var stream = typeof(BirdIcon).Assembly.GetManifestResourceStream($"Icons.Tray.{frame}.alpha")
            ?? throw new InvalidOperationException($"Embedded tray icon mask 'Icons.Tray.{frame}.alpha' was not found.");
        var mask = new byte[frame * frame];
        stream.ReadExactly(mask);
        return mask;
    }

    private static byte SampleMaskBilinear(byte[] mask, int frame, int size, int x, int y)
    {
        var sx = (x + 0.5f) * frame / size - 0.5f;
        var sy = (y + 0.5f) * frame / size - 0.5f;

        var x0 = Math.Clamp((int)MathF.Floor(sx), 0, frame - 1);
        var y0 = Math.Clamp((int)MathF.Floor(sy), 0, frame - 1);
        var x1 = Math.Min(x0 + 1, frame - 1);
        var y1 = Math.Min(y0 + 1, frame - 1);

        var fx = Math.Clamp(sx - x0, 0f, 1f);
        var fy = Math.Clamp(sy - y0, 0f, 1f);

        var top = mask[y0 * frame + x0] * (1f - fx) + mask[y0 * frame + x1] * fx;
        var bottom = mask[y1 * frame + x0] * (1f - fx) + mask[y1 * frame + x1] * fx;
        return (byte)Math.Clamp((int)MathF.Round(top * (1f - fy) + bottom * fy), 0, 255);
    }

    private static void FillCircle(byte[] rgba, int size, float cx, float cy, float radius, RgbaColor color)
    {
        var minX = Math.Max(0, (int)MathF.Floor(cx - radius - 1f));
        var maxX = Math.Min(size - 1, (int)MathF.Ceiling(cx + radius + 1f));
        var minY = Math.Max(0, (int)MathF.Floor(cy - radius - 1f));
        var maxY = Math.Min(size - 1, (int)MathF.Ceiling(cy + radius + 1f));

        for (var y = minY; y <= maxY; y++)
        {
            var dy = y + 0.5f - cy;
            for (var x = minX; x <= maxX; x++)
            {
                var dx = x + 0.5f - cx;
                var d = MathF.Sqrt(dx * dx + dy * dy) - radius;
                var coverage = Math.Clamp(0.5f - d, 0f, 1f);
                if (coverage > 0f)
                {
                    var i = (y * size + x) * 4;
                    rgba[i] = color.R;
                    rgba[i + 1] = color.G;
                    rgba[i + 2] = color.B;
                    rgba[i + 3] = (byte)MathF.Round(coverage * 255f);
                }
            }
        }
    }
}
