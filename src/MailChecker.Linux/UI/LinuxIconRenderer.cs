using MailChecker.Core.Icons;
using System.Buffers.Binary;
using System.IO.Compression;

namespace MailChecker.Linux.UI;

/// <summary>
/// RGBA32/ARGB32/PNG helpers for Linux system tray icons (StatusNotifierItem IconPixmap,
/// X11 GtkStatusIcon), DBusMenu provider icons, and GTK window/notification icons.
/// </summary>
public static class LinuxIconRenderer
{
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    public static byte[] RenderTrayIconRgba(int totalUnread, bool hasErrors, bool isChecking, int size = 32) =>
        BirdIcon.RenderTrayRgba(totalUnread, hasErrors, isChecking, size);

    public static byte[] RenderAppIconRgba() => BirdIcon.ReadAppIconRgba();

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
