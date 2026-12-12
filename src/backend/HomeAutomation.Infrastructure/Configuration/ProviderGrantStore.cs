using System.Security.Cryptography;
using Dapper;
using HomeAutomation.Infrastructure.Daikin;
using HomeAutomation.Infrastructure.Ewelink;
using Microsoft.AspNetCore.DataProtection;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.Configuration;

/// <summary>What one grant re-encryption found or did. Counts only; never values.</summary>
/// <param name="Grants">Saved grants for the provider (0 or 1: each provider has one account).</param>
/// <param name="Pending">Grants still in the previous format (to convert).</param>
/// <param name="Converted">Grants re-encrypted by this run (0 for a dry run).</param>
/// <param name="AlreadyVault">Grants already in the vault format, authenticated with the vault key.</param>
public sealed record GrantReencryptionResult(string Provider, bool DryRun, int Grants, int Pending, int Converted, int AlreadyVault);

public sealed partial class ProviderConfigurationStore
{
    private static readonly Dictionary<string, string> GrantTables = new(StringComparer.Ordinal)
    {
        ["daikin"] = "daikin_account",
        ["ewelink"] = "ewelink_account",
    };

    /// <summary>Re-encrypts with the previous key material of the loaded provider options: <c>Daikin:TokenKey</c>, or the Data Protection
    /// key ring and <c>Ewelink:AppId</c>.</summary>
    public Task<GrantReencryptionResult> ReencryptGrantAsync(string provider, DaikinOptions daikin, EwelinkOptions ewelink,
        IDataProtectionProvider protection, bool dryRun, CancellationToken ct) => provider switch
    {
        "daikin" => ReencryptGrantAsync(provider, (owner, envelope) => new DaikinSecrets(daikin).OpenPlaintext(owner, envelope), dryRun, ct),
        "ewelink" when !string.IsNullOrWhiteSpace(ewelink.AppId) => ReencryptGrantAsync(provider,
            (owner, envelope) => new EwelinkVault(protection).OpenLegacyPlaintext(owner, ewelink.AppId!, envelope), dryRun, ct),
        "ewelink" => throw new ProviderConfigurationException("Ewelink:AppId is needed to open the previous-format grant", "AppId"),
        _ => throw new ProviderConfigurationException("use daikin or ewelink"),
    };

    /// <summary>
    /// Re-encrypts the provider's saved OAuth grant from its previous format (Daikin:TokenKey or Data Protection) into the vault format,
    /// with the active vault key, a reserved nonce and an audit row, in one transaction. A dry run only reads. Idempotent: a grant already
    /// in the vault format is authenticated and counted, not rewritten. Any failure rolls everything back; nothing is logged about values.
    /// </summary>
    /// <param name="openLegacy">Decrypts a previous-format envelope for an owner and returns the grant JSON (the caller's key material).</param>
    public async Task<GrantReencryptionResult> ReencryptGrantAsync(string provider, Func<string, byte[], byte[]> openLegacy, bool dryRun,
        CancellationToken ct, Func<Task>? beforeCommit = null)
    {
        var table = GrantTables.GetValueOrDefault(provider) ?? throw new ProviderConfigurationException("use daikin or ewelink");
        await EnsureSchemaAsync(ct);
        if (!keys.Available()) throw new ProviderConfigurationException("active vault key unavailable");
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        var row = await db.QuerySingleOrDefaultAsync<GrantRow>(Query(
            $"SELECT owner_id AS Owner, token_envelope AS Envelope FROM {table} WHERE id=1" + (dryRun ? "" : " FOR UPDATE"), ct, transaction: tx));
        if (row?.Envelope is null) return new(provider, dryRun, 0, 0, 0, 0);
        if (ProviderGrantVault.IsVaultEnvelope(row.Envelope))
        {
            CryptographicOperations.ZeroMemory(grants.Open(provider, row.Owner, row.Envelope));
            return new(provider, dryRun, 1, 0, 0, 1);
        }
        byte[] plaintext;
        try { plaintext = openLegacy(row.Owner, row.Envelope); }
        catch (CryptographicException)
        {
            throw new ProviderConfigurationException(provider == "daikin"
                ? "the saved grant could not be opened; check Daikin:TokenKey"
                : "the saved grant could not be opened; check the original Data Protection key ring and Ewelink:AppId");
        }
        try
        {
            if (dryRun) return new(provider, true, 1, 1, 0, 0);
            var sealedGrant = await grants.SealAsync(db, tx, provider, row.Owner, plaintext, ct);
            // Round trip before writing, so a broken envelope is never stored.
            var check = grants.Open(provider, row.Owner, sealedGrant);
            try { if (!check.AsSpan().SequenceEqual(plaintext)) throw new CryptographicException("Grant round trip failed."); }
            finally { CryptographicOperations.ZeroMemory(check); }
            var updated = await db.ExecuteAsync(Query($"""
                UPDATE {table} SET token_envelope=@sealedGrant WHERE id=1 AND owner_id=@Owner AND token_envelope=@Envelope
                """, ct, new { sealedGrant, row.Owner, row.Envelope }, tx));
            if (updated != 1) throw new ConfigurationStorageException();
            await WriteAuditAsync(db, tx, "system:grant-reencryption", null, provider, [("oauthGrant", "credentialRotated")], ct);
            if (beforeCommit is not null) await beforeCommit();
            await tx.CommitAsync(ct);
            return new(provider, false, 1, 1, 1, 0);
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    /// <summary>
    /// Key rotation for vault-format grants, inside the rotation transaction: each is authenticated, and one sealed with an older key ID is
    /// re-sealed with the active key and audited. Previous-format grants are left as they are (convert them first).
    /// </summary>
    private async Task<int> RotateGrantsAsync(MySqlConnection db, MySqlTransaction tx, CancellationToken ct)
    {
        var rotated = 0;
        foreach (var (provider, table) in GrantTables)
        {
            var row = await db.QuerySingleOrDefaultAsync<GrantRow>(Query(
                $"SELECT owner_id AS Owner, token_envelope AS Envelope FROM {table} WHERE id=1 FOR UPDATE", ct, transaction: tx));
            if (row?.Envelope is not { } envelope || !ProviderGrantVault.IsVaultEnvelope(envelope)) continue;
            var plaintext = grants.Open(provider, row.Owner, envelope);
            try
            {
                if (ProviderGrantVault.KeyId(envelope) == keys.ActiveKeyId) continue;
                var sealedGrant = await grants.SealAsync(db, tx, provider, row.Owner, plaintext, ct);
                await db.ExecuteAsync(Query($"UPDATE {table} SET token_envelope=@sealedGrant WHERE id=1 AND owner_id=@Owner",
                    ct, new { sealedGrant, row.Owner }, tx));
                await WriteAuditAsync(db, tx, "system:key-rotation", null, provider, [("oauthGrant", "credentialRotated")], ct);
                rotated++;
            }
            finally { CryptographicOperations.ZeroMemory(plaintext); }
        }
        return rotated;
    }

    private sealed record GrantRow(string Owner, byte[]? Envelope);
}
