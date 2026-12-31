using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace ByteHop.Core.Connection;

/// <summary>
/// One message between two devices, as JSON. Pairing messages travel unencrypted (they carry only
/// public values); everything after pairing goes through the <see cref="SecureChannel"/>.
/// </summary>
internal sealed class WireMessage
{
    public const string Hello = "hello";
    public const string Keys = "keys";
    public const string Reveal = "reveal";
    public const string WrongCode = "wrong-code";
    public const string Confirm = "confirm";
    public const string Accepted = "accepted";
    public const string Denied = "denied";
    public const string Ping = "ping";
    public const string Bye = "bye";

    // Requests within a session; each is answered with Result or Error carrying the same RequestId.
    public const string GetShares = "get-shares";
    public const string List = "list";
    public const string PullStart = "pull-start";
    public const string Read = "read";
    public const string PushStart = "push-start";
    public const string PushCommit = "push-commit";
    public const string Write = "write";
    public const string TransferEnd = "transfer-end";
    public const string Delete = "delete";
    public const string DeleteModeRequest = "delete-mode";
    public const string DeleteModeEnd = "delete-mode-end";
    public const string Thumbnail = "thumbnail";

    /// <summary>Notification without answer: the delete mode of the sender changed.</summary>
    public const string DeleteModeState = "delete-mode-state";

    /// <summary>Notification without answer: the sender changed what it allows (push, delete, confirm each).</summary>
    public const string PermissionsState = "permissions-state";

    /// <summary>Notification without answer: the sender added or removed a share; its list is out of date.</summary>
    public const string SharesChanged = "shares-changed";

    public const string Result = "result";
    public const string Error = "error";

    public string Type { get; set; } = string.Empty;

    public int? Version { get; set; }

    public string? DeviceId { get; set; }

    public string? Name { get; set; }

    public string? MachineName { get; set; }

    public string? Platform { get; set; }

    public string? Mode { get; set; }

    public byte[]? Commit { get; set; }

    public byte[]? PublicKey { get; set; }

    public byte[]? Nonce { get; set; }

    public byte[]? Mac { get; set; }

    /// <summary>While pairing: the public part of the sender's fixed device key.</summary>
    public byte[]? DeviceKey { get; set; }

    /// <summary>While pairing: the sender's signature with its device key over values new for this attempt.</summary>
    public byte[]? DeviceSignature { get; set; }

    public string? Reason { get; set; }

    public int? Attempt { get; set; }

    /// <summary>Pairs an answer with its request.</summary>
    public int? RequestId { get; set; }

    /// <summary>Id of a share, as the owning device announced it.</summary>
    public string? Share { get; set; }

    /// <summary>Path inside the share, with <c>/</c>; empty for the share itself.</summary>
    public string? Path { get; set; }

    /// <summary>Shares, folder entries or the files of a transfer.</summary>
    public List<WireEntry>? Items { get; set; }

    /// <summary>Selected names inside <see cref="Path"/>.</summary>
    public List<string>? Names { get; set; }

    /// <summary>Identifies an approved transfer.</summary>
    public string? Ticket { get; set; }

    public long? Offset { get; set; }

    /// <summary>Bytes asked for with a piece; devices without it send <see cref="Devices.Device.TransferChunkSize"/>.</summary>
    public int? Length { get; set; }

    /// <summary>
    /// In the pairing messages: the sender takes pieces as raw bytes behind the message
    /// (<see cref="ToFrame"/>). Devices without it get them in the JSON, a third larger.
    /// </summary>
    public bool? BinaryData { get; set; }

    /// <summary>A piece of a file.</summary>
    public byte[]? Data { get; set; }

    /// <summary>The last piece of a file.</summary>
    public bool? Last { get; set; }

    /// <summary>SHA-256 of the whole file, with its last piece; the receiving device compares it.</summary>
    public byte[]? Hash { get; set; }

    /// <summary>Remaining delete mode time.</summary>
    public int? Seconds { get; set; }

    // What the sender of a share list allows the other device.
    public bool? AllowPush { get; set; }

    public bool? AllowDelete { get; set; }

    public bool? ConfirmEach { get; set; }

    /// <summary>Edge length of a requested preview image in pixels.</summary>
    public int? Edge { get; set; }

    /// <summary>In a folder listing: nothing may be put into or deleted from this folder.</summary>
    public bool? ReadOnly { get; set; }

    /// <summary>Continuing a fetch: names that no longer exist are left out instead of refusing it.</summary>
    public bool? SkipMissing { get; set; }

    /// <summary>
    /// With <see cref="TransferEnd"/>: every file arrived and passed the check. Only the fetching device knows
    /// that, so the device the files came from learns it this way and can report the transfer as done.
    /// </summary>
    public bool? Complete { get; set; }

    /// <summary>Answer to an upload: files that arrived partly before, with <see cref="WireEntry.Offset"/>.</summary>
    public List<WireEntry>? Continue { get; set; }

    /// <summary>Marks a frame with raw data: JSON never starts with a zero byte.</summary>
    private const byte RawMarker = 0;

    public byte[] ToBytes() => JsonSerializer.SerializeToUtf8Bytes(this, ConnectionJsonContext.Default.WireMessage);

    /// <summary>
    /// The message for a session frame. With <paramref name="rawData"/> and a piece of a file, the piece follows
    /// the JSON as it is: a zero byte, the length of the JSON (4 bytes, big endian), the JSON, the piece.
    /// </summary>
    public byte[] ToFrame(bool rawData)
    {
        if (!rawData || Data is not { Length: > 0 } data)
        {
            return ToBytes();
        }

        Data = null;
        byte[] header;
        try
        {
            header = ToBytes();
        }
        finally
        {
            Data = data;
        }

        var frame = GC.AllocateUninitializedArray<byte>(1 + 4 + header.Length + data.Length); // every byte is set below
        frame[0] = RawMarker;
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1), header.Length);
        header.CopyTo(frame, 5);
        data.CopyTo(frame, 5 + header.Length);
        return frame;
    }

    /// <summary>A session frame in either form of <see cref="ToFrame"/>.</summary>
    /// <exception cref="System.IO.InvalidDataException">Not a valid message.</exception>
    public static WireMessage ParseFrame(byte[] frame)
    {
        if (frame.Length == 0 || frame[0] != RawMarker)
        {
            return Parse(frame);
        }

        var length = frame.Length >= 5 ? System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(frame.AsSpan(1)) : -1;
        if (length < 0 || length > frame.Length - 5)
        {
            throw new System.IO.InvalidDataException("Invalid header length.");
        }

        var message = Parse(frame[5..(5 + length)]);
        message.Data = frame[(5 + length)..];
        return message;
    }

    /// <exception cref="System.IO.InvalidDataException">Not a valid message.</exception>
    public static WireMessage Parse(byte[] bytes)
    {
        try
        {
            return JsonSerializer.Deserialize(bytes, ConnectionJsonContext.Default.WireMessage)
                   ?? throw new System.IO.InvalidDataException("Empty message.");
        }
        catch (JsonException e)
        {
            throw new System.IO.InvalidDataException("Invalid message.", e);
        }
    }

    public Task SendAsync(FrameStream frames, CancellationToken cancellationToken) =>
        frames.WriteAsync(ToBytes(), cancellationToken);

    /// <returns>The next message, or <c>null</c> when the connection closed.</returns>
    public static async Task<WireMessage?> ReadAsync(FrameStream frames, CancellationToken cancellationToken)
    {
        var frame = await frames.ReadAsync(cancellationToken).ConfigureAwait(false);
        return frame is null ? null : Parse(frame);
    }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(WireMessage))]
[JsonSerializable(typeof(WireEntry))]
internal sealed partial class ConnectionJsonContext : JsonSerializerContext;

/// <summary>A share (with <see cref="Id"/>) or a folder entry in a result.</summary>
internal sealed class WireEntry
{
    public string? Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public bool Folder { get; set; }

    public long Size { get; set; }

    public DateTimeOffset? Modified { get; set; }

    /// <summary>For uploads: "overwrite" or "keep-both" where the name exists already.</summary>
    public string? Mode { get; set; }

    /// <summary>Answer to an upload: this many bytes of the file arrived before; send the rest.</summary>
    public long? Offset { get; set; }
}
