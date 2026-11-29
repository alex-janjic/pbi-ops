using System.Security.Cryptography;
using System.Text;
using Microsoft.PowerBI.Api.Models;
using PbiOps.Writes;

namespace PbiOps.Tests.Writes;

/// <summary>
/// The credential is encrypted the way Microsoft's gateways expect. Each test
/// plays the gateway: it holds the private key and opens what was sent,
/// following Microsoft's scheme step by step.
/// </summary>
public sealed class GatewayCredentialEncryptorTests
{
    private const string Credential = """{"credentialData":[{"name":"username","value":"reporting"},{"name":"password","value":"a long passphrase with ünïcödé in it, 0123456789"}]}""";

    private static GatewayCredentialEncryptor For(RSA key)
    {
        var parameters = key.ExportParameters(false);
        return new GatewayCredentialEncryptor(MicrosoftPowerBIApiModelFactory.GatewayPublicKey(
            Convert.ToBase64String(parameters.Exponent!), Convert.ToBase64String(parameters.Modulus!)));
    }

    [Theory]
    [InlineData(2048)]
    [InlineData(4096)]
    public void For_a_modern_gateway_key_the_credential_is_sealed_and_the_one_time_keys_are_encrypted_with_rsa(int bits)
    {
        using var gateway = RSA.Create(bits);

        var sent = For(gateway).EncodeCredentials(Credential);

        // Two base64 strings back to back: the RSA block, as long as the key, then the sealed message.
        var rsaLength = (bits / 8 + 2) / 3 * 4;
        var keys = gateway.Decrypt(Convert.FromBase64String(sent[..rsaLength]), RSAEncryptionPadding.OaepSHA256);
        var message = Convert.FromBase64String(sent[rsaLength..]);

        (keys.Length, keys[0], keys[1]).ShouldBe((98, (byte)0, (byte)1));
        var (encryptionKey, macKey) = (keys[2..34], keys[34..]);
        (message[0], message[1]).ShouldBe(((byte)0, (byte)0));
        var (tag, iv, cipher) = (message[2..34], message[34..50], message[50..]);
        HMACSHA256.HashData(macKey, (byte[])[0, 0, .. iv, .. cipher]).ShouldBe(tag);

        using var aes = Aes.Create();
        aes.Key = encryptionKey;
        Encoding.UTF8.GetString(aes.DecryptCbc(cipher, iv, PaddingMode.PKCS7)).ShouldBe(Credential);
    }

    [Fact]
    public void For_an_old_1024_bit_gateway_key_the_credential_goes_in_rsa_segments()
    {
        using var gateway = RSA.Create(1024);

        var sent = Convert.FromBase64String(For(gateway).EncodeCredentials(Credential));

        var plain = Encoding.UTF8.GetBytes(Credential);
        sent.Length.ShouldBe((plain.Length + 84) / 85 * 128);
        using var opened = new MemoryStream();
        for (var offset = 0; offset < sent.Length; offset += 128)
        {
            opened.Write(gateway.Decrypt(sent[offset..(offset + 128)], RSAEncryptionPadding.OaepSHA1));
        }

        Encoding.UTF8.GetString(opened.ToArray()).ShouldBe(Credential);
    }

    [Fact]
    public void The_same_credential_never_encrypts_to_the_same_text_twice()
    {
        using var gateway = RSA.Create(2048);
        var encryptor = For(gateway);

        var first = encryptor.EncodeCredentials(Credential);

        encryptor.EncodeCredentials(Credential).ShouldNotBe(first);
        first.ShouldNotContain("reporting");
        Should.Throw<ArgumentException>(() => encryptor.EncodeCredentials(""));
    }
}
