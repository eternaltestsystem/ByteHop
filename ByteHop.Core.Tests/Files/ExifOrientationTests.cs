using System;
using System.IO;
using ByteHop.Core.Files;
using Xunit;

namespace ByteHop.Core.Tests.Files;

public class ExifOrientationTests
{
    /// <summary>The start of a JPEG with an EXIF segment holding only the orientation.</summary>
    private static byte[] JpegWithOrientation(int orientation, bool littleEndian)
    {
        var tiff = new MemoryStream();
        void U16(int v) { if (littleEndian) { tiff.WriteByte((byte)v); tiff.WriteByte((byte)(v >> 8)); } else { tiff.WriteByte((byte)(v >> 8)); tiff.WriteByte((byte)v); } }
        void U32(int v) { if (littleEndian) { U16(v & 0xFFFF); U16(v >> 16); } else { U16(v >> 16); U16(v & 0xFFFF); } }
        tiff.Write(littleEndian ? "II"u8 : "MM"u8);
        U16(42);
        U32(8);          // first IFD right after the header
        U16(2);          // two entries
        U16(0x010F); U16(2); U32(4); U32(0x41424300); // Make, not of interest
        U16(0x0112); U16(3); U32(1); U16(orientation); U16(0);
        U32(0);

        var exif = new MemoryStream();
        exif.Write("Exif\0\0"u8);
        exif.Write(tiff.ToArray());
        var segment = exif.ToArray();

        var jpeg = new MemoryStream();
        jpeg.Write([0xFF, 0xD8]);
        jpeg.Write([0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00]); // an APP0 segment before it
        jpeg.Write([0xFF, 0xE1, (byte)((segment.Length + 2) >> 8), (byte)(segment.Length + 2)]);
        jpeg.Write(segment);
        jpeg.Write([0xFF, 0xDA, 0x00, 0x02]);
        return jpeg.ToArray();
    }

    [Theory]
    [InlineData(6, true)]
    [InlineData(8, false)]
    [InlineData(3, true)]
    public void Reads_the_orientation_in_both_byte_orders(int orientation, bool littleEndian)
    {
        var stream = new MemoryStream(JpegWithOrientation(orientation, littleEndian)) { Position = 0 };

        Assert.Equal(orientation, ExifOrientation.Read(stream));
        Assert.Equal(0, stream.Position); // the decoder reads the image from the start afterwards
    }

    [Fact]
    public void Files_without_exif_are_upright()
    {
        Assert.Equal(ExifOrientation.Normal, ExifOrientation.Read([0x89, 0x50, 0x4E, 0x47]));
        Assert.Equal(ExifOrientation.Normal, ExifOrientation.Read([0xFF, 0xD8, 0xFF, 0xDA, 0x00, 0x02]));
        Assert.Equal(ExifOrientation.Normal, ExifOrientation.Read(ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void A_damaged_segment_does_not_throw()
    {
        var data = JpegWithOrientation(6, true);
        Assert.Equal(ExifOrientation.Normal, ExifOrientation.Read(data.AsSpan(0, 20)));
    }

    // Pixels of a 2 × 2 image, rows from the top:  a b
    //                                              c d
    [Theory]
    [InlineData(1, "abcd")]
    [InlineData(2, "badc")]
    [InlineData(3, "dcba")]
    [InlineData(4, "cdab")]
    [InlineData(5, "acbd")]
    [InlineData(6, "cadb")] // turned 90° clockwise
    [InlineData(7, "dbca")]
    [InlineData(8, "bdac")] // turned 90° anticlockwise
    public void Turns_a_square_upright(int orientation, string expected)
    {
        var turned = ExifOrientation.Apply("abcd".ToCharArray(), 2, orientation);

        Assert.Equal(expected, new string(turned));
    }
}

public class ShrinkTests
{
    [Fact]
    public void Averages_blocks_channel_by_channel()
    {
        // 4 × 4 with four 2 × 2 blocks; the top left block mixes black and white.
        uint black = 0xFF000000, white = 0xFFFFFFFF, red = 0xFF0000FF;
        uint[] pixels =
        [
            black, white, red, red,
            white, black, red, red,
            red, red, red, red,
            red, red, red, red,
        ];

        var shrunk = ExifOrientation.Shrink(pixels, 4, 2);

        Assert.Equal([0xFF7F7F7Fu, red, red, red], shrunk);
    }

    [Fact]
    public void Small_images_stay_as_they_are()
    {
        uint[] pixels = [1, 2, 3, 4];
        Assert.Same(pixels, ExifOrientation.Shrink(pixels, 2, 72));
    }
}
