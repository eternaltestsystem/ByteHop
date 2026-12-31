using System;
using System.IO;

namespace ByteHop.Core.Files;

/// <summary>
/// Reads how a JPEG photo has to be turned to be upright. Phones store portrait photos lying on their
/// side and note the rotation in the EXIF data; image decoders ignore it.
/// </summary>
public static class ExifOrientation
{
    /// <summary>Upright: nothing to do.</summary>
    public const int Normal = 1;

    /// <summary>Only the start of a file is searched; EXIF data sits in the first segment.</summary>
    private const int MaxHeaderBytes = 256 * 1024;

    /// <summary>The EXIF orientation 1 to 8, or <see cref="Normal"/> when there is none or it is not a JPEG.</summary>
    public static int Read(Stream stream)
    {
        var start = stream.Position;
        try
        {
            var buffer = new byte[MaxHeaderBytes];
            var length = 0;
            int read;
            while (length < buffer.Length && (read = stream.Read(buffer, length, buffer.Length - length)) > 0)
            {
                length += read;
            }

            return Read(buffer.AsSpan(0, length));
        }
        finally
        {
            stream.Position = start;
        }
    }

    public static int Read(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
        {
            return Normal;
        }

        var position = 2;
        while (position + 4 <= data.Length && data[position] == 0xFF)
        {
            var marker = data[position + 1];
            var size = (data[position + 2] << 8) | data[position + 3];
            if (marker is 0xDA or 0xD9 || size < 2)
            {
                break; // image data starts: no EXIF before it
            }

            var segment = position + 4;
            if (marker == 0xE1 && segment + size - 2 <= data.Length && size >= 8
                && data.Slice(segment, 6).SequenceEqual("Exif\0\0"u8))
            {
                return FromTiff(data.Slice(segment + 6, size - 8));
            }

            position += 2 + size;
        }

        return Normal;
    }

    private static int FromTiff(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8)
        {
            return Normal;
        }

        var little = tiff[0] == 'I' && tiff[1] == 'I';
        if (!little && !(tiff[0] == 'M' && tiff[1] == 'M'))
        {
            return Normal;
        }

        var ifd = U32(tiff, 4, little);
        if (ifd < 8 || ifd + 2 > tiff.Length)
        {
            return Normal;
        }

        var count = U16(tiff, (int)ifd, little);
        for (var i = 0; i < count; i++)
        {
            var entry = (int)ifd + 2 + i * 12;
            if (entry + 12 > tiff.Length)
            {
                break;
            }

            if (U16(tiff, entry, little) == 0x0112)
            {
                var value = U16(tiff, entry + 8, little);
                return value is >= 1 and <= 8 ? value : Normal;
            }
        }

        return Normal;
    }

    /// <summary>
    /// Shrinks a square image of 32-bit pixels from <paramref name="side"/> to <paramref name="edge"/> pixels by
    /// averaging each block of source pixels, channel by channel.
    /// </summary>
    public static uint[] Shrink(uint[] pixels, int side, int edge)
    {
        if (side <= edge)
        {
            return pixels;
        }

        var result = new uint[edge * edge];
        for (var y = 0; y < edge; y++)
        {
            var y0 = y * side / edge;
            var y1 = Math.Max(y0 + 1, (y + 1) * side / edge);
            for (var x = 0; x < edge; x++)
            {
                var x0 = x * side / edge;
                var x1 = Math.Max(x0 + 1, (x + 1) * side / edge);
                ulong c0 = 0, c1 = 0, c2 = 0, c3 = 0;
                for (var sy = y0; sy < y1; sy++)
                {
                    for (var sx = x0; sx < x1; sx++)
                    {
                        var p = pixels[sy * side + sx];
                        c0 += p & 0xFF;
                        c1 += (p >> 8) & 0xFF;
                        c2 += (p >> 16) & 0xFF;
                        c3 += p >> 24;
                    }
                }

                var n = (ulong)((y1 - y0) * (x1 - x0));
                result[y * edge + x] = (uint)(c0 / n) | ((uint)(c1 / n) << 8) | ((uint)(c2 / n) << 16) | ((uint)(c3 / n) << 24);
            }
        }

        return result;
    }

    private static int U16(ReadOnlySpan<byte> d, int at, bool little) =>
        at + 2 > d.Length ? -1 : little ? d[at] | (d[at + 1] << 8) : (d[at] << 8) | d[at + 1];

    private static long U32(ReadOnlySpan<byte> d, int at, bool little) =>
        at + 4 > d.Length ? -1
        : little ? (long)(d[at] | ((uint)d[at + 1] << 8) | ((uint)d[at + 2] << 16) | ((uint)d[at + 3] << 24))
        : (long)(((uint)d[at] << 24) | ((uint)d[at + 1] << 16) | ((uint)d[at + 2] << 8) | d[at + 3]);

    /// <summary>
    /// Turns a square image of <paramref name="size"/> × <paramref name="size"/> pixels (one value per pixel,
    /// rows from the top) upright according to <paramref name="orientation"/>.
    /// </summary>
    public static T[] Apply<T>(T[] pixels, int size, int orientation)
    {
        if (orientation is < 2 or > 8)
        {
            return pixels;
        }

        var result = new T[pixels.Length];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var last = size - 1;
                // Where the pixel shown at (x, y) is stored in the file.
                var (sx, sy) = orientation switch
                {
                    2 => (last - x, y),
                    3 => (last - x, last - y),
                    4 => (x, last - y),
                    5 => (y, x),
                    6 => (y, last - x),
                    7 => (last - y, last - x),
                    _ => (last - y, x), // 8
                };
                result[y * size + x] = pixels[sy * size + sx];
            }
        }

        return result;
    }
}
