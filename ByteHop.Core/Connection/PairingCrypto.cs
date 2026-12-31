using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ByteHop.Core.Connection;

/// <summary>Keys derived once both devices accepted the code.</summary>
internal sealed record SessionKeys(byte[] InitiatorToResponder, byte[] ResponderToInitiator, byte[] Confirm);

/// <summary>
/// The cryptography of pairing two devices with a six-digit code, following the numeric comparison of
/// Bluetooth Secure Simple Pairing:
/// <list type="number">
/// <item>The connecting device (initiator) commits to its ECDH key and a random nonce.</item>
/// <item>The requested device (responder) answers with its key and nonce.</item>
/// <item>The initiator reveals key and nonce; the responder checks them against the commitment.</item>
/// <item>Both derive the code from everything exchanged. The responder shows it, the user types it in
/// on the initiator, which compares it with its own value.</item>
/// </list>
/// Someone in between would have to choose his keys before seeing the values that decide the code, so
/// he matches both sides only by chance: one in a million per attempt.
/// </summary>
internal static class PairingCrypto
{
    public const int NonceLength = 16;
    private const string Protocol = "ByteHop pairing v1";

    public static ECDiffieHellman CreateKey() => ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);

    public static byte[] PublicKey(ECDiffieHellman key) => key.ExportSubjectPublicKeyInfo();

    public static byte[] NewNonce() => RandomNumberGenerator.GetBytes(NonceLength);

    public static byte[] Commit(byte[] publicKey, byte[] nonce) => SHA256.HashData([.. publicKey, .. nonce]);

    public static bool CommitMatches(byte[] commit, byte[] publicKey, byte[] nonce) =>
        CryptographicOperations.FixedTimeEquals(commit, Commit(publicKey, nonce));

    /// <summary>Hash over everything both sides exchanged; any change to it changes the code.</summary>
    public static byte[] Transcript(PairingParticipant initiator, PairingParticipant responder, string mode)
    {
        static byte[] Field(byte[] value)
        {
            var length = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(length, value.Length);
            return [.. length, .. value];
        }

        static byte[] Text(string value) => Field(Encoding.UTF8.GetBytes(value));

        return SHA256.HashData([
            .. Text(Protocol),
            .. Text(mode),
            .. Text(initiator.DeviceId), .. Field(initiator.PublicKey), .. Field(initiator.Nonce),
            .. Text(responder.DeviceId), .. Field(responder.PublicKey), .. Field(responder.Nonce),
        ]);
    }

    /// <summary>
    /// What the responder signs with its device key: the initiator's commitment, new for every attempt,
    /// together with its own contribution. An old signature therefore never fits a new attempt.
    /// </summary>
    public static byte[] ResponderProof(byte[] commit, string initiatorId, PairingParticipant responder) =>
        SHA256.HashData([
            .. Encoding.UTF8.GetBytes(Protocol), 0, .. commit, 0, .. Encoding.UTF8.GetBytes(initiatorId), 0,
            .. Encoding.UTF8.GetBytes(responder.DeviceId), 0, .. responder.PublicKey, 0, .. responder.Nonce,
        ]);

    /// <summary>The six-digit code, with leading zeros.</summary>
    public static string Code(byte[] transcript)
    {
        var hash = SHA256.HashData([.. Encoding.ASCII.GetBytes("code"), .. transcript]);
        var value = BinaryPrimitives.ReadUInt64BigEndian(hash) % 1_000_000;
        return value.ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>Compares a typed code with the expected one, ignoring spaces.</summary>
    public static bool CodeMatches(string typed, string expected)
    {
        var digits = new string(typed.Where(char.IsAsciiDigit).ToArray());
        return digits.Length == expected.Length
               && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(digits), Encoding.ASCII.GetBytes(expected));
    }

    public static SessionKeys DeriveKeys(ECDiffieHellman ownKey, byte[] otherPublicKey, byte[] transcript)
    {
        using var other = ECDiffieHellman.Create();
        other.ImportSubjectPublicKeyInfo(otherPublicKey, out _);
        var master = ownKey.DeriveKeyFromHash(other.PublicKey, HashAlgorithmName.SHA256,
            Encoding.ASCII.GetBytes(Protocol), transcript);

        byte[] Expand(string label) =>
            HKDF.Expand(HashAlgorithmName.SHA256, master, 32, Encoding.ASCII.GetBytes(label));

        return new SessionKeys(Expand("initiator to responder"), Expand("responder to initiator"), Expand("confirm"));
    }

    /// <param name="role">"initiator" or "responder", so a confirmation cannot be sent back to its sender.</param>
    public static byte[] Confirmation(SessionKeys keys, string role, byte[] transcript)
    {
        byte[] data = [.. Encoding.ASCII.GetBytes(role), .. transcript];
        return HMACSHA256.HashData(keys.Confirm, data);
    }

    public static bool ConfirmationMatches(SessionKeys keys, string role, byte[] transcript, byte[] received) =>
        CryptographicOperations.FixedTimeEquals(Confirmation(keys, role, transcript), received);
}

/// <summary>What one side contributes to the pairing.</summary>
internal sealed record PairingParticipant(string DeviceId, byte[] PublicKey, byte[] Nonce);
