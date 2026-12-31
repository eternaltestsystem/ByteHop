using System;
using System.Buffers.Binary;
using System.IO;

namespace ByteHop.Core.Files;

/// <summary>The formats <see cref="ImageHeader"/> reads.</summary>
public enum ImageFormat
{
    Png,
    Jpeg,
    Gif,
    Bmp,
    WebP,
}

/// <summary>
/// Format and size of an image, read from its first bytes without decoding it. A few kilobytes can claim
/// a picture of billions of pixels, and decoding that would take the memory of the whole device; so the
/// size is checked before anything is decoded.
/// </summary>
public readonly record struct ImageHeader(ImageFormat Format, int Width, int Height)
{
    /// <summary>Enough for every header read here, also with large EXIF data in front of a JPEG frame.</summary>
    public const int BytesNeeded = 256 * 1024;

    /// <summary>Most pixels a preview is made from: a 50-megapixel photo still gets one.</summary>
    public const long MaxSourcePixels = 50_000_000;

    /// <summary>
    /// How many times higher than wide a source may be. Previews are decoded to a fixed width, so a picture
    /// much higher than wide would come out as a huge strip.
    /// </summary>
    public const int MaxHeightPerWidth = 32;

    /// <summary>True if a preview may be made from this image: not too many pixels, not an endless strip.</summary>
    public bool IsSafeToDecode =>
        Width > 0 && Height > 0 && (long)Width * Height <= MaxSourcePixels && Height <= (long)Width * MaxHeightPerWidth;

    /// <summary>
    /// True for a PNG no larger than <paramref name="maxEdge"/> on each side: what a preview from the other device
    /// must be before it is decoded here.
    /// </summary>
    public static bool IsSmallPng(ReadOnlySpan<byte> data, int maxEdge) =>
        Read(data) is { Format: ImageFormat.Png } header && header.Width <= maxEdge && header.Height <= maxEdge;

    /// <summary>Reads the header from the start of <paramref name="stream"/> and goes back to where it was.</summary>
    public static ImageHeader? Read(Stream stream)
    {
        var start = stream.Position;
        var buffer = new byte[BytesNeeded];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = stream.Read(buffer, length, buffer.Length - length);
            if (read == 0)
            {
                break;
            }

            length += read;
        }

        stream.Position = start;
        return Read(buffer.AsSpan(0, length));
    }

    /// <summary>Format and size, or <c>null</c> for anything else or a broken header.</summary>
    public static ImageHeader? Read(ReadOnlySpan<byte> data)
    {
        try
        {
            if (data.Length >= 24 && data[..8].SequenceEqual(PngSignature) && data.Slice(12, 4).SequenceEqual("IHDR"u8))
            {
                return Checked(ImageFormat.Png, BinaryPrimitives.ReadUInt32BigEndian(data[16..]),
                    BinaryPrimitives.ReadUInt32BigEndian(data[20..]));
            }

            if (data.Length >= 10 && (data[..6].SequenceEqual("GIF87a"u8) || data[..6].SequenceEqual("GIF89a"u8)))
            {
                return Checked(ImageFormat.Gif, BinaryPrimitives.ReadUInt16LittleEndian(data[6..]),
                    BinaryPrimitives.ReadUInt16LittleEndian(data[8..]));
            }

            if (data.Length >= 26 && data[0] == 'B' && data[1] == 'M')
            {
                // BITMAPINFOHEADER and later: signed sizes, a negative height means top-down rows.
                var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data[14..]);
                return headerSize >= 40
                    ? Checked(ImageFormat.Bmp, (uint)Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(data[18..])),
                        (uint)Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(data[22..])))
                    : Checked(ImageFormat.Bmp, BinaryPrimitives.ReadUInt16LittleEndian(data[18..]),
                        BinaryPrimitives.ReadUInt16LittleEndian(data[20..]));
            }

            if (data.Length >= 30 && data[..4].SequenceEqual("RIFF"u8) && data.Slice(8, 4).SequenceEqual("WEBP"u8))
            {
                return ReadWebP(data);
            }

            if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
            {
                return ReadJpeg(data);
            }
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            // A header cut off in the middle.
        }

        return null;
    }

    private static ReadOnlySpan<byte> PngSignature => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    private static ImageHeader? ReadWebP(ReadOnlySpan<byte> data)
    {
        var chunk = data.Slice(12, 4);
        if (chunk.SequenceEqual("VP8X"u8))
        {
            var width = 1 + (data[24] | (data[25] << 8) | (data[26] << 16));
            var height = 1 + (data[27] | (data[28] << 8) | (data[29] << 16));
            return Checked(ImageFormat.WebP, (uint)width, (uint)height);
        }

        if (chunk.SequenceEqual("VP8L"u8) && data[20] == 0x2F)
        {
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[21..]);
            return Checked(ImageFormat.WebP, (bits & 0x3FFF) + 1, ((bits >> 14) & 0x3FFF) + 1);
        }

        if (chunk.SequenceEqual("VP8 "u8) && data[23] == 0x9D && data[24] == 0x01 && data[25] == 0x2A)
        {
            return Checked(ImageFormat.WebP, BinaryPrimitives.ReadUInt16LittleEndian(data[26..]) & 0x3FFFu,
                BinaryPrimitives.ReadUInt16LittleEndian(data[28..]) & 0x3FFFu);
        }

        return null;
    }

    /// <summary>Walks the segments up to the first frame header (SOF), which holds the size.</summary>
    private static ImageHeader? ReadJpeg(ReadOnlySpan<byte> data)
    {
        var offset = 2;
        while (offset + 4 <= data.Length)
        {
            if (data[offset] != 0xFF)
            {
                return null;
            }

            var marker = data[offset + 1];
            if (marker == 0xFF)
            {
                offset++; // padding
                continue;
            }

            if (marker is 0xD8 or 0x01 or (>= 0xD0 and <= 0xD7))
            {
                offset += 2; // markers without a length
                continue;
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 2)..]);
            if (length < 2)
            {
                return null;
            }

            var isFrame = marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC);
            if (isFrame)
            {
                return offset + 9 <= data.Length
                    ? Checked(ImageFormat.Jpeg, BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 7)..]),
                        BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 5)..]))
                    : null;
            }

            if (marker is 0xD9 or 0xDA)
            {
                return null; // image data or the end before any frame header
            }

            offset += 2 + length;
        }

        return null;
    }

    private static ImageHeader? Checked(ImageFormat format, uint width, uint height) =>
        width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue
            ? new ImageHeader(format, (int)width, (int)height)
            : null;
}
