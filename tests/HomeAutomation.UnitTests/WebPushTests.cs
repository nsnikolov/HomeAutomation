using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.WebPush;

namespace HomeAutomation.UnitTests;

/// <summary>Web Push message encryption (RFC 8291), the VAPID token (RFC 8292), endpoint allow-list and the push preferences.</summary>
public sealed class WebPushTests
{
    private static byte[] B(string text) => WebPushCrypto.FromBase64Url(text);

    [Fact]
    public void EncryptsTheRfc8291ExampleExactly()
    {
        // RFC 8291, Appendix A.
        var senderPublic = B("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256, D = B("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),
            Q = new ECPoint { X = senderPublic[1..33], Y = senderPublic[33..] },
        });
        var body = WebPushCrypto.Encrypt(Encoding.UTF8.GetBytes("When I grow up, I want to be a watermelon"),
            B("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"), B("BTBZMqHH6r4Tts7J_aSIgg"), sender,
            B("DGv6ra1nlYgDCS1FRnbzlw"));
        Assert.Equal("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN",
            WebPushCrypto.Base64Url(body));
    }

    [Fact]
    public void ARandomMessageDecryptsWithTheSubscriptionKey()
    {
        using var browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var browserPublic = WebPushCrypto.PublicKey(browser);
        var auth = RandomNumberGenerator.GetBytes(16);
        var payload = Encoding.UTF8.GetBytes("""{"title":"Отпадане на мрежата","url":"/properties/1/alerts"}""");
        var body = WebPushCrypto.Encrypt(payload, browserPublic, auth);
        Assert.Equal(payload, Decrypt(body, browser, browserPublic, auth));
        // Every message has its own salt and sender key.
        Assert.NotEqual(body[..16], WebPushCrypto.Encrypt(payload, browserPublic, auth)[..16]);
        Assert.Throws<CryptographicException>(() => WebPushCrypto.Encrypt(payload, browserPublic[..64], auth));
    }

    [Fact]
    public void TheVapidTokenIsSignedForThePushServiceOrigin()
    {
        var (privateKey, publicKey) = WebPushCrypto.NewKeyPair();
        var now = new DateTimeOffset(2026, 12, 5, 8, 0, 0, TimeSpan.Zero);
        var header = WebPushCrypto.Authorization("https://fcm.googleapis.com/fcm/send/abc:def", "mailto:push@home-automation.invalid", privateKey, publicKey, now);
        Assert.StartsWith("vapid t=", header);
        Assert.EndsWith($", k={WebPushCrypto.Base64Url(publicKey)}", header);
        var token = header["vapid t=".Length..header.IndexOf(", k=", StringComparison.Ordinal)].Split('.');
        var claims = JsonDocument.Parse(B(token[1])).RootElement;
        Assert.Equal("https://fcm.googleapis.com", claims.GetProperty("aud").GetString());
        Assert.Equal(now.AddHours(12).ToUnixTimeSeconds(), claims.GetProperty("exp").GetInt64());
        Assert.Equal("mailto:push@home-automation.invalid", claims.GetProperty("sub").GetString());
        using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..] } });
        Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes($"{token[0]}.{token[1]}"), B(token[2]), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public void OnlyHttpsEndpointsOfKnownPushServicesAreAccepted()
    {
        var options = new WebPushOptions();
        Assert.True(options.Allows("https://fcm.googleapis.com/fcm/send/abc"));
        Assert.True(options.Allows("https://web.push.apple.com/QGuQ"));
        Assert.True(options.Allows("https://updates.push.services.mozilla.com/wpush/v2/x"));
        Assert.False(options.Allows("http://fcm.googleapis.com/fcm/send/abc"));
        Assert.False(options.Allows("https://fcm.googleapis.com:8443/fcm/send/abc"));
        Assert.False(options.Allows("https://127.0.0.1/fcm/send"));
        Assert.False(options.Allows("https://evil.example/fcm.googleapis.com"));
        Assert.True(new WebPushOptions { AllowedHosts = ["push.example.org"] }.Allows("https://push.example.org/x"));
    }

    [Fact]
    public void PushPreferencesFilterByTypeSeverityAndQuietHours()
    {
        var defaults = new PushPreferences(Enabled: true);
        var noon = TimeSpan.FromHours(12);
        Assert.Equal((false, "disabled"), new PushPreferences().Decide("gridEpisode", AlertSeverity.Info, true, noon));
        Assert.True(defaults.Decide("gridEpisode", AlertSeverity.Info, true, noon).Send);
        Assert.True(defaults.Decide("automationProblem", AlertSeverity.Warning, true, noon).Send);
        Assert.True(defaults.Decide("report", AlertSeverity.Info, true, noon).Send);
        Assert.Equal((false, "filtered"), defaults.Decide("surplusEpisode", AlertSeverity.Info, true, noon));
        // Info incidents (like the noisy “test” rule) stay off; Warning and Critical go out unless the user turned that event off.
        Assert.Equal((false, "filtered"), defaults.Decide("incident", AlertSeverity.Info, true, noon));
        Assert.True(defaults.Decide("incident", AlertSeverity.Warning, true, noon).Send);
        Assert.False(defaults.Decide("incident", AlertSeverity.Critical, false, noon).Send);
        Assert.True((defaults with { SurplusEpisodes = true }).Decide("surplusEpisode", AlertSeverity.Info, true, noon).Send);
        // Quiet hours over midnight hold everything but Critical.
        var quiet = defaults with { QuietHours = true, QuietFrom = "22:00", QuietTo = "07:00" };
        Assert.Equal((false, "quietHours"), quiet.Decide("report", AlertSeverity.Info, true, TimeSpan.FromHours(23)));
        Assert.Equal((false, "quietHours"), quiet.Decide("gridEpisode", AlertSeverity.Warning, true, TimeSpan.FromHours(6.5)));
        Assert.True(quiet.Decide("incident", AlertSeverity.Critical, true, TimeSpan.FromHours(3)).Send);
        Assert.True(quiet.Decide("report", AlertSeverity.Info, true, TimeSpan.FromHours(7)).Send);
        Assert.True((quiet with { QuietFrom = "13:00", QuietTo = "15:00" }).InQuietHours(TimeSpan.FromHours(14)));
        Assert.False((quiet with { QuietFrom = "8" }).Valid);
        // Routing adds the push channel only once push is on.
        Assert.DoesNotContain("push", NotificationPreferences.Default.Route(AlertSeverity.Critical, NotificationKind.Activated).Channels);
        Assert.Contains("push", (NotificationPreferences.Default with { Push = defaults }).Route(AlertSeverity.Info, NotificationKind.Activated).Channels);
    }

    /// <summary>The browser's side of RFC 8291, for the round trip.</summary>
    internal static byte[] Decrypt(byte[] body, ECDiffieHellman browser, byte[] browserPublic, byte[] auth)
    {
        var salt = body[..16];
        var idLength = body[20];
        var senderPublic = body[21..(21 + idLength)];
        using var sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = senderPublic[1..33], Y = senderPublic[33..] },
        });
        var shared = browser.DeriveRawSecretAgreement(sender.PublicKey);
        var info = Encoding.ASCII.GetBytes("WebPush: info\0").Concat(browserPublic).Concat(senderPublic).ToArray();
        var ikm = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, auth, info);
        var prk = HKDF.Extract(HashAlgorithmName.SHA256, ikm, salt);
        var key = HKDF.Expand(HashAlgorithmName.SHA256, prk, 16, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"));
        var nonce = HKDF.Expand(HashAlgorithmName.SHA256, prk, 12, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"));
        var record = body[(21 + idLength)..];
        var plaintext = new byte[record.Length - 16];
        using (var aes = new AesGcm(key, 16)) aes.Decrypt(nonce, record[..^16], record[^16..], plaintext);
        Assert.Equal(0x02, plaintext[^1]);
        return plaintext[..^1];
    }
}
