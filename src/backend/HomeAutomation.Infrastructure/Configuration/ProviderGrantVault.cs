using System.Security.Cryptography;
using System.Text;
using Dapper;
using HomeAutomation.Infrastructure.MySql;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.Configuration;

/// <summary>
/// OAuth grants (Daikin ONECTA tokens; eWeLink tokens and account key) sealed with the configuration vault key, so a deployment needs
/// only the vault key directory and no longer <c>Daikin:TokenKey</c> or the ASP.NET Core Data Protection key ring.
/// <para>
/// The grant stays in its existing <c>token_envelope</c> column. The format starts with the ASCII marker <c>HAG</c> and version 1, then
/// the key ID length, the key ID, the 12-byte nonce, the 16-byte tag and the ciphertext. Legacy Daikin envelopes start with 0x01 and
/// Data Protection payloads with 0x09, so the formats never collide. AES-256-GCM authenticates the format version, key ID, provider and
/// owner (associated data), like vault settings; every nonce is reserved in <c>configuration_nonces</c> first.
/// </para>
/// </summary>
public sealed class ProviderGrantVault
{
    private static readonly byte[] Marker = "HAG"u8.ToArray();
    private const byte Version = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    /// <summary>The column holds 16 KiB; the plaintext limit leaves room for the header.</summary>
    internal const int MaximumGrantBytes = 16000;
    private readonly ConfigurationKeys keys;
    private readonly Database? database;
    private readonly IReadOnlySet<string> vaultProviders;

    /// <param name="vaultProviders">Providers whose configuration source is the vault: new and refreshed grants are sealed here.</param>
    public ProviderGrantVault(ConfigurationVaultOptions options, Database? database = null, IEnumerable<string>? vaultProviders = null)
    {
        keys = new ConfigurationKeys(options);
        this.database = database;
        this.vaultProviders = new HashSet<string>(vaultProviders ?? [], StringComparer.Ordinal);
    }

    /// <summary>True when the provider's configuration comes from the vault, so its grants are written in the vault format.</summary>
    public bool SealsInVault(string provider) => database is not null && vaultProviders.Contains(provider);

    public string? ActiveKeyId => keys.ActiveKeyId;

    public static bool IsVaultEnvelope(byte[]? envelope) =>
        envelope is { Length: > 5 } && envelope.AsSpan(0, 3).SequenceEqual(Marker) && envelope[3] == Version;

    /// <summary>The key ID a vault envelope was sealed with (for rotation).</summary>
    public static string KeyId(byte[] envelope) => Parse(envelope).KeyId;

    /// <summary>Authenticates and decrypts a vault-format grant. The caller clears the returned bytes.</summary>
    public byte[] Open(string provider, string owner, byte[] envelope) =>
        keys.Open(0, provider, Slot(owner), Parse(envelope), MaximumGrantBytes);

    /// <summary>Seals a grant with the active key, reserving its nonce on its own connection (committed before use).</summary>
    public async Task<byte[]> SealAsync(string provider, string owner, byte[] plaintext, CancellationToken ct)
    {
        if (database is null) throw new CryptographicException("The grant vault has no database for nonce reservations.");
        await using var db = await database.OpenAsync(ct);
        return await SealAsync(db, null, provider, owner, plaintext, ct);
    }

    /// <summary>Seals a grant with the active key, reserving its nonce inside the caller's transaction.</summary>
    internal async Task<byte[]> SealAsync(MySqlConnection db, MySqlTransaction? tx, string provider, string owner, byte[] plaintext,
        CancellationToken ct)
    {
        if (plaintext.Length is 0 or > MaximumGrantBytes) throw new CryptographicException("Invalid grant size.");
        var keyId = keys.ActiveKeyId ?? throw new CryptographicException("Set the configuration vault key ID.");
        var nonce = ConfigurationKeys.NewNonce();
        try
        {
            await db.ExecuteAsync(Query("INSERT INTO configuration_nonces(key_id,nonce) VALUES(@keyId,@nonce)", ct, new { keyId, nonce }, tx));
        }
        catch (MySqlException error) when (error.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            throw new CryptographicException("A configuration nonce reservation collided.");
        }
        return Format(keys.Seal(0, provider, Slot(owner), plaintext, keyId, nonce));
    }

    /// <summary>The associated-data slot binds a grant to its owner, like the owner binding of the previous formats.</summary>
    private static string Slot(string owner) => "oauthGrant:" + owner;

    private static byte[] Format(CredentialEnvelope envelope)
    {
        var id = Encoding.ASCII.GetBytes(envelope.KeyId);
        var output = new byte[4 + 1 + id.Length + NonceSize + TagSize + envelope.Ciphertext.Length];
        Marker.CopyTo(output, 0);
        output[3] = Version;
        output[4] = (byte)id.Length;
        id.CopyTo(output, 5);
        var offset = 5 + id.Length;
        envelope.Nonce.CopyTo(output, offset);
        envelope.Tag.CopyTo(output, offset + NonceSize);
        envelope.Ciphertext.CopyTo(output, offset + NonceSize + TagSize);
        return output;
    }

    private static CredentialEnvelope Parse(byte[] envelope)
    {
        if (!IsVaultEnvelope(envelope)) throw new CryptographicException("Not a vault grant envelope.");
        var idLength = envelope[4];
        var offset = 5 + idLength;
        if (idLength is 0 or > 64 || envelope.Length <= offset + NonceSize + TagSize)
            throw new CryptographicException("Invalid grant envelope.");
        var keyId = Encoding.ASCII.GetString(envelope, 5, idLength);
        return new CredentialEnvelope(1, keyId, envelope[offset..(offset + NonceSize)],
            envelope[(offset + NonceSize)..(offset + NonceSize + TagSize)], envelope[(offset + NonceSize + TagSize)..]);
    }
}
