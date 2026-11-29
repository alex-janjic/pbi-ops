using System.Security.Cryptography;
using System.Text;
using Microsoft.PowerBI.Api.Extensions.Models.Credentials;
using Microsoft.PowerBI.Api.Models;

namespace PbiOps.Writes;

/// <summary>
/// Encrypts a connection's credential with the gateway's public key, so that
/// only the gateway can read it. This is Microsoft's own scheme, the one their
/// SDK's AsymmetricKeyEncryptor implements; that class only runs on Windows,
/// and PBI-Ops runs in Linux containers, so the same steps are done here
/// with the cross-platform primitives.
///
/// A gateway with a 1024-bit key gets the credential in RSA-OAEP segments.
/// Any larger key gets it sealed with one-time AES and HMAC keys, and those
/// keys encrypted with RSA-OAEP.
/// </summary>
internal sealed class GatewayCredentialEncryptor(GatewayPublicKey publicKey) : ICredentialsEncryptor
{
    private const int SmallModulusBytes = 128;
    private const int SegmentBytes = 85;

    /// <summary>"AES-256-CBC with PKCS7 padding" and "HMAC-SHA256", as the scheme numbers them.</summary>
    private static readonly byte[] AlgorithmChoices = [0, 0];

    public string EncodeCredentials(string plainText)
    {
        ArgumentException.ThrowIfNullOrEmpty(plainText);
        var plain = Encoding.UTF8.GetBytes(plainText);
        var modulus = Convert.FromBase64String(publicKey.Modulus);

        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters { Modulus = modulus, Exponent = Convert.FromBase64String(publicKey.Exponent) });
        return modulus.Length == SmallModulusBytes ? InSegments(rsa, plain) : Sealed(rsa, plain);
    }

    private static string InSegments(RSA rsa, byte[] plain)
    {
        using var output = new MemoryStream();
        for (var offset = 0; offset < plain.Length; offset += SegmentBytes)
        {
            output.Write(rsa.Encrypt(plain.AsSpan(offset, Math.Min(SegmentBytes, plain.Length - offset)), RSAEncryptionPadding.OaepSHA1));
        }

        return Convert.ToBase64String(output.ToArray());
    }

    private static string Sealed(RSA rsa, byte[] plain)
    {
        var encryptionKey = RandomNumberGenerator.GetBytes(32);
        var macKey = RandomNumberGenerator.GetBytes(64);

        using var aes = Aes.Create();
        aes.Key = encryptionKey;
        aes.GenerateIV();
        var cipher = aes.EncryptCbc(plain, aes.IV, PaddingMode.PKCS7);

        // The tag covers the algorithm choices, the IV and the ciphertext; it is placed before the IV.
        byte[] signed = [.. AlgorithmChoices, .. aes.IV, .. cipher];
        var tag = HMACSHA256.HashData(macKey, signed);
        byte[] message = [.. AlgorithmChoices, .. tag, .. aes.IV, .. cipher];

        // The two one-time keys, each announced by its length code (0: 32 bytes, 1: 64 bytes).
        byte[] keys = [0, 1, .. encryptionKey, .. macKey];
        return Convert.ToBase64String(rsa.Encrypt(keys, RSAEncryptionPadding.OaepSHA256)) + Convert.ToBase64String(message);
    }
}
