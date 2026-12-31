using System;
using System.Security.Cryptography;
using System.Text;

namespace ByteHop.Core.Connection;

/// <summary>
/// The fixed signing key of a device (ECDSA P-256), created once and kept in its settings. While
/// pairing, each side signs values that are new for this one attempt, so the other side learns which
/// key it is really talking to. The device id and name are only announced and can be copied; the
/// private key never leaves the device.
/// </summary>
public static class DeviceKey
{
    private const string Purpose = "ByteHop device key v1";

    /// <summary>A new private key, PKCS#8 encoded.</summary>
    public static byte[] Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return key.ExportPkcs8PrivateKey();
    }

    /// <summary>The public key belonging to <paramref name="privateKey"/>, SubjectPublicKeyInfo encoded.</summary>
    public static byte[] PublicKeyOf(byte[] privateKey)
    {
        using var key = Import(privateKey);
        return key.ExportSubjectPublicKeyInfo();
    }

    internal static byte[] Sign(byte[] privateKey, string role, byte[] data)
    {
        using var key = Import(privateKey);
        return key.SignData(Message(role, data), HashAlgorithmName.SHA256);
    }

    /// <returns>False for a missing, malformed or wrong signature.</returns>
    internal static bool Verify(byte[]? publicKey, string role, byte[] data, byte[]? signature)
    {
        if (publicKey is null || signature is null)
        {
            return false;
        }

        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(publicKey, out _);
            return key.KeySize == 256 && key.VerifyData(Message(role, data), signature, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private static ECDsa Import(byte[] privateKey)
    {
        var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(privateKey, out _);
        return key;
    }

    /// <summary>The role is signed along, so a signature of one side cannot be passed off as the other's.</summary>
    private static byte[] Message(string role, byte[] data) =>
        [.. Encoding.ASCII.GetBytes($"{Purpose} {role}\n"), .. data];
}
