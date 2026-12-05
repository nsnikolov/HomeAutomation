using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HomeAutomation.Infrastructure.WebPush;

/// <summary>
/// Message encryption for Web Push (RFC 8291, aes128gcm content coding of RFC 8188) and the VAPID authorization (RFC 8292), with the
/// platform's ECDH, HKDF, AES-GCM and ECDSA. A fresh sender key and salt are used for every message unless a test passes its own.
/// </summary>
public static class WebPushCrypto
{
    private const int RecordSize = 4096;

    public static byte[] Encrypt(ReadOnlySpan<byte> payload, byte[] userAgentPublic, byte[] authSecret, ECDiffieHellman? sender = null,
        byte[]? salt = null)
    {
        if (userAgentPublic.Length != 65 || userAgentPublic[0] != 0x04) throw new CryptographicException("Invalid subscription key.");
        if (authSecret.Length != 16) throw new CryptographicException("Invalid subscription secret.");
        if (payload.Length > RecordSize - 17 - 86) throw new ArgumentException("The push payload is too large.", nameof(payload));
        using var owned = sender is null ? ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256) : null;
        var local = sender ?? owned!;
        salt ??= RandomNumberGenerator.GetBytes(16);
        var senderPublic = PublicKey(local);
        using var peer = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = userAgentPublic[1..33], Y = userAgentPublic[33..65] },
        });
        var shared = local.DeriveRawSecretAgreement(peer.PublicKey);
        try
        {
            var keyInfo = Concat(Encoding.ASCII.GetBytes("WebPush: info\0"), userAgentPublic, senderPublic);
            var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, authSecret, keyInfo);
            var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
            var key = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
            var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));
            // One record: the payload followed by the last-record delimiter 0x02 and no padding.
            var plaintext = new byte[payload.Length + 1];
            payload.CopyTo(plaintext);
            plaintext[^1] = 0x02;
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(key, 16)) aes.Encrypt(nonce, plaintext, ciphertext, tag);
            var header = new byte[16 + 4 + 1 + senderPublic.Length];
            salt.CopyTo(header, 0);
            header[16] = (byte)(RecordSize >> 24); header[17] = (byte)(RecordSize >> 16); header[18] = (byte)(RecordSize >> 8); header[19] = RecordSize & 0xFF;
            header[20] = (byte)senderPublic.Length;
            senderPublic.CopyTo(header, 21);
            return Concat(header, ciphertext, tag);
        }
        finally { CryptographicOperations.ZeroMemory(shared); }
    }

    /// <summary>
    /// The VAPID Authorization header value: a JWT signed with ES256 for the push service's origin, valid for 12 hours, with the
    /// application server's public key.
    /// </summary>
    public static string Authorization(string endpoint, string subject, byte[] privateKey, byte[] publicKey, DateTimeOffset now)
    {
        var uri = new Uri(endpoint);
        var audience = $"{uri.Scheme}://{uri.Authority}";
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string> { ["typ"] = "JWT", ["alg"] = "ES256" }));
        var claims = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["aud"] = audience, ["exp"] = (now + TimeSpan.FromHours(12)).ToUnixTimeSeconds(), ["sub"] = subject,
        }));
        using var signer = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256, D = privateKey, Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..65] },
        });
        var signature = signer.SignData(Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"vapid t={header}.{claims}.{Base64Url(signature)}, k={Base64Url(publicKey)}";
    }

    /// <summary>A new P-256 key pair: the private scalar and the uncompressed public point (65 bytes).</summary>
    public static (byte[] PrivateKey, byte[] PublicKey) NewKeyPair()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = key.ExportParameters(true);
        return (parameters.D!, Concat([0x04], parameters.Q.X!, parameters.Q.Y!));
    }

    public static byte[] PublicKey(ECDiffieHellman key)
    {
        var parameters = key.ExportParameters(false);
        return Concat([0x04], parameters.Q.X!, parameters.Q.Y!);
    }

    public static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string text)
    {
        var padded = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(padded + new string('=', (4 - padded.Length % 4) % 4));
    }

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(part => part.Length)];
        var offset = 0;
        foreach (var part in parts) { part.CopyTo(result, offset); offset += part.Length; }
        return result;
    }
}
