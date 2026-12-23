using System.Buffers.Binary;
using System.IO.Compression;

namespace MailChecker.Linux.UI;

/// <summary>
/// Pure-C# anti-aliased RGBA32/ARGB32/PNG renderer for Linux system tray icons,
/// StatusNotifierItem IconPixmap, DBusMenu provider indicators, and GTK window icons.
/// </summary>
public static class LinuxIconRenderer
{
    private readonly record struct RgbaColor(byte R, byte G, byte B, byte A = 255);

    private static readonly RgbaColor PrimaryLight = new(250, 250, 250);       // #FAFAFA
    private static readonly RgbaColor EnvelopeIdle = new(228, 228, 231);       // #E4E4E7
    private static readonly RgbaColor SurfaceDark = new(24, 24, 27);           // #18181B
    private static readonly RgbaColor SurfaceHoverDark = new(39, 39, 42);      // #27272A
    private static readonly RgbaColor BorderHoverDark = new(82, 82, 91);       // #52525B
    private static readonly RgbaColor CheckingBlue = new(59, 130, 246);        // #3B82F6
    private static readonly RgbaColor UnreadRed = new(220, 38, 38);            // #DC2626
    private static readonly RgbaColor WarningAmber = new(245, 158, 11);        // #F59E0B
    private static readonly RgbaColor WarningFg = new(9, 9, 11);               // #09090B

    // Crisp 5x7 bold bitmap glyphs for tray unread badges (0-9, +, !).
    private static readonly Dictionary<char, byte[]> Glyphs5x7 = new()
    {
        ['0'] = [0b01110, 0b11011, 0b11011, 0b11011, 0b11011, 0b11011, 0b01110],
        ['1'] = [0b00110, 0b01110, 0b11110, 0b00110, 0b00110, 0b00110, 0b11111],
        ['2'] = [0b01110, 0b11011, 0b00011, 0b00110, 0b01100, 0b11000, 0b11111],
        ['3'] = [0b11110, 0b00011, 0b00011, 0b01110, 0b00011, 0b00011, 0b11110],
        ['4'] = [0b00110, 0b01110, 0b11010, 0b11010, 0b11111, 0b00010, 0b00010],
        ['5'] = [0b11111, 0b11000, 0b11110, 0b00011, 0b00011, 0b11011, 0b01110],
        ['6'] = [0b01110, 0b11000, 0b11110, 0b11011, 0b11011, 0b11011, 0b01110],
        ['7'] = [0b11111, 0b00011, 0b00110, 0b01100, 0b01100, 0b01100, 0b01100],
        ['8'] = [0b01110, 0b11011, 0b11011, 0b01110, 0b11011, 0b11011, 0b01110],
        ['9'] = [0b01110, 0b11011, 0b11011, 0b01111, 0b00011, 0b00011, 0b01110],
        ['+'] = [0b00000, 0b00100, 0b00100, 0b11111, 0b00100, 0b00100, 0b00000],
        ['!'] = [0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b00000, 0b00100]
    };

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static byte[] RenderTrayIconRgba(int totalUnread, bool hasErrors, bool isChecking, int size = 32)
    {
        var px = Math.Clamp(size, 16, 64);
        var canvas = new byte[px * px * 4];

        var envLeft = px * 0.06f;
        var envTop = px * 0.14f;
        var envWidth = px * 0.88f;
        var envHeight = px * 0.68f;
        var envRadius = Math.Max(2f, envWidth * 0.10f);
        var strokeWidth = Math.Max(1.5f, envWidth * 0.085f);

        var fillColor = totalUnread > 0 ? PrimaryLight : EnvelopeIdle;
        var strokeColor = hasErrors ? WarningAmber : (isChecking ? CheckingBlue : SurfaceDark);

        FillRoundedRect(canvas, px, px, envLeft, envTop, envWidth, envHeight, envRadius, fillColor);
        StrokeRoundedRect(canvas, px, px, envLeft, envTop, envWidth, envHeight, envRadius, strokeWidth, strokeColor);

        var flapInset = strokeWidth * 0.65f;
        var midX = envLeft + envWidth * 0.5f;
        var midY = envTop + envHeight * 0.56f;
        DrawSegment(canvas, px, px, envLeft + flapInset, envTop + flapInset, midX, midY, strokeWidth, strokeColor);
        DrawSegment(canvas, px, px, midX, midY, envLeft + envWidth - flapInset, envTop + flapInset, strokeWidth, strokeColor);

        if (totalUnread > 0)
        {
            var badgeText = totalUnread > 99 ? "99+" : totalUnread.ToString();
            DrawUnreadBadge(canvas, px, badgeText);
        }
        else if (hasErrors)
        {
            var d = px * 0.42f;
            var cx = px - d * 0.5f - 1f;
            var cy = px - d * 0.5f - 1f;
            var r = d * 0.5f;
            FillCircle(canvas, px, px, cx, cy, r, WarningAmber);
            StrokeCircle(canvas, px, px, cx, cy, r, Math.Max(1.1f, px * 0.05f), SurfaceDark);
        }

        return canvas;
    }

    public static byte[] RenderAppIconRgba(int size = 48)
    {
        var px = Math.Clamp(size, 16, 128);
        var canvas = new byte[px * px * 4];
        var scale = px / 48f;

        FillRoundedRect(canvas, px, px, 2.5f * scale, 2.5f * scale, 43f * scale, 43f * scale, 10f * scale, SurfaceHoverDark);
        StrokeRoundedRect(canvas, px, px, 2.5f * scale, 2.5f * scale, 43f * scale, 43f * scale, 10f * scale, 1.5f * scale, BorderHoverDark);

        var envLeft = 10.5f * scale;
        var envTop = 14.5f * scale;
        var envWidth = 27f * scale;
        var envHeight = 19f * scale;
        var stroke = Math.Max(1.6f, 2.4f * scale);

        StrokeRoundedRect(canvas, px, px, envLeft, envTop, envWidth, envHeight, 3f * scale, stroke, PrimaryLight);
        DrawSegment(canvas, px, px, envLeft + 2f * scale, envTop + 2f * scale, envLeft + envWidth * 0.5f, envTop + envHeight * 0.56f, stroke, PrimaryLight);
        DrawSegment(canvas, px, px, envLeft + envWidth * 0.5f, envTop + envHeight * 0.56f, envLeft + envWidth - 2f * scale, envTop + 2f * scale, stroke, PrimaryLight);

        return canvas;
    }

    public static byte[] RenderMenuDotRgba(string? accentHex, bool enabled, bool isError, int size = 16)
    {
        var px = Math.Clamp(size, 10, 64);
        var canvas = new byte[px * px * 4];
        var center = px * 0.5f;

        if (isError)
        {
            var r = px * 0.36f;
            FillCircle(canvas, px, px, center, center, r, WarningAmber);
            var barStroke = Math.Max(1.2f, px * 0.095f);
            DrawSegment(canvas, px, px, center, px * 0.31f, center, px * 0.54f, barStroke, WarningFg);
            FillCircle(canvas, px, px, center, px * 0.68f, Math.Max(0.9f, px * 0.065f), WarningFg);
        }
        else
        {
            var color = ResolveProviderDotColor(accentHex, enabled);
            FillCircle(canvas, px, px, center, center, px * 0.26f, color);
        }

        return canvas;
    }

    /// <summary>
    /// Converts RGBA32 pixel bytes to big-endian (network byte order) ARGB32 required by
    /// org.kde.StatusNotifierItem.IconPixmap (a(iiay)).
    /// </summary>
    public static byte[] RgbaToArgbNetworkOrder(byte[] rgba)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        if (rgba.Length % 4 != 0)
        {
            throw new ArgumentException("RGBA byte buffer length must be a multiple of 4.", nameof(rgba));
        }

        var argb = new byte[rgba.Length];
        for (var i = 0; i < rgba.Length; i += 4)
        {
            argb[i] = rgba[i + 3];     // A
            argb[i + 1] = rgba[i];     // R
            argb[i + 2] = rgba[i + 1]; // G
            argb[i + 3] = rgba[i + 2]; // B
        }

        return argb;
    }

    /// <summary>
    /// Encodes an RGBA32 pixel buffer into a standard PNG byte array (used for com.canonical.dbusmenu icon-data).
    /// </summary>
    public static byte[] EncodePng(byte[] rgba, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(rgba);
        if (width <= 0 || height <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(width), "Image dimensions must be positive.");
        }

        if (rgba.Length < checked(width * height * 4))
        {
            throw new ArgumentException("RGBA buffer is too small for the specified dimensions.", nameof(rgba));
        }

        using var ms = new MemoryStream(width * height * 2 + 128);
        // PNG signature
        ms.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        // IHDR: width, height, bitDepth=8, colorType=6 (RGBA), compression=0, filter=0, interlace=0
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(0, 4), width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4, 4), height);
        ihdr[8] = 8;
        ihdr[9] = 6;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WritePngChunk(ms, "IHDR", ihdr);

        // IDAT: zlib-compressed scanlines with filter byte 0 per row
        byte[] compressed;
        using (var zlibOut = new MemoryStream())
        {
            using (var zlib = new ZLibStream(zlibOut, CompressionLevel.Fastest, leaveOpen: true))
            {
                var rowStride = width * 4;
                for (var y = 0; y < height; y++)
                {
                    zlib.WriteByte(0); // filter type None
                    zlib.Write(rgba, y * rowStride, rowStride);
                }
            }

            compressed = zlibOut.ToArray();
        }

        WritePngChunk(ms, "IDAT", compressed);
        WritePngChunk(ms, "IEND", Array.Empty<byte>());
        return ms.ToArray();
    }

    private static void DrawUnreadBadge(byte[] canvas, int size, string text)
    {
        var badgeH = size * 0.58f;
        var badgeW = text.Length switch
        {
            1 => size * 0.58f,
            2 => size * 0.74f,
            _ => size * 0.92f
        };

        var x = size - badgeW - 0.5f;
        var y = size - badgeH - 0.5f;
        var radius = badgeH * 0.5f;

        FillRoundedRect(canvas, size, size, x, y, badgeW, badgeH, radius, UnreadRed);
        StrokeRoundedRect(canvas, size, size, x, y, badgeW, badgeH, radius, Math.Max(1.0f, size * 0.045f), PrimaryLight);

        DrawBadgeDigits(canvas, size, x, y, badgeW, badgeH, text, PrimaryLight);
    }

    private static void DrawBadgeDigits(
        byte[] canvas,
        int size,
        float rectX,
        float rectY,
        float rectW,
        float rectH,
        string text,
        RgbaColor color)
    {
        var glyphCount = text.Length;
        var maxGlyphHeight = rectH * 0.62f;
        var availableW = rectW * 0.78f;

        var pixelScaleY = maxGlyphHeight / 7f;
        var gapUnits = 1f;
        var totalUnitsW = glyphCount * 5f + Math.Max(0, glyphCount - 1) * gapUnits;
        var pixelScaleX = availableW / totalUnitsW;
        var cell = Math.Max(0.75f, Math.Min(pixelScaleX, pixelScaleY));

        var drawW = totalUnitsW * cell;
        var drawH = 7f * cell;
        var startX = rectX + (rectW - drawW) * 0.5f;
        var startY = rectY + (rectH - drawH) * 0.5f;

        for (var i = 0; i < glyphCount; i++)
        {
            if (!Glyphs5x7.TryGetValue(text[i], out var rows))
            {
                continue;
            }

            var gx = startX + i * (5f + gapUnits) * cell;
            for (var r = 0; r < 7; r++)
            {
                var bits = rows[r];
                for (var c = 0; c < 5; c++)
                {
                    if ((bits & (1 << (4 - c))) == 0)
                    {
                        continue;
                    }

                    FillBoxCoverage(canvas, size, size, gx + c * cell, startY + r * cell, cell, cell, color);
                }
            }
        }
    }

    private static RgbaColor ResolveProviderDotColor(string? accentHex, bool enabled)
    {
        if (!enabled)
        {
            return BorderHoverDark;
        }

        if (!TryParseHexColor(accentHex, out var color))
        {
            color = new RgbaColor(161, 161, 170);
        }

        var luminance = (0.2126 * color.R + 0.7152 * color.G + 0.0722 * color.B) / 255.0;
        if (luminance < 0.36)
        {
            return new RgbaColor(
                (byte)Math.Min(255, (int)Math.Round(color.R + (255 - color.R) * 0.32)),
                (byte)Math.Min(255, (int)Math.Round(color.G + (255 - color.G) * 0.32)),
                (byte)Math.Min(255, (int)Math.Round(color.B + (255 - color.B) * 0.32)));
        }

        return color;
    }

    private static bool TryParseHexColor(string? hex, out RgbaColor color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex))
        {
            return false;
        }

        var s = hex.Trim();
        if (s.StartsWith('#'))
        {
            s = s[1..];
        }

        if (s.Length != 6 ||
            !byte.TryParse(s.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber, null, out var r) ||
            !byte.TryParse(s.AsSpan(2, 2), System.Globalization.NumberStyles.HexNumber, null, out var g) ||
            !byte.TryParse(s.AsSpan(4, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
        {
            return false;
        }

        color = new RgbaColor(r, g, b);
        return true;
    }

    private static void FillRoundedRect(
        byte[] canvas, int w, int h,
        float x, float y, float rw, float rh, float radius,
        RgbaColor color)
    {
        var cx = x + rw * 0.5f;
        var cy = y + rh * 0.5f;
        var hx = rw * 0.5f;
        var hy = rh * 0.5f;
        var r = Math.Min(radius, Math.Min(hx, hy));

        var minX = Math.Max(0, (int)Math.Floor(x - 1));
        var maxX = Math.Min(w - 1, (int)Math.Ceiling(x + rw + 1));
        var minY = Math.Max(0, (int)Math.Floor(y - 1));
        var maxY = Math.Min(h - 1, (int)Math.Ceiling(y + rh + 1));

        for (var py = minY; py <= maxY; py++)
        {
            for (var px = minX; px <= maxX; px++)
            {
                var d = SignedDistanceRoundedRect(px + 0.5f - cx, py + 0.5f - cy, hx, hy, r);
                var alpha = Math.Clamp(0.5f - d, 0f, 1f);
                if (alpha > 0f)
                {
                    BlendPixel(canvas, w, px, py, color, alpha);
                }
            }
        }
    }

    private static void StrokeRoundedRect(
        byte[] canvas, int w, int h,
        float x, float y, float rw, float rh, float radius, float thickness,
        RgbaColor color)
    {
        var cx = x + rw * 0.5f;
        var cy = y + rh * 0.5f;
        var hx = rw * 0.5f;
        var hy = rh * 0.5f;
        var r = Math.Min(radius, Math.Min(hx, hy));
        var halfT = thickness * 0.5f;

        var minX = Math.Max(0, (int)Math.Floor(x - thickness - 1));
        var maxX = Math.Min(w - 1, (int)Math.Ceiling(x + rw + thickness + 1));
        var minY = Math.Max(0, (int)Math.Floor(y - thickness - 1));
        var maxY = Math.Min(h - 1, (int)Math.Ceiling(y + rh + thickness + 1));

        for (var py = minY; py <= maxY; py++)
        {
            for (var px = minX; px <= maxX; px++)
            {
                var d = Math.Abs(SignedDistanceRoundedRect(px + 0.5f - cx, py + 0.5f - cy, hx, hy, r)) - halfT;
                var alpha = Math.Clamp(0.5f - d, 0f, 1f);
                if (alpha > 0f)
                {
                    BlendPixel(canvas, w, px, py, color, alpha);
                }
            }
        }
    }

    private static void FillCircle(
        byte[] canvas, int w, int h,
        float cx, float cy, float radius,
        RgbaColor color)
    {
        var minX = Math.Max(0, (int)Math.Floor(cx - radius - 1));
        var maxX = Math.Min(w - 1, (int)Math.Ceiling(cx + radius + 1));
        var minY = Math.Max(0, (int)Math.Floor(cy - radius - 1));
        var maxY = Math.Min(h - 1, (int)Math.Ceiling(cy + radius + 1));

        for (var py = minY; py <= maxY; py++)
        {
            for (var px = minX; px <= maxX; px++)
            {
                var dx = px + 0.5f - cx;
                var dy = py + 0.5f - cy;
                var d = MathF.Sqrt(dx * dx + dy * dy) - radius;
                var alpha = Math.Clamp(0.5f - d, 0f, 1f);
                if (alpha > 0f)
                {
                    BlendPixel(canvas, w, px, py, color, alpha);
                }
            }
        }
    }

    private static void StrokeCircle(
        byte[] canvas, int w, int h,
        float cx, float cy, float radius, float thickness,
        RgbaColor color)
    {
        var halfT = thickness * 0.5f;
        var outer = radius + halfT + 1f;
        var minX = Math.Max(0, (int)Math.Floor(cx - outer));
        var maxX = Math.Min(w - 1, (int)Math.Ceiling(cx + outer));
        var minY = Math.Max(0, (int)Math.Floor(cy - outer));
        var maxY = Math.Min(h - 1, (int)Math.Ceiling(cy + outer));

        for (var py = minY; py <= maxY; py++)
        {
            for (var px = minX; px <= maxX; px++)
            {
                var dx = px + 0.5f - cx;
                var dy = py + 0.5f - cy;
                var d = MathF.Abs(MathF.Sqrt(dx * dx + dy * dy) - radius) - halfT;
                var alpha = Math.Clamp(0.5f - d, 0f, 1f);
                if (alpha > 0f)
                {
                    BlendPixel(canvas, w, px, py, color, alpha);
                }
            }
        }
    }

    private static void DrawSegment(
        byte[] canvas, int w, int h,
        float ax, float ay, float bx, float by, float thickness,
        RgbaColor color)
    {
        var halfT = thickness * 0.5f;
        var minX = Math.Max(0, (int)Math.Floor(Math.Min(ax, bx) - halfT - 1));
        var maxX = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(ax, bx) + halfT + 1));
        var minY = Math.Max(0, (int)Math.Floor(Math.Min(ay, by) - halfT - 1));
        var maxY = Math.Min(h - 1, (int)Math.Ceiling(Math.Max(ay, by) + halfT + 1));

        var abx = bx - ax;
        var aby = by - ay;
        var abLenSq = abx * abx + aby * aby;
        if (abLenSq <= 1e-6f)
        {
            return;
        }

        for (var py = minY; py <= maxY; py++)
        {
            for (var px = minX; px <= maxX; px++)
            {
                var apx = px + 0.5f - ax;
                var apy = py + 0.5f - ay;
                var t = Math.Clamp((apx * abx + apy * aby) / abLenSq, 0f, 1f);
                var dx = apx - abx * t;
                var dy = apy - aby * t;
                var d = MathF.Sqrt(dx * dx + dy * dy) - halfT;
                var alpha = Math.Clamp(0.5f - d, 0f, 1f);
                if (alpha > 0f)
                {
                    BlendPixel(canvas, w, px, py, color, alpha);
                }
            }
        }
    }

    private static void FillBoxCoverage(
        byte[] canvas, int w, int h,
        float x, float y, float bw, float bh,
        RgbaColor color)
    {
        var x1 = x + bw;
        var y1 = y + bh;
        var minX = Math.Max(0, (int)Math.Floor(x));
        var maxX = Math.Min(w - 1, (int)Math.Floor(x1));
        var minY = Math.Max(0, (int)Math.Floor(y));
        var maxY = Math.Min(h - 1, (int)Math.Floor(y1));

        for (var py = minY; py <= maxY; py++)
        {
            var covY = Math.Clamp(Math.Min(py + 1f, y1) - Math.Max(py, y), 0f, 1f);
            if (covY <= 0f)
            {
                continue;
            }

            for (var px = minX; px <= maxX; px++)
            {
                var covX = Math.Clamp(Math.Min(px + 1f, x1) - Math.Max(px, x), 0f, 1f);
                var alpha = covX * covY;
                if (alpha > 0f)
                {
                    BlendPixel(canvas, w, px, py, color, alpha);
                }
            }
        }
    }

    private static float SignedDistanceRoundedRect(float px, float py, float hx, float hy, float r)
    {
        var qx = MathF.Abs(px) - (hx - r);
        var qy = MathF.Abs(py) - (hy - r);
        var ox = MathF.Max(qx, 0f);
        var oy = MathF.Max(qy, 0f);
        return MathF.Sqrt(ox * ox + oy * oy) + MathF.Min(MathF.Max(qx, qy), 0f) - r;
    }

    private static void BlendPixel(byte[] canvas, int width, int x, int y, RgbaColor src, float coverage)
    {
        var srcA = (src.A / 255f) * coverage;
        if (srcA <= 0f)
        {
            return;
        }

        var idx = (y * width + x) * 4;
        var dstA = canvas[idx + 3] / 255f;
        var outA = srcA + dstA * (1f - srcA);
        if (outA <= 0f)
        {
            return;
        }

        var r = (src.R * srcA + canvas[idx] * dstA * (1f - srcA)) / outA;
        var g = (src.G * srcA + canvas[idx + 1] * dstA * (1f - srcA)) / outA;
        var b = (src.B * srcA + canvas[idx + 2] * dstA * (1f - srcA)) / outA;

        canvas[idx] = (byte)Math.Clamp((int)Math.Round(r), 0, 255);
        canvas[idx + 1] = (byte)Math.Clamp((int)Math.Round(g), 0, 255);
        canvas[idx + 2] = (byte)Math.Clamp((int)Math.Round(b), 0, 255);
        canvas[idx + 3] = (byte)Math.Clamp((int)Math.Round(outA * 255f), 0, 255);
    }

    private static void WritePngChunk(Stream stream, string chunkType, byte[] data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        stream.Write(lenBytes);

        Span<byte> typeBytes = stackalloc byte[4];
        for (var i = 0; i < 4; i++)
        {
            typeBytes[i] = (byte)chunkType[i];
        }

        stream.Write(typeBytes);
        if (data.Length > 0)
        {
            stream.Write(data, 0, data.Length);
        }

        var crc = ComputeCrc32(typeBytes, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> typeBytes, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFF_FFFFu;
        foreach (var b in typeBytes)
        {
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        foreach (var b in data)
        {
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFF_FFFFu;
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? (0xEDB8_8320u ^ (c >> 1)) : (c >> 1);
            }

            table[n] = c;
        }

        return table;
    }
}
