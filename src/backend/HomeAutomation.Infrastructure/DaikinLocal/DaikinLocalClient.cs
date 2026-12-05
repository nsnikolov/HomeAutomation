using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HomeAutomation.Domain;

namespace HomeAutomation.Infrastructure.DaikinLocal;

/// <summary>A local request that did not produce a usable answer. <see cref="Status"/> is a short code, never device data.</summary>
public sealed class DaikinLocalFailure(string status) : Exception(status)
{
    public string Status { get; } = status;
}

/// <summary>
/// Read-only client for the classic Daikin HTTP API (firmware 1.x–4.x adapters such as BRP069B). It can send nothing but a GET to
/// one of four fixed read paths on a private IPv4 address: there is no <c>set_*</c> path, no method parameter and no body.
/// Redirects are refused, a request times out after 3 seconds and a response may not exceed 8 KB.
/// </summary>
public sealed class DaikinLocalClient(HttpClient http)
{
    public const string BasicInfo = "common/basic_info";
    public const string ControlInfo = "aircon/get_control_info";
    public const string SensorInfo = "aircon/get_sensor_info";
    public const string WeekPower = "aircon/get_week_power";
    public static readonly IReadOnlyList<string> Paths = [BasicInfo, ControlInfo, SensorInfo, WeekPower];
    public const int MaximumBytes = 8 * 1024;
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(3);

    public static void Configure(HttpClient client)
    {
        client.Timeout = System.Threading.Timeout.InfiniteTimeSpan; // the per-request 3-second limit below applies
        client.MaxResponseContentBufferSize = MaximumBytes;
    }

    public static SocketsHttpHandler Handler() => new()
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false, ConnectTimeout = Timeout,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    /// <summary>GET one allowed read path and parse its <c>key=value</c> answer.</summary>
    public async Task<IReadOnlyDictionary<string, string>> GetAsync(string host, string path, CancellationToken ct)
    {
        if (!Paths.Contains(path, StringComparer.Ordinal))
            throw new ArgumentOutOfRangeException(nameof(path), "Only the read paths of the classic Daikin API are allowed.");
        if (!DaikinLocalOptions.TryPrivateAddress(host, out var address))
            throw new ArgumentException("Only a private (RFC 1918) IPv4 address may be read.", nameof(host));

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"http://{address}/{path}", UriKind.Absolute));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            var code = (int)response.StatusCode;
            if (code is >= 300 and < 400) throw new DaikinLocalFailure("redirect");
            if (code == 404) throw new DaikinLocalFailure("notSupported");
            if (code is < 200 or >= 300) throw new DaikinLocalFailure("http" + code.ToString(CultureInfo.InvariantCulture));
            if (response.Content.Headers.ContentLength > MaximumBytes) throw new DaikinLocalFailure("tooLarge");
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            var buffer = new byte[MaximumBytes + 1];
            var total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), limit.Token)) > 0)
            {
                total += read;
                if (total > MaximumBytes) throw new DaikinLocalFailure("tooLarge");
            }
            return DaikinLocalParser.Parse(Encoding.ASCII.GetString(buffer, 0, total));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new DaikinLocalFailure("timeout"); }
        catch (HttpRequestException error) when (error.Message.Contains("exceed", StringComparison.OrdinalIgnoreCase))
        {
            throw new DaikinLocalFailure("tooLarge");
        }
        catch (HttpRequestException) { throw new DaikinLocalFailure("unreachable"); }
    }
}

/// <summary>The <c>ret=OK,key=value,...</c> answers of the classic API.</summary>
public static partial class DaikinLocalParser
{
    [GeneratedRegex("^[a-z][a-z0-9_]{0,31}$")]
    private static partial Regex KeyPattern();

    /// <summary>
    /// Keys are lower-case identifiers, values at most 256 printable ASCII characters; malformed pairs are dropped. A repeated key
    /// or an answer other than <c>ret=OK</c> rejects the whole response.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Parse(string body)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in body.Trim().Split(','))
        {
            var separator = part.IndexOf('=');
            if (separator <= 0) continue;
            var key = part[..separator];
            var value = part[(separator + 1)..];
            if (!KeyPattern().IsMatch(key) || value.Length > 256 || value.Any(character => character is < ' ' or > '~')) continue;
            if (!values.TryAdd(key, value)) throw new DaikinLocalFailure("invalidResponse");
        }
        if (!values.TryGetValue("ret", out var result)) throw new DaikinLocalFailure("invalidResponse");
        if (result != "OK") throw new DaikinLocalFailure("refused");
        return values;
    }

    /// <summary>The URL-encoded unit name of <c>basic_info</c>, or null when missing or not decodable.</summary>
    public static string? Name(IReadOnlyDictionary<string, string> basic)
    {
        if (!basic.TryGetValue("name", out var encoded)) return null;
        try
        {
            var name = Uri.UnescapeDataString(encoded).Trim();
            return name.Length is > 0 and <= 128 && !name.Any(char.IsControl) ? name : null;
        }
        catch (UriFormatException) { return null; }
    }
}

/// <summary>
/// One local reading. Values are null when the unit reports none (<c>-</c>, <c>--</c>, <c>M</c>, 999 …), never zero.
/// Modes and fan modes use the ONECTA spellings (<c>heating</c>, <c>cooling</c>, <c>auto</c>, <c>dry</c>, <c>fanOnly</c>;
/// <c>auto</c>, <c>quiet</c>, <c>fixed</c>); a fixed fan rate 3–7 is ONECTA's fixed speed 1–5.
/// </summary>
public sealed record DaikinLocalReading(DateTimeOffset ReceivedAt, bool? On, string? Mode, decimal? Target, decimal? Indoor,
    decimal? Outdoor, decimal? Humidity, string? FanMode, decimal? Fan, string? FanRate, int? Error, decimal? CompressorHz)
{
    public static DaikinLocalReading From(IReadOnlyDictionary<string, string> control, IReadOnlyDictionary<string, string> sensor,
        DateTimeOffset receivedAt)
    {
        var rate = control.GetValueOrDefault("f_rate");
        var (fanMode, fan) = rate switch
        {
            "A" => ("auto", (decimal?)null),
            "B" => ("quiet", null),
            "3" or "4" or "5" or "6" or "7" => ("fixed", int.Parse(rate, CultureInfo.InvariantCulture) - 2),
            _ => ((string?)null, (decimal?)null),
        };
        return new(receivedAt,
            control.GetValueOrDefault("pow") switch { "1" => true, "0" => false, _ => null },
            ModeOf(control.GetValueOrDefault("mode")),
            Number(control.GetValueOrDefault("stemp"), 10, 32),
            Number(sensor.GetValueOrDefault("htemp"), -30, 60),
            Number(sensor.GetValueOrDefault("otemp"), -50, 70),
            Number(sensor.GetValueOrDefault("hhum"), 0, 100),
            fanMode, fan, fanMode is null ? null : rate,
            int.TryParse(sensor.GetValueOrDefault("err"), NumberStyles.None, CultureInfo.InvariantCulture, out var error) && error <= 99999
                ? error : null,
            sensor.GetValueOrDefault("cmpfreq") == "999" ? null : Number(sensor.GetValueOrDefault("cmpfreq"), 0, 300));
    }

    /// <summary>The classic API's operating modes: 0, 1 and 7 are automatic, 2 dry, 3 cooling, 4 heating, 6 fan only.</summary>
    internal static string? ModeOf(string? value) => value switch
    {
        "0" or "1" or "7" => "auto",
        "2" => "dry",
        "3" => "cooling",
        "4" => "heating",
        "6" => "fanOnly",
        _ => null,
    };

    private static decimal? Number(string? value, decimal minimum, decimal maximum) =>
        value is { Length: > 0 and <= 8 } &&
        decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) &&
        number >= minimum && number <= maximum ? number : null;

    /// <summary>
    /// Telemetry with receipt-time provenance (the unit sends no timestamp). Fan speed is written only for a fixed rate, as ONECTA does;
    /// the error code and compressor frequency are not stored.
    /// </summary>
    public IReadOnlyList<Sample> Samples()
    {
        var samples = new List<Sample>();
        if (On is { } on) samples.Add(Sample.Boolean(Metric.SwitchOn, ReceivedAt, on, serverReceivedTimestamp: true));
        if (Mode is { } mode) samples.Add(Sample.Status(Metric.OperatingMode, ReceivedAt, mode, serverReceivedTimestamp: true));
        Add(Metric.TargetTemperature, Target);
        Add(Metric.Temperature, Indoor);
        Add(Metric.OutdoorTemperature, Outdoor);
        Add(Metric.Humidity, Humidity);
        Add(Metric.FanSpeed, Fan);
        return samples;

        void Add(Metric metric, decimal? value)
        {
            if (value is { } number) samples.Add(Sample.Numeric(metric, ReceivedAt, (double)number, serverReceivedTimestamp: true));
        }
    }
}
