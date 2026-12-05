using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using HomeAutomation.Application;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Configuration;
using HomeAutomation.Infrastructure.MySql;
using HomeAutomation.Infrastructure.WebPush;
using MySqlConnector;

namespace HomeAutomation.UnitTests;

/// <summary>
/// Web Push on a disposable MySQL schema with a temporary vault key and mocked push services: the VAPID key in the vault, subscribing and
/// removing devices, revoking expired subscriptions, the channel's type, severity and quiet-hour filters, and the daily summary's content.
/// No request leaves the process.
/// </summary>
public sealed class WebPushMySqlTests : IDisposable
{
    private const string Variable = "HOMEAUTOMATION_PUSH_TEST_MYSQL";
    private static readonly DateTimeOffset Noon = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero); // 12:00 in Sofia
    private readonly string keyDirectory = Path.Combine(Path.GetTempPath(), "ha-push-test-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(keyDirectory)) Directory.Delete(keyDirectory, recursive: true);
    }

    [PushMySqlFact]
    public async Task KeepsTheKeyInTheVaultSubscribesDevicesFiltersDeliveriesAndRevokesExpiredOnes()
    {
        var builder = new MySqlConnectionStringBuilder(Environment.GetEnvironmentVariable(Variable)!);
        Assert.Equal("homeautomation_push_test", builder.Database);
        var database = new Database(builder.ConnectionString);
        var migrations = new Migrations(database);
        await migrations.ApplyAsync(default);
        Assert.True(await migrations.VerifyWebPushAsync(default));
        Directory.CreateDirectory(keyDirectory);
        await File.WriteAllBytesAsync(Path.Combine(keyDirectory, "push-test.key"), RandomNumberGenerator.GetBytes(32));
        var vault = new ConfigurationVaultOptions { KeyDirectory = keyDirectory, ActiveKeyId = "push-test" };
        var clock = new ManualClock(Noon);
        await using var db = await database.OpenAsync(default);
        await db.ExecuteAsync("DELETE FROM configuration_profiles WHERE scope_id = 0 AND provider = 'webpush'");

        // The key pair is created once, sealed in the vault, audited, and read back by another instance.
        var keys = new WebPushKeys(database, vault, clock);
        var view = await keys.ViewAsync(default);
        Assert.True(view.Available);
        Assert.Equal(87, view.PublicKey!.Length);
        Assert.Equal(view.PublicKey, (await new WebPushKeys(database, vault, clock).ViewAsync(default)).PublicKey);
        var stored = await db.QuerySingleAsync<(string Credentials, string Identifiers)>(
            "SELECT credentials, identifiers FROM configuration_profiles WHERE scope_id = 0 AND provider = 'webpush'");
        Assert.Contains("\"Ciphertext\"", stored.Credentials);
        Assert.Contains(view.PublicKey, stored.Identifiers);
        Assert.Equal(1L, await db.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM configuration_audit WHERE provider = 'webpush' AND action = 'created'"));
        Assert.False((await new WebPushKeys(database, new ConfigurationVaultOptions(), clock).ViewAsync(default)).Available);

        var property = await db.ExecuteScalarAsync<long>("""
            INSERT INTO properties(site_key,name,time_zone) VALUES(@key,'Push fixture','Europe/Sofia'); SELECT LAST_INSERT_ID();
            """, new { key = Guid.NewGuid().ToString("N") });
        var owner = Guid.NewGuid().ToString("D");
        var other = Guid.NewGuid().ToString("D");
        foreach (var user in new[] { owner, other })
            await db.ExecuteAsync("""
                INSERT INTO identity_users (id, email, normalized_email, password_hash, security_stamp, concurrency_stamp)
                VALUES (@user, CONCAT(@user, '@example.test'), UPPER(CONCAT(@user, '@example.test')), 'x', 'x', 'x');
                """, new { user });
        await db.ExecuteAsync("INSERT INTO property_memberships (property_id, user_id, role_code) VALUES (@property, @owner, 'Owner')", new { property, owner });

        var sender = new FakeSender();
        var options = new WebPushOptions();
        var delivery = new WebPushDelivery(database, sender, clock);
        var store = new WebPushStore(database, keys, delivery, options, clock);
        using var phone = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var keysOf = new PushSubscriptionKeys(WebPushCrypto.Base64Url(WebPushCrypto.PublicKey(phone)), WebPushCrypto.Base64Url(RandomNumberGenerator.GetBytes(16)));
        const string android = "https://fcm.googleapis.com/fcm/send/phone-token";
        const string laptop = "https://updates.push.services.mozilla.com/wpush/v2/laptop-token";
        Assert.Equal(ManagementStatus.Invalid, (await store.SubscribeAsync(owner, new("https://evil.example/push", keysOf), default)).Status);
        Assert.Equal(ManagementStatus.Invalid, (await store.SubscribeAsync(owner, new(android, keysOf with { Auth = "short" }), default)).Status);
        Assert.Equal(ManagementStatus.Done, (await store.SubscribeAsync(owner, new(android, keysOf, "Телефон (Chrome, Android)"), default)).Status);
        Assert.Equal(ManagementStatus.Done, (await store.SubscribeAsync(owner, new(laptop, keysOf, "Лаптоп"), default)).Status);
        var devices = await store.SubscriptionsAsync(owner, default);
        Assert.Equal([("Телефон (Chrome, Android)", "fcm.googleapis.com"), ("Лаптоп", "updates.push.services.mozilla.com")],
            devices.Select(device => (device.Label, device.Service)));
        // Subscribing turned push on with the defaults.
        var preferences = await new NotificationStore(database, clock, migrations).PreferencesAsync(owner, default);
        Assert.Equal(new PushPreferences(Enabled: true), preferences.Push);

        // A test reaches both devices; the push service then reports the laptop's subscription as gone (410) and it is revoked.
        Assert.Equal(new PushTestResult(2, 0, 0), await store.TestAsync(owner, default));
        sender.Status[laptop] = "gone";
        Assert.Equal(new PushTestResult(1, 1, 0), await store.TestAsync(owner, default));
        Assert.Equal("Телефон (Chrome, Android)", Assert.Single(await store.SubscriptionsAsync(owner, default)).Label);
        Assert.Equal("expired", await db.ExecuteScalarAsync<string>("SELECT revoked_reason FROM push_subscriptions WHERE endpoint = @laptop", new { laptop }));
        // Only the owner of a subscription removes it; subscribing again brings it back.
        var phoneId = devices[0].Id;
        Assert.Equal(ManagementStatus.NotFound, (await store.RemoveAsync(other, phoneId, default)).Status);
        Assert.Equal(ManagementStatus.Done, (await store.RemoveAsync(owner, phoneId, default)).Status);
        Assert.Empty(await store.SubscriptionsAsync(owner, default));
        await store.SubscribeAsync(owner, new(android, keysOf, "Телефон"), default);
        sender.Messages.Clear();

        // The channel: the daily summary goes out with its text and link; an Info incident does not; Warning does; an automation failure
        // does; an unknown automation episode does not (off by default).
        var channel = new WebPushChannel(database, delivery);
        var dispatcher = new NotificationDispatcher(database, [channel], new NoLive(), clock, new AlertOptions(), migrations);
        var today = new EnergyDay(new DateOnly(2026, 12, 4), Noon, Noon, true, new(17, "measured"), new(11, "measured"), new(1.2, "estimated", 0.98),
            EnergyAmount.None, EnergyAmount.None, [], 1, 2.5, 5, false, Noon, 0.891);
        var summary = EnergyReportMath.Summary(today, EnergyReportMath.Cost(today, 0.25m));
        async Task<long> Notify(AlertSeverity severity, string category, string? correlation = null, string? link = null, NotificationKind kind = NotificationKind.Activated,
            string title = "Title", string? body = null)
        {
            await using var tx = await db.BeginTransactionAsync();
            long? incident = null;
            if (correlation is not null)
            {
                await db.ExecuteAsync("""
                    INSERT INTO alert_incidents (property_id, correlation_key, title, status, severity, original_severity, max_severity, started_at_utc,
                        last_changed_at_utc) VALUES (@property, @correlation, 'x', 'active', 'warning', 'warning', 'warning', @now, @now)
                    """, new { property, correlation, now = Noon.UtcDateTime }, tx);
                incident = await db.ExecuteScalarAsync<long>("SELECT LAST_INSERT_ID()", transaction: tx);
            }
            var id = await NotificationWriter.CreateAsync(db, tx, property, incident, null, kind, severity, title, body ?? title, category, link, clock.GetUtcNow(), default);
            await tx.CommitAsync();
            await dispatcher.DispatchAsync(new AlertEvaluationResult(property, false, [id]), default);
            return id;
        }
        async Task<(string Status, string? Reason)> Delivery(long id) => await db.QuerySingleAsync<(string, string?)>(
            "SELECT status, reason FROM notification_deliveries WHERE notification_id = @id AND channel = 'push'", new { id });

        var report = await Notify(AlertSeverity.Info, NotificationCategories.Report, link: $"/properties/{property}/report?date=2026-12-04",
            title: "Енергиен отчет за 04.12.2026", body: summary);
        Assert.Equal(("sent", null), await Delivery(report));
        var message = Assert.Single(sender.Messages);
        Assert.Equal(("Енергиен отчет за 04.12.2026", $"/properties/{property}/report?date=2026-12-04&notification={report}", "normal"),
            (message.Message.Title, message.Message.Url, message.Message.Urgency));
        Assert.Equal("Солар 17,0 kWh · консумация 11,0 kWh · внос ~1,2 kWh (0,30 €) · дял на солара 100% · без внос ~89% · бойлер от излишък 2,5 ч",
            message.Message.Body);
        Assert.Equal(("suppressed", "filtered"), await Delivery(await Notify(AlertSeverity.Info, NotificationCategories.Incident, "rule:1")));
        var warning = await Notify(AlertSeverity.Warning, NotificationCategories.Incident, "grid.outage");
        Assert.Equal(("sent", null), await Delivery(warning));
        var incidentId = await db.ExecuteScalarAsync<long>("SELECT incident_id FROM notifications WHERE id = @warning", new { warning });
        Assert.Equal($"/properties/{property}/alerts?incident={incidentId}&notification={warning}", sender.Messages[^1].Message.Url);
        Assert.Equal(("sent", null), await Delivery(await Notify(AlertSeverity.Warning, NotificationCategories.Incident, "automation.rule:5")));
        Assert.Equal(("suppressed", "filtered"), await Delivery(await Notify(AlertSeverity.Info, NotificationCategories.Incident, "automation.episode:999")));
        Assert.Equal(("sent", null), await Delivery(await Notify(AlertSeverity.Warning, NotificationCategories.Incident, "automation.episode:998",
            kind: NotificationKind.Escalated)));

        // Quiet hours from 11:00 to 13:00 local hold everything but Critical; nothing is delivered later for a held message.
        await new NotificationStore(database, clock, migrations).SavePreferencesAsync(owner, preferences with
        {
            Push = new PushPreferences(Enabled: true, QuietHours: true, QuietFrom: "11:00", QuietTo: "13:00"),
        }, default);
        var sentBefore = sender.Messages.Count;
        Assert.Equal(("suppressed", "quietHours"), await Delivery(await Notify(AlertSeverity.Info, NotificationCategories.Report)));
        Assert.Equal(("sent", null), await Delivery(await Notify(AlertSeverity.Critical, NotificationCategories.Incident, "fire.alarm")));
        Assert.Equal(sentBefore + 1, sender.Messages.Count);
        Assert.Equal("high", sender.Messages[^1].Message.Urgency);
        // A page that does not know about push keeps the stored push choice when it saves the other preferences.
        await new NotificationStore(database, clock, migrations).SavePreferencesAsync(owner, preferences with { Push = null }, default);
        Assert.True((await new NotificationStore(database, clock, migrations).PreferencesAsync(owner, default)).Push!.QuietHours);

        // The real sender encrypts for the device and signs for the push service; a 410 maps to gone.
        var handler = new RecordingHandler();
        var real = new WebPushSender(() => new HttpClient(handler), keys, options, clock);
        var outcome = await real.SendAsync(android, keysOf.P256dh, keysOf.Auth, new PushMessage("Отпадане на мрежата", "Бойлер изключен", "/x", "n7", "high"), default);
        Assert.Equal(new PushOutcome("sent", 201), outcome);
        var request = handler.Requests.Single();
        Assert.Equal(("aes128gcm", "high", "14400", "n7"), (request.Encoding, request.Urgency, request.Ttl, request.Topic));
        Assert.StartsWith("vapid t=", request.Authorization);
        Assert.EndsWith($"k={view.PublicKey}", request.Authorization);
        var payload = JsonDocument.Parse(WebPushTests.Decrypt(request.Body, phone, WebPushCrypto.PublicKey(phone), WebPushCrypto.FromBase64Url(keysOf.Auth))).RootElement;
        Assert.Equal(("Отпадане на мрежата", "/x"), (payload.GetProperty("title").GetString(), payload.GetProperty("url").GetString()));
        handler.Status = HttpStatusCode.Gone;
        Assert.Equal("gone", (await real.SendAsync(android, keysOf.P256dh, keysOf.Auth, new PushMessage("t", "b", "/", "t"), default)).Status);
    }

    private sealed class FakeSender : IWebPushSender
    {
        public Dictionary<string, string> Status { get; } = [];
        public List<(string Endpoint, PushMessage Message)> Messages { get; } = [];
        public Task<PushOutcome> SendAsync(string endpoint, string p256dh, string auth, PushMessage message, CancellationToken ct)
        {
            var status = Status.GetValueOrDefault(endpoint, "sent");
            if (status == "sent") Messages.Add((endpoint, message));
            return Task.FromResult(new PushOutcome(status));
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public HttpStatusCode Status { get; set; } = HttpStatusCode.Created;
        public List<(string Encoding, string Urgency, string Ttl, string Topic, string Authorization, byte[] Body)> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((string.Join(",", request.Content!.Headers.ContentEncoding), request.Headers.GetValues("Urgency").Single(),
                request.Headers.GetValues("TTL").Single(), request.Headers.GetValues("Topic").Single(), request.Headers.GetValues("Authorization").Single(),
                await request.Content.ReadAsByteArrayAsync(ct)));
            return new HttpResponseMessage(Status);
        }
    }

    private sealed class NoLive : IAlertLiveNotifier
    {
        public Task IncidentsChangedAsync(long propertyId, CancellationToken ct) => Task.CompletedTask;
        public Task NotificationsChangedAsync(IReadOnlyCollection<string> users, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class PushMySqlFactAttribute : FactAttribute
    {
        public PushMySqlFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
                Skip = $"Set {Variable} for an empty disposable homeautomation_push_test schema.";
        }
    }
}
