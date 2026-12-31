using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using ByteHop.Core.Files;

namespace ByteHop.Services;

/// <summary>
/// Makes small square previews with Avalonia's image decoding: decoded at reduced size, cut to a square
/// from the middle, shrunk and turned upright as the photo's EXIF data says.
/// </summary>
public sealed class AvaloniaThumbnailMaker : IThumbnailMaker
{
    public Task<byte[]?> MakeAsync(Stream image, int edge, CancellationToken cancellationToken) =>
        Task.Run(() => Make(image, edge), cancellationToken);

    private static byte[]? Make(Stream image, int edge)
    {
        using var copy = new MemoryStream();
        image.CopyTo(copy);
        copy.Position = 0;
        var orientation = ExifOrientation.Read(copy);

        // Twice the edge, so the short side of a landscape photo still covers the square.
        using var decoded = Bitmap.DecodeToWidth(copy, edge * 2, BitmapInterpolationMode.MediumQuality);
        var format = decoded.Format ?? PixelFormat.Bgra8888;
        if (format.BitsPerPixel != 32)
        {
            return null;
        }

        var alpha = decoded.AlphaFormat ?? AlphaFormat.Premul;
        var (width, height) = (decoded.PixelSize.Width, decoded.PixelSize.Height);
        var side = Math.Min(width, height);
        if (side < 1)
        {
            return null;
        }

        var square = CopyPixels(decoded, new PixelRect((width - side) / 2, (height - side) / 2, side, side));
        var size = Math.Min(side, edge);
        var upright = ExifOrientation.Apply(ExifOrientation.Shrink(square, side, size), size, orientation);
        using var result = ToBitmap(upright, size, format, alpha);

        using var png = new MemoryStream();
        result.Save(png, new PngBitmapEncoderOptions());
        return png.ToArray();
    }

    private static uint[] CopyPixels(Bitmap bitmap, PixelRect rect)
    {
        var pixels = new uint[rect.Width * rect.Height];
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            bitmap.CopyPixels(rect, handle.AddrOfPinnedObject(), pixels.Length * 4, rect.Width * 4);
        }
        finally
        {
            handle.Free();
        }

        return pixels;
    }

    private static WriteableBitmap ToBitmap(uint[] pixels, int side, PixelFormat format, AlphaFormat alpha)
    {
        var bitmap = new WriteableBitmap(new PixelSize(side, side), new Vector(96, 96), format, alpha);
        using var buffer = bitmap.Lock();
        var row = new int[side];
        for (var y = 0; y < side; y++)
        {
            Buffer.BlockCopy(pixels, y * side * 4, row, 0, side * 4);
            Marshal.Copy(row, 0, buffer.Address + y * buffer.RowBytes, side);
        }

        return bitmap;
    }
}
