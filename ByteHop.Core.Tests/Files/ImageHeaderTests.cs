using ByteHop.Core.Files;
using Xunit;

namespace ByteHop.Core.Tests.Files;

public class ImageHeaderTests
{
    [Theory]
    [InlineData(ImageFormat.Png)]
    [InlineData(ImageFormat.Jpeg)]
    [InlineData(ImageFormat.Gif)]
    [InlineData(ImageFormat.Bmp)]
    [InlineData(ImageFormat.WebP)]
    public void Format_and_size_come_from_the_first_bytes(ImageFormat format)
    {
        var data = format switch
        {
            ImageFormat.Png => TestImages.Png(1920, 1080),
            ImageFormat.Jpeg => TestImages.Jpeg(1920, 1080),
            ImageFormat.Gif => TestImages.Gif(1920, 1080),
            ImageFormat.Bmp => TestImages.Bmp(1920, 1080),
            _ => TestImages.WebP(1920, 1080),
        };

        Assert.Equal(new ImageHeader(format, 1920, 1080), ImageHeader.Read(data));
        Assert.True(ImageHeader.Read(data)!.Value.IsSafeToDecode);
    }

    [Fact]
    public void Too_many_pixels_or_a_strip_much_higher_than_wide_are_not_decoded()
    {
        Assert.False(ImageHeader.Read(TestImages.Png(60_000, 60_000))!.Value.IsSafeToDecode);
        Assert.False(ImageHeader.Read(TestImages.Jpeg(10, 65_000))!.Value.IsSafeToDecode);
        Assert.True(ImageHeader.Read(TestImages.Jpeg(8160, 6120))!.Value.IsSafeToDecode); // 50 MP camera
        Assert.True(ImageHeader.Read(TestImages.Png(20_000, 1_000))!.Value.IsSafeToDecode); // wide panorama
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0xFF, 0xD8 })]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 0x00, 0xFF })] // segment longer than the data
    [InlineData(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' })]
    [InlineData(new byte[] { (byte)'h', (byte)'e', (byte)'l', (byte)'l', (byte)'o' })]
    public void Broken_or_other_data_has_no_header(byte[] data)
    {
        Assert.Null(ImageHeader.Read(data));
    }

    [Fact]
    public void A_size_of_zero_is_no_image()
    {
        Assert.Null(ImageHeader.Read(TestImages.Png(0, 100)));
        Assert.Null(ImageHeader.Read(TestImages.Png(-5, 100)));
    }

    [Fact]
    public void Small_png_check_for_previews_from_the_other_device()
    {
        Assert.True(ImageHeader.IsSmallPng(TestImages.Png(72, 72), 256));
        Assert.False(ImageHeader.IsSmallPng(TestImages.Png(30_000, 30_000), 256));
        Assert.False(ImageHeader.IsSmallPng(TestImages.Jpeg(72, 72), 256));
        Assert.False(ImageHeader.IsSmallPng([], 256));
    }
}
