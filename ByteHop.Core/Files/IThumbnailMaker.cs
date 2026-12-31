using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ByteHop.Core.Files;

/// <summary>
/// Turns an image into a small square preview. Supplied by the user interface, which has an image
/// library; the core has none.
/// </summary>
public interface IThumbnailMaker
{
    /// <summary>A PNG of <paramref name="edge"/> × <paramref name="edge"/> pixels, or <c>null</c> if the image cannot be read.</summary>
    Task<byte[]?> MakeAsync(Stream image, int edge, CancellationToken cancellationToken);
}
