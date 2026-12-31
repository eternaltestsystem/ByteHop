using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ByteHop.Core.Files;

/// <summary>
/// SHA-256 of a file that crosses the network in pieces, front to back. The sending device computes it
/// from what it read, the receiving one from what it wrote; at the end the two must match. The
/// encryption already stops changes on the way; this catches what happens at the ends, such as a half
/// file from before that no longer fits the source, or a disk that wrote something else.
/// </summary>
internal sealed class FileHash : IDisposable
{
    /// <summary>Length of a SHA-256 value in bytes.</summary>
    public const int Length = 32;

    private const int BufferSize = 81920;

    /// <summary>How much may wait for a missing piece before the value gives up on the order.</summary>
    private const long MaxAhead = 64L * 1024 * 1024;

    private readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    /// <summary>Pieces that came before the one in front of them; several are asked for at once.</summary>
    private readonly SortedDictionary<long, byte[]> _ahead = new();

    private long _aheadBytes;

    /// <summary>Bytes taken in so far; the next piece must start here.</summary>
    public long Position { get; private set; }

    /// <summary>
    /// False once a piece could not be put in order: it started before the last one ended, or too much came
    /// ahead of a missing piece. The value then no longer covers the file in order, and the whole file has to
    /// be read again with <see cref="OfStreamAsync"/>.
    /// </summary>
    public bool InOrder { get; private set; } = true;

    /// <summary>Takes in a piece that starts at <paramref name="offset"/> in the file; pieces may come a little out of order.</summary>
    public void Append(long offset, ReadOnlySpan<byte> data)
    {
        if (!InOrder)
        {
            return;
        }

        if (offset != Position)
        {
            if (offset < Position || _aheadBytes + data.Length > MaxAhead || !_ahead.TryAdd(offset, data.ToArray()))
            {
                InOrder = false;
                _ahead.Clear();
            }
            else
            {
                _aheadBytes += data.Length;
            }

            return;
        }

        _hash.AppendData(data);
        Position += data.Length;
        while (_ahead.Remove(Position, out var next))
        {
            _aheadBytes -= next.Length;
            _hash.AppendData(next);
            Position += next.Length;
        }
    }

    /// <summary>
    /// Takes in the first <paramref name="length"/> bytes of <paramref name="stream"/>, for a transfer
    /// that continues in the middle of the file. The stream is read from its start and then stands at
    /// <paramref name="length"/>; a shorter stream leaves the value out of order.
    /// </summary>
    public async Task AppendStartAsync(Stream stream, long length, CancellationToken cancellationToken)
    {
        stream.Seek(0, SeekOrigin.Begin);
        var buffer = new byte[BufferSize];
        var left = length;
        while (left > 0)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, left)), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                InOrder = false;
                return;
            }

            Append(Position, buffer.AsSpan(0, read));
            left -= read;
        }
    }

    /// <summary>The value over everything taken in.</summary>
    public byte[] Finish() => _hash.GetCurrentHash();

    /// <summary>The value over a whole stream, read from its start.</summary>
    public static async Task<byte[]> OfStreamAsync(Stream stream, CancellationToken cancellationToken)
    {
        stream.Seek(0, SeekOrigin.Begin);
        return await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>True if <paramref name="expected"/>, as it came from the other device, equals <paramref name="actual"/>.</summary>
    public static bool Matches(byte[]? expected, byte[] actual) =>
        expected is { Length: Length } && CryptographicOperations.FixedTimeEquals(expected, actual);

    public void Dispose() => _hash.Dispose();
}
