using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HomeAutomation.Infrastructure.Configuration;

namespace HomeAutomation.Infrastructure.Daikin;

internal sealed record DaikinTokens(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt)
{
    public bool NeedsRefresh(DateTimeOffset now) => ExpiresAt <= now.AddMinutes(2);
}

/// <summary>
/// The ONECTA grant envelope. Reads both formats: the vault format (<see cref="ProviderGrantVault"/>, after
/// <c>--reencrypt-provider-grants=daikin</c> or a refresh with the vault source) and the previous format sealed with the external
/// <c>Daikin:TokenKey</c>. New and refreshed grants use the vault format when Daikin's configuration source is the vault.
/// </summary>
internal sealed class DaikinSecrets(DaikinOptions options, ProviderGrantVault? grants = null)
{
    public const string Provider = "daikin";

    /// <summary>Seals in the previous format with <c>Daikin:TokenKey</c>.</summary>
    public byte[] Seal(string owner, DaikinTokens tokens)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(tokens);
        try
        {
            var envelope = new byte[1 + 12 + 16 + data.Length];
            envelope[0] = 1;
            RandomNumberGenerator.Fill(envelope.AsSpan(1, 12));
            using var cipher = new AesGcm(LegacyKey(), 16);
            cipher.Encrypt(envelope.AsSpan(1, 12), data, envelope.AsSpan(29), envelope.AsSpan(13, 16), Encoding.UTF8.GetBytes(owner));
            return envelope;
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    /// <summary>Seals in the vault format when Daikin uses the vault source, otherwise in the previous format.</summary>
    public async Task<byte[]> SealAsync(string owner, DaikinTokens tokens, CancellationToken ct)
    {
        if (grants?.SealsInVault(Provider) != true) return Seal(owner, tokens);
        var data = JsonSerializer.SerializeToUtf8Bytes(tokens);
        try { return await grants.SealAsync(Provider, owner, data, ct); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    public DaikinTokens Open(string owner, byte[] envelope)
    {
        if (ProviderGrantVault.IsVaultEnvelope(envelope))
        {
            if (grants is null) throw new CryptographicException("The Daikin grant is sealed with the configuration vault key.");
            var plaintext = grants.Open(Provider, owner, envelope);
            try { return JsonSerializer.Deserialize<DaikinTokens>(plaintext) ?? throw new CryptographicException(); }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }
        if (envelope.Length <= 29 || envelope[0] != 1) throw new CryptographicException();
        var data = new byte[envelope.Length - 29];
        try
        {
            using var cipher = new AesGcm(LegacyKey(), 16);
            cipher.Decrypt(envelope.AsSpan(1, 12), envelope.AsSpan(29), envelope.AsSpan(13, 16), data, Encoding.UTF8.GetBytes(owner));
            return JsonSerializer.Deserialize<DaikinTokens>(data) ?? throw new CryptographicException();
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    /// <summary>The decrypted grant as the JSON the vault format seals, for re-encryption. The caller clears it.</summary>
    internal byte[] OpenPlaintext(string owner, byte[] envelope) => JsonSerializer.SerializeToUtf8Bytes(Open(owner, envelope));

    private byte[] LegacyKey() => options.EncryptionKey() ??
        throw new CryptographicException("This Daikin grant uses the previous format and needs Daikin:TokenKey.");
}
