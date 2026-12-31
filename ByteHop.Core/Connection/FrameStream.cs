using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace ByteHop.Core.Connection;

/// <summary>
/// Splits a byte stream into frames: four bytes of length (big endian), then the frame itself.
/// </summary>
internal sealed class FrameStream : IAsyncDisposable
{
    /// <summary>
    /// Largest frame accepted: a piece of <see cref="Devices.Device.FastChunkSize"/> with its header fits.
    /// Older versions take 4 MB, so they get pieces of <see cref="Devices.Device.TransferChunkSize"/>.
    /// </summary>
    public const int MaxFrameLength = 9 * 1024 * 1024;

    /// <summary>
    /// Largest frame read before the pairing is done. Pairing messages are a few hundred bytes; anyone in the
    /// network can connect, and without this limit each connection could make this device reserve 9 MB.
    /// </summary>
    public const int PairingFrameLength = 64 * 1024;

    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public FrameStream(Stream stream)
    {
        _stream = stream;
    }

    /// <summary>Largest frame <see cref="ReadAsync"/> accepts; raised by <see cref="SecureChannel"/> once paired.</summary>
    public int MaxReadLength { get; set; } = PairingFrameLength;

    public Task WriteAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) =>
        WriteAsync(() => frame, cancellationToken);

    /// <param name="build">
    /// Makes the frame once it is its turn. A frame given up while waiting is never made, so the counter of a
    /// <see cref="SecureChannel"/> stays in step with what the other side receives.
    /// </param>
    public async Task WriteAsync(Func<ReadOnlyMemory<byte>> build, CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        ReadOnlyMemory<byte> frame;
        try
        {
            frame = build();
            if (frame.Length > MaxFrameLength)
            {
                throw new ArgumentException("Frame too large.", nameof(build));
            }
        }
        catch
        {
            _writeLock.Release();
            throw;
        }

        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, frame.Length);
        // Once begun, a frame is written whole: stopping in the middle would leave the other side reading the
        // rest of it as the next frame, and the connection could not be used any more. Cancelling only stops
        // the waiting here; the frame goes on in the background, and the next one waits for it. If the other
        // side stops reading, the frame stays unfinished until the session ends and closes the stream.
        var writing = WriteWholeAsync(header, frame);
        try
        {
            await writing.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _ = writing.ContinueWith(static done => _ = done.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
            throw;
        }
    }

    /// <returns>The next frame, or <c>null</c> when the other side closed the connection.</returns>
    /// <exception cref="InvalidDataException">The frame length is invalid.</exception>
    public async Task<byte[]?> ReadAsync(CancellationToken cancellationToken)
    {
        var header = new byte[4];
        if (!await ReadExactlyOrEndAsync(header, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length < 0 || length > MaxReadLength)
        {
            throw new InvalidDataException($"Invalid frame length {length}.");
        }

        // Filled completely before anyone sees it, so the memory need not be cleared first (several MB a frame).
        var frame = GC.AllocateUninitializedArray<byte>(length);
        if (!await ReadExactlyOrEndAsync(frame, cancellationToken).ConfigureAwait(false))
        {
            throw new EndOfStreamException("Connection closed in the middle of a frame.");
        }

        return frame;
    }

    public async ValueTask DisposeAsync()
    {
        // Closing the stream lets a frame still under way fail. The lock stays: see SecureChannel.DisposeAsync.
        await _stream.DisposeAsync().ConfigureAwait(false);
    }

    private async Task WriteWholeAsync(byte[] header, ReadOnlyMemory<byte> frame)
    {
        try
        {
            await _stream.WriteAsync(header, CancellationToken.None).ConfigureAwait(false);
            await _stream.WriteAsync(frame, CancellationToken.None).ConfigureAwait(false);
            await _stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task<bool> ReadExactlyOrEndAsync(byte[] buffer, CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await _stream.ReadAsync(buffer.AsMemory(read), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                if (read == 0)
                {
                    return false;
                }

                throw new EndOfStreamException("Connection closed in the middle of a frame.");
            }

            read += n;
        }

        return true;
    }
}
