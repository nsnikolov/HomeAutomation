using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Configuration;
using HomeAutomation.Infrastructure.MySql;
using MySqlConnector;
using static HomeAutomation.Infrastructure.MySql.Database;

namespace HomeAutomation.Infrastructure.WebPush;

public sealed class WebPushOptions
{
    /// <summary>The VAPID contact (mailto: or https:) the push services see; set it to a real address in deployment.</summary>
    public string Subject { get; set; } = "mailto:push@home-automation.invalid";
    /// <summary>How long a push service keeps an undelivered message.</summary>
    public int TimeToLiveSeconds { get; set; } = 4 * 3600;
    /// <summary>Push service hosts a subscription may point at, beyond the browser vendors' (exact host or a .suffix).</summary>
    public string[] AllowedHosts { get; set; } = [];

    internal static readonly string[] VendorHosts =
        ["fcm.googleapis.com", "android.googleapis.com", "updates.push.services.mozilla.com", ".push.apple.com", ".notify.windows.com"];

    /// <summary>Only HTTPS endpoints of known push services are accepted, so the server never posts to an arbitrary address.</summary>
    public bool Allows(string endpoint) =>
        Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort &&
        VendorHosts.Concat(AllowedHosts).Any(host => host.StartsWith('.') ? uri.Host.EndsWith(host, StringComparison.OrdinalIgnoreCase)
            : string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The VAPID signing key: an installation-wide profile in the configuration vault (provider webpush, scope 0). The private scalar is sealed
/// with the external vault key like other secrets (nonce reserved, audited, rotated with the vault key); the public key is an identifier.
/// It is created on first use and cached; without the vault key push is unavailable and says why.
/// </summary>
public sealed class WebPushKeys(Database database, ConfigurationVaultOptions vault, TimeProvider clock)
{
    public const string Provider = "webpush";
    public const string Slot = "vapidPrivateKey";
    public const string PublicIdentifier = "vapidPublicKey";
    private readonly ConfigurationKeys keys = new(vault);
    private readonly SemaphoreSlim gate = new(1, 1);
    private (byte[] Private, byte[] Public)? cached;

    public async Task<PushKeyView> ViewAsync(CancellationToken ct)
    {
        try
        {
            return await GetAsync(ct) is { } pair ? new PushKeyView(true, WebPushCrypto.Base64Url(pair.Public))
                : new PushKeyView(false, null, "Push needs the configuration vault key (ConfigurationVault:KeyDirectory and ActiveKeyId).");
        }
        catch (CryptographicException) { return new PushKeyView(false, null, "The push key in the configuration vault cannot be opened with the current vault key."); }
    }

    /// <summary>The key pair, created when missing; null when the vault key is unavailable.</summary>
    public async Task<(byte[] Private, byte[] Public)?> GetAsync(CancellationToken ct)
    {
        if (cached is { } known) return known;
        await gate.WaitAsync(ct);
        try
        {
            if (cached is { } again) return again;
            await using var db = await database.OpenAsync(ct);
            if (await ReadAsync(db, null, ct) is { } stored) return cached = stored;
            if (!keys.Available() || keys.ActiveKeyId is not { } keyId) return null;
            var (privateKey, publicKey) = WebPushCrypto.NewKeyPair();
            try
            {
                await using var tx = await db.BeginTransactionAsync(ct);
                var nonce = ConfigurationKeys.NewNonce();
                await db.ExecuteAsync(Query("INSERT INTO configuration_nonces(key_id,nonce) VALUES(@keyId,@nonce)", ct, new { keyId, nonce }, tx));
                var envelope = keys.Seal(0, Provider, Slot, privateKey, keyId, nonce);
                var inserted = await db.ExecuteAsync(Query("""
                    INSERT IGNORE INTO configuration_profiles(scope_id,property_id,provider,revision,poll_seconds,credentials,identifiers)
                    VALUES(0,NULL,@provider,1,86400,@credentials,@identifiers)
                    """, ct, new
                {
                    provider = Provider, credentials = JsonSerializer.Serialize(new Dictionary<string, CredentialEnvelope> { [Slot] = envelope }),
                    identifiers = JsonSerializer.Serialize(new Dictionary<string, string> { [PublicIdentifier] = WebPushCrypto.Base64Url(publicKey) }),
                }, tx));
                if (inserted == 1)
                    await db.ExecuteAsync(Query("""
                        INSERT INTO configuration_audit(occurred_at_utc,actor,property_id,provider,setting,action)
                        VALUES(@now,'system:webpush',NULL,@provider,@setting,'created')
                        """, ct, new { now = clock.GetUtcNow().UtcDateTime, provider = Provider, setting = Slot }, tx));
                await tx.CommitAsync(ct);
            }
            finally { CryptographicOperations.ZeroMemory(privateKey); }
            // Another instance may have won the race: always use the stored key.
            return cached = await ReadAsync(db, null, ct);
        }
        finally { gate.Release(); }
    }

    private async Task<(byte[] Private, byte[] Public)?> ReadAsync(MySqlConnection db, MySqlTransaction? tx, CancellationToken ct)
    {
        var row = await db.QuerySingleOrDefaultAsync<(string Credentials, string? Identifiers)?>(Query(
            "SELECT credentials, identifiers FROM configuration_profiles WHERE scope_id = 0 AND provider = @provider", ct, new { provider = Provider }, tx));
        if (row is not { } profile) return null;
        var envelopes = JsonSerializer.Deserialize<Dictionary<string, CredentialEnvelope>>(profile.Credentials);
        var identifiers = profile.Identifiers is null ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(profile.Identifiers);
        if (envelopes?.GetValueOrDefault(Slot) is not { } sealedKey || identifiers?.GetValueOrDefault(PublicIdentifier) is not { } publicText)
            throw new CryptographicException("The stored push key is incomplete.");
        return (keys.Open(0, Provider, Slot, sealedKey), WebPushCrypto.FromBase64Url(publicText));
    }
}

public interface IWebPushSender
{
    Task<PushOutcome> SendAsync(string endpoint, string p256dh, string auth, PushMessage message, CancellationToken ct);
}

/// <summary>Encrypts a message for one subscription and posts it to the push service with the VAPID authorization. Logs nothing about content.</summary>
public sealed class WebPushSender(Func<HttpClient> client, WebPushKeys keys, WebPushOptions options, TimeProvider clock) : IWebPushSender
{
    public async Task<PushOutcome> SendAsync(string endpoint, string p256dh, string auth, PushMessage message, CancellationToken ct)
    {
        if (await keys.GetAsync(ct) is not { } pair) return new PushOutcome("failed");
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { title = message.Title, body = message.Body, url = message.Url, tag = message.Tag });
        var body = WebPushCrypto.Encrypt(payload, WebPushCrypto.FromBase64Url(p256dh), WebPushCrypto.FromBase64Url(auth));
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation("TTL", options.TimeToLiveSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        request.Headers.TryAddWithoutValidation("Urgency", message.Urgency);
        var topic = new string(message.Tag.Where(char.IsAsciiLetterOrDigit).Take(32).ToArray());
        if (topic.Length > 0) request.Headers.TryAddWithoutValidation("Topic", topic);
        request.Headers.TryAddWithoutValidation("Authorization", WebPushCrypto.Authorization(endpoint, options.Subject, pair.Private, pair.Public, clock.GetUtcNow()));
        using var response = await client().SendAsync(request, ct);
        var status = (int)response.StatusCode;
        return response.StatusCode switch
        {
            HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.Accepted => new PushOutcome("sent", status),
            HttpStatusCode.NotFound or HttpStatusCode.Gone => new PushOutcome("gone", status),
            HttpStatusCode.TooManyRequests => new PushOutcome("throttled", status),
            _ => new PushOutcome("failed", status),
        };
    }
}

/// <summary>Sends one message to every active subscription of a user, revoking those the push service reports as gone (404/410).</summary>
public sealed class WebPushDelivery(Database database, IWebPushSender sender, TimeProvider clock)
{
    public async Task<PushTestResult> SendAsync(string user, PushMessage message, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var subscriptions = (await db.QueryAsync<(long Id, string Endpoint, string P256dh, string Auth)>(Query("""
            SELECT id, endpoint, p256dh, auth FROM push_subscriptions WHERE user_id = @user AND revoked_at_utc IS NULL ORDER BY id LIMIT 20
            """, ct, new { user }))).ToArray();
        int sent = 0, removed = 0, failed = 0;
        foreach (var subscription in subscriptions)
        {
            PushOutcome outcome;
            try { outcome = await sender.SendAsync(subscription.Endpoint, subscription.P256dh, subscription.Auth, message, ct); }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or CryptographicException or FormatException && !ct.IsCancellationRequested)
            {
                outcome = new PushOutcome(error is CryptographicException or FormatException ? "gone" : "failed");
            }
            var now = clock.GetUtcNow().UtcDateTime;
            switch (outcome.Status)
            {
                case "sent":
                    sent++;
                    await db.ExecuteAsync(Query("UPDATE push_subscriptions SET last_success_at_utc = @now, failures = 0 WHERE id = @Id", ct,
                        new { now, subscription.Id }));
                    break;
                case "gone":
                    removed++;
                    await db.ExecuteAsync(Query("""
                        UPDATE push_subscriptions SET revoked_at_utc = @now, revoked_reason = 'expired' WHERE id = @Id AND revoked_at_utc IS NULL
                        """, ct, new { now, subscription.Id }));
                    break;
                default:
                    failed++;
                    await db.ExecuteAsync(Query("""
                        UPDATE push_subscriptions SET last_failure_at_utc = @now, failures = failures + 1 WHERE id = @Id
                        """, ct, new { now, subscription.Id }));
                    break;
            }
        }
        return new PushTestResult(sent, removed, failed);
    }
}

/// <summary>Subscriptions per user and device, the public key for the browser, and the test message.</summary>
public sealed class WebPushStore(Database database, WebPushKeys keys, WebPushDelivery delivery, WebPushOptions options, TimeProvider clock) : IWebPush
{
    public Task<PushKeyView> KeyAsync(CancellationToken ct) => keys.ViewAsync(ct);

    public async Task<IReadOnlyList<PushSubscriptionView>> SubscriptionsAsync(string user, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var rows = await db.QueryAsync<(long Id, string Label, string Endpoint, DateTime Created, DateTime? Success, DateTime? Failure, int Failures)>(Query("""
            SELECT id, label, endpoint, created_at_utc, last_success_at_utc, last_failure_at_utc, failures FROM push_subscriptions
            WHERE user_id = @user AND revoked_at_utc IS NULL ORDER BY created_at_utc, id
            """, ct, new { user }));
        return rows.Select(row => new PushSubscriptionView(row.Id, row.Label, new Uri(row.Endpoint).Host, Utc(row.Created), Utc(row.Success), Utc(row.Failure),
            row.Failures)).ToArray();
    }

    public async Task<ManagementResult> SubscribeAsync(string user, PushSubscriptionRequest request, CancellationToken ct)
    {
        if (request?.Endpoint is not { Length: > 0 and <= 1000 } endpoint || !options.Allows(endpoint))
            return ManagementResult.Fail(ManagementStatus.Invalid, "The subscription must point at a known push service over HTTPS.");
        try
        {
            if (WebPushCrypto.FromBase64Url(request.Keys?.P256dh ?? "") is not { Length: 65 } point || point[0] != 0x04 ||
                WebPushCrypto.FromBase64Url(request.Keys!.Auth ?? "") is not { Length: 16 })
                return ManagementResult.Fail(ManagementStatus.Invalid, "The subscription keys are invalid.");
        }
        catch (FormatException) { return ManagementResult.Fail(ManagementStatus.Invalid, "The subscription keys are invalid."); }
        if (await keys.GetAsync(ct) is null) return ManagementResult.Fail(ManagementStatus.SchemaPending, "Push needs the configuration vault key.");
        var label = string.IsNullOrWhiteSpace(request.Label) ? "Устройство" : request.Label.Trim();
        if (label.Length > 80) label = label[..80];
        var now = clock.GetUtcNow().UtcDateTime;
        await using var db = await database.OpenAsync(ct);
        await using var tx = await db.BeginTransactionAsync(ct);
        // The same browser subscription moves to the user who registers it now (a shared device), and comes back after a removal.
        await db.ExecuteAsync(Query("""
            INSERT INTO push_subscriptions (user_id, endpoint, endpoint_hash, p256dh, auth, label, created_at_utc)
            VALUES (@user, @endpoint, @hash, @p256dh, @auth, @label, @now) AS incoming
            ON DUPLICATE KEY UPDATE user_id = incoming.user_id, endpoint = incoming.endpoint, p256dh = incoming.p256dh, auth = incoming.auth,
                label = incoming.label, created_at_utc = incoming.created_at_utc, failures = 0, revoked_at_utc = NULL, revoked_reason = NULL
            """, ct, new
        {
            user, endpoint, hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint))), p256dh = request.Keys!.P256dh,
            auth = request.Keys.Auth, label, now,
        }, tx));
        var id = await db.ExecuteScalarAsync<long>(Query("SELECT id FROM push_subscriptions WHERE endpoint_hash = @hash", ct,
            new { hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(endpoint))) }, tx));
        // Subscribing turns push on, with the default choice of what is sent, unless the user already chose.
        var preferences = (await NotificationStore.PreferencesAsync(db, tx, [user], ct))[user];
        if (preferences.Push is not { Enabled: true })
            await db.ExecuteAsync(Query("""
                INSERT INTO notification_preferences (user_id, settings, updated_at_utc) VALUES (@user, @settings, @now) AS incoming
                ON DUPLICATE KEY UPDATE settings = incoming.settings, updated_at_utc = incoming.updated_at_utc
                """, ct, new { user, settings = AlertJson.Write(preferences with { Push = (preferences.Push ?? new PushPreferences()) with { Enabled = true } }), now },
                tx));
        await tx.CommitAsync(ct);
        return ManagementResult.Done(id);
    }

    public async Task<ManagementResult> RemoveAsync(string user, long subscription, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var changed = await db.ExecuteAsync(Query("""
            UPDATE push_subscriptions SET revoked_at_utc = @now, revoked_reason = 'removed' WHERE id = @subscription AND user_id = @user AND revoked_at_utc IS NULL
            """, ct, new { now = clock.GetUtcNow().UtcDateTime, subscription, user }));
        return changed == 1 ? ManagementResult.Done(subscription) : ManagementResult.Fail(ManagementStatus.NotFound, "The device is not subscribed.");
    }

    public Task<PushTestResult> TestAsync(string user, CancellationToken ct) =>
        delivery.SendAsync(user, new PushMessage("Тестово известие", "Push известията работят на това устройство.", "/", "test"), ct);
}

/// <summary>
/// The push notification channel. It decides per recipient whether a notification goes out (type, minimum severity, quiet hours in the
/// property's time zone) and sends it to every subscribed device. Notifications of automation incidents are typed by their family: grid outage
/// episodes, surplus episodes, other episodes, or automation problems (failed commands and restores, failed effect checks).
/// </summary>
public sealed class WebPushChannel(Database database, WebPushDelivery delivery) : INotificationChannel
{
    public string Name => NotificationPreferences.PushChannel;

    public async Task<ChannelResult> DeliverAsync(NotificationMessage message, CancellationToken ct)
    {
        await using var db = await database.OpenAsync(ct);
        var preferences = (await NotificationStore.PreferencesAsync(db, null, [message.UserId], ct))[message.UserId];
        var category = await CategoryAsync(db, message, ct);
        var zone = await db.ExecuteScalarAsync<string?>(Query("SELECT time_zone FROM properties WHERE id = @PropertyId", ct, new { message.PropertyId }))
            is { } id && TelemetryHoldPolicy.Zone(id) is { } found ? found : TimeZoneInfo.Utc;
        var (send, reason) = (preferences.Push ?? new PushPreferences()).Decide(category, message.Severity, preferences.Wants(message.Kind),
            TimeZoneInfo.ConvertTime(message.CreatedAt, zone).TimeOfDay);
        if (!send) return new ChannelResult("suppressed", reason);
        var result = await delivery.SendAsync(message.UserId, new PushMessage(message.Title, message.Body, message.Url, $"n{message.NotificationId}",
            message.Severity == AlertSeverity.Critical || category == NotificationCategories.GridEpisode ? "high" : "normal"), ct);
        return result switch
        {
            { Sent: > 0 } => new ChannelResult("sent"),
            { Failed: > 0 } => new ChannelResult("failed", "pushFailed"),
            { Removed: > 0 } => new ChannelResult("unsupported", "expired"),
            _ => new ChannelResult("unsupported", "noSubscription"),
        };
    }

    /// <summary>The notification's category; incident notifications of automations are typed by their correlation family.</summary>
    internal static async Task<string> CategoryAsync(MySqlConnection db, NotificationMessage message, CancellationToken ct)
    {
        if (message.Category != NotificationCategories.Incident || message.IncidentId is not { } incident) return message.Category;
        var key = await db.ExecuteScalarAsync<string?>(Query("SELECT correlation_key FROM alert_incidents WHERE id = @incident", ct, new { incident }));
        if (key?.StartsWith("automation.rule:", StringComparison.Ordinal) == true) return NotificationCategories.AutomationProblem;
        if (key?.StartsWith("automation.episode:", StringComparison.Ordinal) != true) return NotificationCategories.Incident;
        // Within an episode, an escalation is a problem: a device not restored, or a failed effect check.
        if (message.Kind == NotificationKind.Escalated) return NotificationCategories.AutomationProblem;
        var template = long.TryParse(key["automation.episode:".Length..], out var rule)
            ? await db.ExecuteScalarAsync<string?>(Query("SELECT template_code FROM automation_rules WHERE id = @rule", ct, new { rule })) : null;
        return template switch
        {
            AutomationTemplates.GridOutageEpisodeCode => NotificationCategories.GridEpisode,
            AutomationTemplates.SolarSurplusEpisodeCode => NotificationCategories.SurplusEpisode,
            _ => NotificationCategories.AutomationEpisode,
        };
    }
}
