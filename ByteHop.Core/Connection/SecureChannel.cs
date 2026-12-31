using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace ByteHop.Core.Connection;

/// <summary>
/// Encrypted frames after pairing: AES-GCM with one key per direction and a counter as nonce. A frame
/// that was changed, replayed or reordered fails to decrypt and ends the connection.
/// </summary>
internal sealed class SecureChannel : IAsyncDisposable
{
    private const int TagLength = 16;

    private readonly FrameStream _frames;
    private readonly AesGcm _send;
    private readonly AesGcm _receive;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private ulong _sendCounter;
    private ulong _receiveCounter;

    public SecureChannel(FrameStream frames, byte[] sendKey, byte[] receiveKey)
    {
        _frames = frames;
        _frames.MaxReadLength = FrameStream.MaxFrameLength; // only now is the other side known
        _send = new AesGcm(sendKey, TagLength);
        _receive = new AesGcm(receiveKey, TagLength);
    }

    public async Task SendAsync(ReadOnlyMemory<byte> plaintext, CancellationToken cancellationToken)
    {
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Encrypted only when it is sure to be sent: a skipped counter value would break the connection.
            await _frames.WriteAsync(() =>
            {
                // Written completely by the encryption; clearing it first would only cost time.
                var frame = GC.AllocateUninitializedArray<byte>(plaintext.Length + TagLength);
                _send.Encrypt(Nonce(_sendCounter++), plaintext.Span, frame.AsSpan(0, plaintext.Length),
                    frame.AsSpan(plaintext.Length));
                return frame;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _sendLock.Release();
        }
    }

    /// <returns>The next message, or <c>null</c> when the other side closed the connection.</returns>
    /// <exception cref="InvalidDataException">The frame was changed, replayed or reordered.</exception>
    public async Task<byte[]?> ReceiveAsync(CancellationToken cancellationToken)
    {
        var frame = await _frames.ReadAsync(cancellationToken).ConfigureAwait(false);
        if (frame is null)
        {
            return null;
        }

        if (frame.Length < TagLength)
        {
            throw new InvalidDataException("Frame shorter than its tag.");
        }

        // Written completely by the decryption, or cleared by it when the frame was changed.
        var plaintext = GC.AllocateUninitializedArray<byte>(frame.Length - TagLength);
        try
        {
            _receive.Decrypt(Nonce(_receiveCounter++), frame.AsSpan(0, plaintext.Length),
                frame.AsSpan(plaintext.Length), plaintext);
        }
        catch (AuthenticationTagMismatchException e)
        {
            throw new InvalidDataException("Frame failed authentication.", e);
        }

        return plaintext;
    }

    public async ValueTask DisposeAsync()
    {
        await _frames.DisposeAsync().ConfigureAwait(false);
        _send.Dispose();
        _receive.Dispose();
        // The lock is not disposed: a sender still waiting for it, such as the goodbye of the other side
        // ending at the same moment, would wait forever, even past its timeout. It holds nothing to free.
    }

    private static byte[] Nonce(ulong counter)
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), counter);
        return nonce;
    }
}
