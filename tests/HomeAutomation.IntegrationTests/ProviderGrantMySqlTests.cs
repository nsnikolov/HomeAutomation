using System.Security.Cryptography;
using System.Text;
using Dapper;
using HomeAutomation.Api;
using HomeAutomation.Infrastructure.Configuration;
using HomeAutomation.Infrastructure.Daikin;
using HomeAutomation.Infrastructure.Ewelink;
using HomeAutomation.Infrastructure.MySql;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using MySqlConnector;

namespace HomeAutomation.IntegrationTests;

/// <summary>
/// OAuth grants under the configuration vault key (prompt 0088): re-encryption from the previous formats (Daikin:TokenKey, the Data
/// Protection key ring) is dry-run-first, audited, idempotent and all-or-nothing; afterwards a refresh writes the vault format, loading
/// needs neither previous key, a previous-format grant without its key fails closed with the command to run, and key rotation covers
/// the grants. Runs on the disposable <c>homeautomation_grants_test</c> schema and sends nothing to a provider.
/// </summary>
public sealed class ProviderGrantMySqlTests
{
    private const string Variable = "HOMEAUTOMATION_GRANTS_TEST_MYSQL";
    private const string Owner = "00000000-0000-0000-0000-0000000000a1";

    [Fact]
    public void TheCommandIsParsedAloneWithAnOptionalDryRun()
    {
        Assert.Null(ProviderConfigurationStartup.ParseGrantReencryption(["--migrate"]));
        Assert.Equal(new ProviderConfigurationStartup.GrantCommand("daikin", true),
            ProviderConfigurationStartup.ParseGrantReencryption(["--reencrypt-provider-grants=daikin", "--dry-run"]));
        Assert.Equal(new ProviderConfigurationStartup.GrantCommand("ewelink", false),
            ProviderConfigurationStartup.ParseGrantReencryption(["--reencrypt-provider-grants=ewelink"]));
        Assert.Throws<ProviderConfigurationException>(() => ProviderConfigurationStartup.ParseGrantReencryption(["--reencrypt-provider-grants=tuya"]));
        Assert.Throws<ProviderConfigurationException>(() => ProviderConfigurationStartup.ParseGrantReencryption(["--reencrypt-provider-grants"]));
        Assert.Throws<ProviderConfigurationException>(() => ProviderConfigurationStartup.ParseGrantReencryption(
            ["--reencrypt-provider-grants=daikin", "--reencrypt-provider-grants=ewelink"]));
        Assert.Throws<ProviderConfigurationException>(() => ProviderConfigurationStartup.ParseGrantReencryption(
            ["--reencrypt-provider-grants=daikin", "--import-provider=daikin"]));
        // --dry-run beside the grant command is not an import; an import keeps its own --dry-run.
        Assert.Null(ProviderConfigurationStartup.ParseImport(["--reencrypt-provider-grants=daikin", "--dry-run"]));
        Assert.Equal(new ProviderConfigurationStartup.ImportCommand("daikin-local", null, true, null),
            ProviderConfigurationStartup.ParseImport(["--import-provider=daikin-local", "--dry-run"]));
        Assert.Throws<ProviderConfigurationException>(() =>
            ProviderConfigurationStartup.ParseImport(["--import-provider=daikin-local", "--provider-property=1"]));

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConfigurationVault:Providers:daikin:Source"] = "Vault",
            ["ConfigurationVault:Providers:ewelink:Source"] = "Legacy",
            ["ConfigurationVault:Providers:tuya:Source"] = "Vault",
        }).Build();
        Assert.Equal(["daikin"], ProviderConfigurationStartup.VaultGrantProviders(config));
    }

    [Fact]
    public void VaultOptionsNeedNoTokenKeyAndTheLegacySourceStillDoes()
    {
        var vault = new DaikinOptions { ClientId = "c", ClientSecret = "s", OperatorEmail = "o@example.test",
            RedirectUri = "https://example.test/api/v1/daikin/callback", VaultGrants = true };
        Assert.True(vault.IsConfigured);
        var legacy = new DaikinOptions { ClientId = "c", ClientSecret = "s", OperatorEmail = "o@example.test",
            RedirectUri = "https://example.test/api/v1/daikin/callback" };
        Assert.False(legacy.IsConfigured);
        legacy.TokenKey = Convert.ToBase64String(new byte[32]);
        Assert.True(legacy.IsConfigured);
        Assert.False(ProviderGrantVault.IsVaultEnvelope(null));
        Assert.False(ProviderGrantVault.IsVaultEnvelope([1, 2, 3, 4, 5, 6]));
        Assert.False(ProviderGrantVault.IsVaultEnvelope("HAG\u0002xxxx"u8.ToArray()));
    }

    [GrantsMySqlFact]
    public async Task GrantsMoveToTheVaultKeyOnceAndTheOldKeysBecomeUnnecessary()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Variable)!);
        Assert.Equal("homeautomation_grants_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        var migrations = new Migrations(database);
        await migrations.ApplyAsync(default);
        await using var db = await database.OpenAsync(default);
        await db.ExecuteAsync("""
            INSERT INTO identity_users(id,email,normalized_email,password_hash,security_stamp,concurrency_stamp)
            VALUES(@Owner,'grants@example.test','GRANTS@EXAMPLE.TEST','x','x','x');
            """, new { Owner });
        var vaultDirectory = Directory.CreateTempSubdirectory("ha-grants-vault-");
        var protectionDirectory = Directory.CreateTempSubdirectory("ha-grants-dp-");
        try
        {
            File.WriteAllBytes(Path.Combine(vaultDirectory.FullName, "k1.key"), RandomNumberGenerator.GetBytes(32));
            var vault = new ConfigurationVaultOptions { KeyDirectory = vaultDirectory.FullName, ActiveKeyId = "k1" };
            var store = new ProviderConfigurationStore(database, migrations, vault, TimeProvider.System);
            var protection = DataProtectionProvider.Create(protectionDirectory, options => options.SetApplicationName("HomeAutomation"));
            var daikin = new DaikinOptions { ClientId = "fixture-client", ClientSecret = "fixture-client-secret",
                RedirectUri = "https://example.test/api/v1/daikin/callback", OperatorEmail = "grants@example.test",
                TokenKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) };
            var ewelink = new EwelinkOptions { AppId = "fixture-app", AppSecret = "fixture-app-secret",
                RedirectUri = "https://example.test/api/v1/ewelink/callback", OperatorEmail = "grants@example.test" };
            Assert.Equal("imported", (await store.ImportProviderAsync("daikin", null, daikin, false, null, protection, default)).Status);
            Assert.Equal("imported", (await store.ImportProviderAsync("ewelink", null, ewelink, false, null, protection, default)).Status);

            // Nothing saved yet: both providers report zero.
            Assert.Equal(new GrantReencryptionResult("daikin", true, 0, 0, 0, 0),
                await store.ReencryptGrantAsync("daikin", daikin, ewelink, protection, true, default));

            // The grants as the running installation has them: Daikin under TokenKey, eWeLink under the Data Protection key ring.
            var now = new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);
            var daikinStore = new DaikinStore(database, TimeProvider.System, daikin);
            var ewelinkStore = new EwelinkStore(database, migrations);
            await daikinStore.ClaimAsync(Owner, default);
            await daikinStore.SaveTokensAsync(Owner, new DaikinSecrets(daikin).Seal(Owner, new("fixture-access", "fixture-refresh-daikin", now)),
                "connected", default);
            await ewelinkStore.SaveTokensAsync(Owner, new EwelinkVault(protection).Seal(Owner, ewelink.AppId!,
                new("eu", "fixture-access", "fixture-refresh-ewelink", now, now, "fixture-account-key")), default);
            var legacyDaikin = (await daikinStore.AccountAsync(default))!.Envelope!;
            var legacyEwelink = (await ewelinkStore.AccountAsync(default))!.Envelope!;
            var nonces = await Count(db, "configuration_nonces");
            var audits = await Count(db, "configuration_audit");

            // Missing or wrong previous key material: a clear error, nothing written.
            var noKey = new DaikinOptions { ClientId = daikin.ClientId, ClientSecret = daikin.ClientSecret, RedirectUri = daikin.RedirectUri,
                OperatorEmail = daikin.OperatorEmail };
            var error = await Assert.ThrowsAsync<ProviderConfigurationException>(() =>
                store.ReencryptGrantAsync("daikin", noKey, ewelink, protection, false, default));
            Assert.Contains("Daikin:TokenKey", error.Message);
            noKey.TokenKey = Convert.ToBase64String(new byte[32]);
            await Assert.ThrowsAsync<ProviderConfigurationException>(() => store.ReencryptGrantAsync("daikin", noKey, ewelink, protection, false, default));
            error = await Assert.ThrowsAsync<ProviderConfigurationException>(() =>
                store.ReencryptGrantAsync("ewelink", daikin, ewelink, new EphemeralDataProtectionProvider(), false, default));
            Assert.Contains("Data Protection key ring", error.Message);
            await Assert.ThrowsAsync<ProviderConfigurationException>(() =>
                store.ReencryptGrantAsync("ewelink", daikin, new EwelinkOptions(), protection, false, default));
            var unavailable = new ProviderConfigurationStore(database, migrations,
                new ConfigurationVaultOptions { KeyDirectory = vaultDirectory.FullName, ActiveKeyId = "missing" }, TimeProvider.System);
            await Assert.ThrowsAsync<ProviderConfigurationException>(() =>
                unavailable.ReencryptGrantAsync("daikin", daikin, ewelink, protection, false, default));
            await AssertUnchanged();

            // Dry run: reports one pending grant, writes nothing.
            Assert.Equal(new GrantReencryptionResult("daikin", true, 1, 1, 0, 0),
                await store.ReencryptGrantAsync("daikin", daikin, ewelink, protection, true, default));
            Assert.Equal(new GrantReencryptionResult("ewelink", true, 1, 1, 0, 0),
                await store.ReencryptGrantAsync("ewelink", daikin, ewelink, protection, true, default));
            await AssertUnchanged();

            // A failure just before commit rolls back the grant, the nonce reservation and the audit row.
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReencryptGrantAsync("daikin",
                (owner, envelope) => new DaikinSecrets(daikin).OpenPlaintext(owner, envelope), false, default,
                () => throw new InvalidOperationException("fixture failure")));
            await AssertUnchanged();

            // The real run converts and audits; a rerun reports zero to convert.
            Assert.Equal(new GrantReencryptionResult("daikin", false, 1, 1, 1, 0),
                await store.ReencryptGrantAsync("daikin", daikin, ewelink, protection, false, default));
            Assert.Equal(new GrantReencryptionResult("ewelink", false, 1, 1, 1, 0),
                await store.ReencryptGrantAsync("ewelink", daikin, ewelink, protection, false, default));
            Assert.Equal(new GrantReencryptionResult("daikin", true, 1, 0, 0, 1),
                await store.ReencryptGrantAsync("daikin", daikin, ewelink, protection, true, default));
            Assert.Equal(new GrantReencryptionResult("daikin", false, 1, 0, 0, 1),
                await store.ReencryptGrantAsync("daikin", daikin, ewelink, protection, false, default));
            Assert.Equal(new GrantReencryptionResult("ewelink", false, 1, 0, 0, 1),
                await store.ReencryptGrantAsync("ewelink", daikin, ewelink, protection, false, default));
            var daikinGrant = (await daikinStore.AccountAsync(default))!.Envelope!;
            var ewelinkGrant = (await ewelinkStore.AccountAsync(default))!.Envelope!;
            Assert.True(ProviderGrantVault.IsVaultEnvelope(daikinGrant));
            Assert.True(ProviderGrantVault.IsVaultEnvelope(ewelinkGrant));
            Assert.Equal("k1", ProviderGrantVault.KeyId(daikinGrant));
            Assert.DoesNotContain("fixture-refresh", Encoding.UTF8.GetString(daikinGrant) + Encoding.UTF8.GetString(ewelinkGrant));
            Assert.Equal(nonces + 2, await Count(db, "configuration_nonces"));
            Assert.Equal(2, await db.ExecuteScalarAsync<int>("""
                SELECT COUNT(*) FROM configuration_audit WHERE setting='oauthGrant' AND action='credentialRotated'
                AND actor='system:grant-reencryption' AND provider IN ('daikin','ewelink')
                """));

            // Loading needs neither Daikin:TokenKey nor the original key ring (a fresh one stands in for a new deployment).
            var freshRing = new EphemeralDataProtectionProvider();
            var loadedDaikin = Assert.IsType<DaikinOptions>(await store.LoadProviderAsync("daikin", null, null, freshRing, default));
            Assert.True(loadedDaikin.IsConfigured);
            var loadedEwelink = Assert.IsType<EwelinkOptions>(await store.LoadProviderAsync("ewelink", null, null, freshRing, default));
            var grants = new ProviderGrantVault(vault, database, ["daikin", "ewelink"]);
            var secrets = new DaikinSecrets(loadedDaikin, grants);
            Assert.Equal("fixture-refresh-daikin", secrets.Open(Owner, daikinGrant).RefreshToken);
            Assert.Equal("fixture-refresh-ewelink", new EwelinkVault(freshRing, grants).Open(Owner, loadedEwelink.AppId!, ewelinkGrant).Refresh);
            Assert.Equal("fixture-account-key", new EwelinkVault(freshRing, grants).Open(Owner, loadedEwelink.AppId!, ewelinkGrant).AccountKey);

            // A refresh writes the vault format, with a new nonce, still without the old key.
            await daikinStore.SaveTokensAsync(Owner, await secrets.SealAsync(Owner, new("refreshed-access", "refreshed-grant", now), default),
                "connected", default);
            var refreshed = (await daikinStore.AccountAsync(default))!.Envelope!;
            Assert.True(ProviderGrantVault.IsVaultEnvelope(refreshed));
            Assert.Equal("refreshed-grant", secrets.Open(Owner, refreshed).RefreshToken);
            await store.LoadProviderAsync("daikin", null, null, freshRing, default);
            var ewelinkSealed = await new EwelinkVault(freshRing, grants).SealAsync(Owner, loadedEwelink.AppId!,
                new("eu", "a", "refreshed-ewelink", now, now, "fixture-account-key"), default);
            Assert.True(ProviderGrantVault.IsVaultEnvelope(ewelinkSealed));
            // With the Legacy source the service keeps writing the previous format.
            Assert.False(ProviderGrantVault.IsVaultEnvelope(await new DaikinSecrets(daikin, new ProviderGrantVault(vault, database))
                .SealAsync(Owner, new("a", "r", now), default)));
            // Another owner's binding does not open (the owner is authenticated with the grant).
            Assert.ThrowsAny<CryptographicException>(() => secrets.Open("00000000-0000-0000-0000-0000000000b2", refreshed));

            // A previous-format grant without its key fails closed and names the command; with its key it still loads.
            await daikinStore.SaveTokensAsync(Owner, legacyDaikin, "connected", default);
            error = await Assert.ThrowsAsync<ProviderConfigurationException>(() => store.LoadProviderAsync("daikin", null, null, freshRing, default));
            Assert.Contains("--reencrypt-provider-grants=daikin", error.Message);
            Assert.True(Assert.IsType<DaikinOptions>(await store.LoadProviderAsync("daikin", null, daikin.TokenKey, freshRing, default)).IsConfigured);
            await ewelinkStore.SaveTokensAsync(Owner, legacyEwelink, default);
            error = await Assert.ThrowsAsync<ProviderConfigurationException>(() => store.LoadProviderAsync("ewelink", null, null, freshRing, default));
            Assert.Contains("--reencrypt-provider-grants=ewelink", error.Message);
            await store.LoadProviderAsync("ewelink", null, null, protection, default);
            Assert.Equal(1, (await store.ReencryptGrantAsync("daikin", daikin, ewelink, protection, false, default)).Converted);
            Assert.Equal(1, (await store.ReencryptGrantAsync("ewelink", daikin, ewelink, protection, false, default)).Converted);

            // A local Daikin profile (no secret) sits beside the accounts and must not disturb rotation.
            await db.ExecuteAsync("""
                INSERT INTO configuration_profiles(scope_id,property_id,provider,revision,poll_seconds,credentials,identifiers,operational_settings)
                VALUES(1,1,'daikin-local',1,900,'{}','{}','{"enabled":false,"pollSeconds":60,"devices":[]}')
                """);

            // Key rotation re-seals both grants with the new key and audits them; the old key file can then be retired.
            File.WriteAllBytes(Path.Combine(vaultDirectory.FullName, "k2.key"), RandomNumberGenerator.GetBytes(32));
            var rotatedVault = new ConfigurationVaultOptions { KeyDirectory = vaultDirectory.FullName, ActiveKeyId = "k2" };
            var rotatedStore = new ProviderConfigurationStore(database, migrations, rotatedVault, TimeProvider.System);
            var rotated = await rotatedStore.RotateAsync(default);
            Assert.True(rotated >= 4, $"rotated {rotated}");
            Assert.Equal(2, await db.ExecuteScalarAsync<int>("""
                SELECT COUNT(*) FROM configuration_audit WHERE setting='oauthGrant' AND actor='system:key-rotation'
                """));
            daikinGrant = (await daikinStore.AccountAsync(default))!.Envelope!;
            ewelinkGrant = (await ewelinkStore.AccountAsync(default))!.Envelope!;
            Assert.Equal(("k2", "k2"), (ProviderGrantVault.KeyId(daikinGrant), ProviderGrantVault.KeyId(ewelinkGrant)));
            Assert.Equal(0, await rotatedStore.RotateAsync(default));
            File.Delete(Path.Combine(vaultDirectory.FullName, "k1.key"));
            var current = new ProviderGrantVault(rotatedVault, database, ["daikin", "ewelink"]);
            var afterRotation = Assert.IsType<DaikinOptions>(await rotatedStore.LoadProviderAsync("daikin", null, null, freshRing, default));
            Assert.Equal("fixture-refresh-daikin", new DaikinSecrets(afterRotation, current).Open(Owner, daikinGrant).RefreshToken);
            await rotatedStore.LoadProviderAsync("ewelink", null, null, freshRing, default);
            // The audit never holds a value.
            var auditText = string.Join("|", await db.QueryAsync<string>(
                "SELECT CONCAT_WS(',',actor,provider,setting,action) FROM configuration_audit"));
            Assert.DoesNotContain("fixture-refresh", auditText);
            Assert.DoesNotContain("refreshed-grant", auditText);

            async Task AssertUnchanged()
            {
                Assert.Equal(legacyDaikin, (await daikinStore.AccountAsync(default))!.Envelope);
                Assert.Equal(legacyEwelink, (await ewelinkStore.AccountAsync(default))!.Envelope);
                Assert.Equal(nonces, await Count(db, "configuration_nonces"));
                Assert.Equal(audits, await Count(db, "configuration_audit"));
            }
        }
        finally
        {
            vaultDirectory.Delete(recursive: true);
            protectionDirectory.Delete(recursive: true);
        }
    }

    private static Task<int> Count(MySqlConnection db, string table) => db.ExecuteScalarAsync<int>($"SELECT COUNT(*) FROM {table}");

    private sealed class GrantsMySqlFact : FactAttribute
    {
        public GrantsMySqlFact()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for a disposable, empty homeautomation_grants_test schema.";
        }
    }
}
