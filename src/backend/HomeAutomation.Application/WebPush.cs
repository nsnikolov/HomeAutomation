namespace HomeAutomation.Application;

// Web Push to phones and desktop browsers (VAPID, RFC 8291/8292). Subscriptions belong to a user and a device; the signing key lives in the
// configuration vault. Nothing here is sent unless a user subscribed a device.

/// <param name="Available">False when the vault key is unavailable; Reason then explains it.</param>
public sealed record PushKeyView(bool Available, string? PublicKey, string? Reason = null);

public sealed record PushSubscriptionKeys(string P256dh, string Auth);

/// <summary>What the browser's PushManager returns, plus a readable device name.</summary>
public sealed record PushSubscriptionRequest(string Endpoint, PushSubscriptionKeys Keys, string? Label = null);

/// <param name="Service">The push service host, for example fcm.googleapis.com; the endpoint itself is never shown.</param>
public sealed record PushSubscriptionView(long Id, string Label, string Service, DateTimeOffset CreatedAt, DateTimeOffset? LastSuccessAt,
    DateTimeOffset? LastFailureAt, int Failures);

/// <param name="Sent">Devices that accepted the test, Removed: expired subscriptions that were revoked, Failed: the rest.</param>
public sealed record PushTestResult(int Sent, int Removed, int Failed);

public interface IWebPush
{
    Task<PushKeyView> KeyAsync(CancellationToken ct);
    Task<IReadOnlyList<PushSubscriptionView>> SubscriptionsAsync(string user, CancellationToken ct);
    /// <summary>Saves (or takes over) a subscription for the user and turns push on in their preferences.</summary>
    Task<ManagementResult> SubscribeAsync(string user, PushSubscriptionRequest request, CancellationToken ct);
    Task<ManagementResult> RemoveAsync(string user, long subscription, CancellationToken ct);
    Task<PushTestResult> TestAsync(string user, CancellationToken ct);
}

/// <summary>One push message: title, body, the page it opens and a tag that replaces an older message with the same tag.</summary>
public sealed record PushMessage(string Title, string Body, string Url, string Tag, string Urgency = "normal");

/// <summary>sent, gone (404/410: the subscription expired), throttled or failed.</summary>
public sealed record PushOutcome(string Status, int? HttpStatus = null);
