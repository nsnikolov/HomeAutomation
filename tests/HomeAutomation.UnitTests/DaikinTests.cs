using System.Net;
using System.Text.Json;
using HomeAutomation.Domain;
using HomeAutomation.Infrastructure.Daikin;
using Microsoft.AspNetCore.WebUtilities;

namespace HomeAutomation.UnitTests;

public sealed class DaikinTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-21T12:00:00Z");
    private const string Fixture = """
        [{"_id":"fixture","type":"dx4","deviceModel":"dx4","lastUpdateReceived":"2026-11-21T11:55:00Z",
          "timestamp":"2026-11-21T11:57:00Z",
          "isCloudConnectionUp":{"value":false},"managementPoints":[
          {"embeddedId":"zone","managementPointType":"climateControl","name":{"value":"Upstairs"},
           "onOffMode":{"settable":true,"values":["on","off"],"value":"on"},
           "operationMode":{"settable":true,"values":["heating","cooling","dry"],"value":"heating"},
           "sensoryData":{"value":{"roomTemperature":{"value":18},"outdoorTemperature":{"value":5}}},
           "temperatureControl":{"value":{"operationModes":{"heating":{"setpoints":{"roomTemperature":
             {"settable":true,"unit":"C","minValue":16,"maxValue":24,"stepValue":0.5,"value":18}}}}}}
          },{"embeddedId":"indoor","managementPointType":"indoorUnit"}]}]
        """;

    [Fact]
    public void MapsStableIdentityFreshnessAndDeviceSpecificControls()
    {
        using var json = JsonDocument.Parse(Fixture);
        var device = Assert.Single(DaikinMapping.Discover(json.RootElement, Now));
        Assert.Equal("fixture:zone", device.ExternalId);
        Assert.Equal(Connectivity.Offline, device.Connectivity);
        Assert.Equal(DaikinEquipment.AirConditioner, device.Equipment);
        Assert.Null(device.Water);
        Assert.Equal(Now.AddMinutes(-3), device.GatewayTimestamp);
        Assert.Equal(Now.AddMinutes(-5), device.SourceAt);
        Assert.Equal(ReadingQuality.Stale, Telemetry.Quality(device.ObservedAt, Now.AddHours(1), TimeSpan.FromMinutes(35)));
        Assert.Equal(18, device.Indoor);
        Assert.Equal(5, device.Outdoor);
        Assert.Null(device.Humidity);
        Assert.True(DaikinMapping.Validate(device, new("temperature", "18"))?.AlreadyApplied);
        Assert.NotNull(DaikinMapping.Validate(device, new("temperature", "19.5")));
        Assert.Null(DaikinMapping.Validate(device, new("temperature", "10")));
        Assert.Null(DaikinMapping.Validate(device, new("temperature", "19.2")));
        Assert.Null(DaikinMapping.Validate(device, new("mode", "dry")));
        Assert.Null(DaikinMapping.Validate(device, new("fan", "3")));

        using var duplicate = JsonDocument.Parse($"[{Fixture[1..^1]},{Fixture[1..^1]}]");
        Assert.Equal("duplicateIdentity", Assert.Throws<DaikinFailure>(() => DaikinMapping.Discover(duplicate.RootElement, Now)).Status);
    }

    [Theory]
    [InlineData("heating", 10, 30)]
    [InlineData("cooling", 18, 32)]
    public void VerifiedDx23ProfilesUseTheAnnouncedHalfDegreeRangeWithoutAUnit(string mode, int min, int max)
    {
        using var json = JsonDocument.Parse(Dx23Fixture(mode, min, max));
        var ac = Assert.Single(DaikinMapping.Discover(json.RootElement, Now));
        Assert.Equal(DaikinEquipment.AirConditioner, ac.Equipment);
        Assert.Equal(new DaikinRange(min, max, 0.5m), ac.Controls.Temperature);
        Assert.Equal(22, ac.Target);
        Assert.Equal($"/operationModes/{mode}/setpoints/roomTemperature",
            DaikinService.ResolveManualChange(ac, new("temperature", "22.5", mode)).Path);
        Assert.Null(DaikinMapping.Validate(ac, new("temperature", "22.1")));
        Assert.Null(DaikinMapping.Validate(ac, new("temperature", (max + 1).ToString())));
    }

    [Theory]
    [InlineData("dx4", "heating", 10, 30, "0.5", "", true, true)]
    [InlineData("dx23", "heating", 10, 30, "1", "", true, true)]
    [InlineData("dx23", "heating", 10, 30, "0.5", "\"unit\":\"°F\",", true, true)]
    [InlineData("dx23", "heating", 10, 30, "0.5", "\"unit\":null,", true, true)]
    [InlineData("dx23", "heating", 10, 30, "0.5", "", false, true)]
    [InlineData("dx23", "heating", 10, 30, "0.5", "", true, false)]
    [InlineData("dx23", "auto", 18, 30, "0.5", "", true, true)]
    public void UnverifiedTemperatureMetadataLeavesTheReadableTargetWithoutWriteControls(string model, string mode,
        int min, int max, string step, string unit, bool parentWritable, bool leafWritable)
    {
        using var json = JsonDocument.Parse(Dx23Fixture(mode, min, max)
            .Replace("dx23", model, StringComparison.Ordinal)
            .Replace("\"stepValue\":0.5", $"\"stepValue\":{step}", StringComparison.Ordinal)
            .Replace("\"temperatureControl\":{\"settable\":true", $"\"temperatureControl\":{{\"settable\":{JsonSerializer.Serialize(parentWritable)}", StringComparison.Ordinal)
            .Replace("\"roomTemperature\":{\"settable\":true,", $"\"roomTemperature\":{{{unit}\"settable\":{JsonSerializer.Serialize(leafWritable)},", StringComparison.Ordinal));
        var ac = Assert.Single(DaikinMapping.Discover(json.RootElement, Now));
        Assert.Equal(22, ac.Target);
        Assert.Null(ac.Controls.Temperature);
        Assert.Null(DaikinMapping.Validate(ac, new("temperature", "23")));
    }

    private static string Dx23Fixture(string mode, int min, int max) => $$$"""
        [{"_id":"fixture","type":"dx23","deviceModel":"dx23","isCloudConnectionUp":{"value":true},
          "managementPoints":[{"embeddedId":"zone","managementPointType":"climateControl",
           "operationMode":{"settable":true,"values":["heating","cooling","auto"],"value":"{{{mode}}}"},
           "temperatureControl":{"settable":true,"value":{"operationModes":{"{{{mode}}}":{"setpoints":
             {"roomTemperature":{"settable":true,"minValue":{{{min}}},"maxValue":{{{max}}},"stepValue":0.5,"value":22}} }} }}
          },{"embeddedId":"indoor","managementPointType":"indoorUnit"}]}]
        """;

    [Fact]
    public void GatewayTimestampAloneDoesNotSupplyDeviceSourceTime()
    {
        using var json = JsonDocument.Parse(Fixture.Replace(
            "\"lastUpdateReceived\":\"2026-11-21T11:55:00Z\",", ""));
        var device = Assert.Single(DaikinMapping.Discover(json.RootElement, Now));
        Assert.Equal(Now.AddMinutes(-3), device.GatewayTimestamp);
        Assert.Null(device.SourceAt);
        Assert.Equal(Now, device.ObservedAt);
        Assert.Equal(Now, device.ProviderReceivedAt);
        Assert.True(DaikinService.CanUseForManualCommand(device with { Connectivity = Connectivity.Online },
            Now, TimeSpan.FromMinutes(35)));
    }

    [Fact]
    public void ManualEligibilityRequiresRecentReceiptAndExplicitReachability()
    {
        using var json = JsonDocument.Parse(Fixture);
        var ac = Assert.Single(DaikinMapping.Discover(json.RootElement, Now)) with { Connectivity = Connectivity.Online };
        bool Eligible(DaikinDevice device) => DaikinService.CanUseForManualCommand(device, Now, TimeSpan.FromMinutes(35));
        Assert.True(Eligible(ac with { SourceAt = null, ProviderReceivedAt = Now.AddMinutes(-2) }));
        Assert.False(Eligible(ac with { ProviderReceivedAt = Now.AddMinutes(-2).AddTicks(-1) }));
        Assert.False(Eligible(ac with { ProviderReceivedAt = Now.AddTicks(1) }));
        Assert.False(Eligible(ac with { ProviderReceivedAt = null }));
        Assert.False(Eligible(ac with { SourceAt = null, InvalidSourceTime = true }));
        Assert.False(Eligible(ac with { SourceAt = Now.AddHours(-1) }));
        Assert.False(Eligible(ac with { Connectivity = Connectivity.Offline }));
        Assert.False(Eligible(ac with { Connectivity = Connectivity.Unknown }));
        Assert.False(Eligible(ac with { Available = false }));
        Assert.False(Eligible(ac with { CachedResponse = true }));
        Assert.False(Eligible(ac with { Equipment = DaikinEquipment.HeatPump }));
    }

    [Fact]
    public void ManualChangeSkipsMatchingStateAndRequiresTheReviewedMode()
    {
        using var json = JsonDocument.Parse(Fixture);
        var ac = Assert.Single(DaikinMapping.Discover(json.RootElement, Now));
        Assert.True(DaikinService.ResolveManualChange(ac, new("power", "on")).AlreadyApplied);
        Assert.True(DaikinService.ResolveManualChange(ac, new("temperature", "18", "heating")).AlreadyApplied);
        Assert.False(DaikinService.ResolveManualChange(ac, new("temperature", "18.5", "heating")).AlreadyApplied);
        Assert.Equal("modeChanged", Assert.Throws<DaikinFailure>(() =>
            DaikinService.ResolveManualChange(ac, new("temperature", "18.5", "cooling"))).Status);
        Assert.Equal("unsupportedCommand", Assert.Throws<DaikinFailure>(() =>
            DaikinService.ResolveManualChange(ac, new("temperature", "18.1", "heating"))).Status);
    }

    [Theory]
    [InlineData("C", true)]
    [InlineData("°C", true)]
    [InlineData("unknown", false)]
    public void HydronicTelemetryIsReadOnlyAndPreservesUnitsMetadataAndHistorySamples(string unit, bool usable)
    {
        var input = Fixture.Replace("roomTemperature", "leavingWaterTemperature")
            .Replace("\"unit\":\"C\"", $"\"unit\":\"{unit}\"")
            .Replace("\"leavingWaterTemperature\":{\"value\":18}",
                $"\"leavingWaterTemperature\":{{\"value\":41,\"unit\":\"{unit}\"}}")
            .Replace("\"onOffMode\":", """
                "controlMode":{"value":"leavingWaterTemperature"},
                "setpointMode":{"value":"fixed"},
                "isInWarningState":{"value":false},
                "isInEmergencyState":{"value":true},
                "onOffMode":
                """);
        using var json = JsonDocument.Parse(input);
        var pump = Assert.Single(DaikinMapping.Discover(json.RootElement, Now));
        Assert.Equal(DaikinEquipment.HeatPump, pump.Equipment);
        Assert.Empty(pump.Controls.Power);
        Assert.Null(DaikinMapping.Validate(pump, new("power", "off")));
        Assert.True(pump.Water!.TargetAdvertisedWritable);
        var mapped = DaikinService.TelemetryFor(pump);
        Assert.Equal(DeviceKind.HeatPump, mapped.Device.Kind);
        Assert.Equal(pump.ExternalId, mapped.Device.ExternalId);
        var samples = Assert.Single(Assert.Single(mapped.Batch.Devices).Endpoints).Samples;
        Assert.DoesNotContain(samples, sample => sample.Metric == Metric.TargetTemperature);
        Assert.Equal("leavingWaterTemperature", Assert.Single(samples, sample => sample.Metric == Metric.HeatingControlMode).Code);
        Assert.Equal("fixed", Assert.Single(samples, sample => sample.Metric == Metric.WaterSetpointMode).Code);
        Assert.False(Assert.Single(samples, sample => sample.Metric == Metric.HeatingWarning).Flag);
        Assert.True(Assert.Single(samples, sample => sample.Metric == Metric.HeatingEmergency).Flag);
        if (usable)
        {
            var leaving = Assert.Single(samples, sample => sample.Metric == Metric.LeavingWaterTemperature);
            Assert.Equal(41, leaving.Number);
            Assert.Equal("°C", Telemetry.Unit(leaving.Metric));
            Assert.Equal(pump.SourceAt, leaving.ObservedAt);
            Assert.Equal(18, Assert.Single(samples, sample => sample.Metric == Metric.TargetLeavingWaterTemperature).Number);
        }
        else
        {
            Assert.Null(pump.Water.Leaving);
            Assert.DoesNotContain(samples, sample => sample.Metric == Metric.TargetLeavingWaterTemperature);
        }
    }

    [Fact]
    public void MatchingProviderStateMustBeNewerAndBelongToTheDispatchedMode()
    {
        using var json = JsonDocument.Parse(Fixture);
        var ac = Assert.Single(DaikinMapping.Discover(json.RootElement, Now)) with { Connectivity = Connectivity.Online };
        var command = new DaikinOutcome("fixture", "temperature", "18", "uncertain", Now.AddMinutes(-10), "heating");
        Assert.True(DaikinService.MatchesCommand(ac, command));
        Assert.True(DaikinService.MatchesCommand(ac with { SourceAt = null }, command));
        Assert.False(DaikinService.MatchesCommand(ac with { SourceAt = null, ProviderReceivedAt = command.UpdatedAt }, command));
        Assert.False(DaikinService.MatchesCommand(ac with { SourceAt = null, ProviderReceivedAt = null }, command));
        Assert.False(DaikinService.MatchesCommand(ac with { SourceAt = null, InvalidSourceTime = true }, command));
        Assert.False(DaikinService.MatchesCommand(ac with { SourceAt = command.UpdatedAt }, command));
        Assert.False(DaikinService.MatchesCommand(ac, command with { ModeContext = "cooling" }));
        Assert.False(DaikinService.MatchesCommand(ac with { Target = 19 }, command));
    }

    [Fact]
    public async Task WriteTransportRejectsReadOnlyOrHydronicDevicesBeforeCallingProvider()
    {
        using var json = JsonDocument.Parse(Fixture);
        var ac = Assert.Single(DaikinMapping.Discover(json.RootElement, Now));
        var operation = DaikinMapping.Validate(ac, new("power", "off"))!;
        using var disabled = Client((_, _) => throw new InvalidOperationException("Unexpected provider call."));
        Assert.Equal("readOnly", (await Assert.ThrowsAsync<DaikinFailure>(() =>
            disabled.PatchAsync("fixture", ac, operation, default))).Status);
        using var enabled = Client((_, _) => throw new InvalidOperationException("Unexpected provider call."), writes: true);
        Assert.Equal("readOnly", (await Assert.ThrowsAsync<DaikinFailure>(() =>
            enabled.PatchAsync("fixture", ac with { Equipment = DaikinEquipment.HeatPump }, operation, default))).Status);
    }

    [Fact]
    public async Task OAuthUsesPkceAndRefreshRotationAndRejectsRevokedGrant()
    {
        var calls = 0;
        using var client = Client(async (request, ct) =>
        {
            var form = await request.Content!.ReadAsStringAsync(ct);
            Assert.Equal("https://idp.onecta.daikineurope.com/v1/oidc/token", request.RequestUri!.AbsoluteUri);
            if (++calls == 1)
            {
                Assert.Contains("code_verifier=fixture-verifier", form);
                Assert.Equal(Options().RedirectUri, QueryHelpers.ParseQuery(form)["redirect_uri"].ToString());
                return Response(HttpStatusCode.OK, """{"token_type":"Bearer","access_token":"fixture-access","refresh_token":"fixture-refresh","expires_in":3600}""");
            }
            if (calls == 2)
            {
                Assert.Contains("refresh_token=fixture-refresh", form);
                return Response(HttpStatusCode.OK, """{"token_type":"Bearer","access_token":"fixture-next","refresh_token":"fixture-rotated","expires_in":3600}""");
            }
            return Response(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}""");
        });
        var link = client.Authorize("state", "challenge");
        Assert.Contains("code_challenge_method=S256", link);
        Assert.DoesNotContain("client_secret", link);
        var tokens = await client.TokenAsync("authorization_code", "fixture-code", "fixture-verifier", default);
        Assert.False(tokens.NeedsRefresh(Now));
        Assert.True(tokens.NeedsRefresh(Now.AddMinutes(58)));
        var next = await client.TokenAsync("refresh_token", tokens.RefreshToken, null, default);
        Assert.Equal("fixture-rotated", next.RefreshToken);
        Assert.Equal("reauthorizationRequired", (await Assert.ThrowsAsync<DaikinFailure>(() =>
            client.TokenAsync("refresh_token", next.RefreshToken, null, default))).Status);
    }

    [Theory]
    [InlineData("http://localhost:5173/api/v1/daikin/callback")]
    [InlineData("https://ha-dev.example.com:5443/api/v1/daikin/callback")]
    public void OAuthAuthorizePreservesTheExactRedirectAndEncodesTheExpectedParameters(string redirect)
    {
        var options = Options();
        options.RedirectUri = redirect;
        Assert.True(options.IsConfigured);
        using var client = new DaikinClient(new HttpClient(new Handler((_, _) =>
            throw new InvalidOperationException("URL generation should not make a request."))), options, new FixedClock());

        var uri = new Uri(client.Authorize("fixture-state", "fixture-challenge"));
        Assert.Equal("https://idp.onecta.daikineurope.com/v1/oidc/authorize", uri.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(uri.Query);
        Assert.Equal(7, query.Count);
        Assert.All(query.Values, value => Assert.Single(value));
        Assert.Equal(options.ClientId, query["client_id"].ToString());
        Assert.Equal(redirect, query["redirect_uri"].ToString());
        Assert.Equal("code", query["response_type"].ToString());
        Assert.Equal("openid onecta:basic.integration offline_access", query["scope"].ToString());
        Assert.Equal("fixture-state", query["state"].ToString());
        Assert.Equal("fixture-challenge", query["code_challenge"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());
    }

    [Fact]
    public void TokenEnvelopeAndQuotaKeepCredentialsAndManualReserveSeparate()
    {
        var storage = new DaikinSecrets(Options());
        var tokens = new DaikinTokens("fixture-access", "fixture-refresh", Now);
        var envelope = storage.Seal("owner", tokens);
        Assert.Equal(tokens, storage.Open("owner", envelope));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => storage.Open("other", envelope));
        var history = Enumerable.Range(0, 160).Select(i => Now.UtcDateTime.AddMinutes(i - 160)).ToArray();
        Assert.Equal(Now.AddMinutes(-160).AddDays(1), DaikinStore.BudgetRetryAt(history, 200, 40, true));
        Assert.Null(DaikinStore.BudgetRetryAt(history, 200, 40, false));
    }

    [Fact]
    public void ManualAdmissionRetainsTwoBackgroundSlots()
    {
        var options = Options();
        var history = Enumerable.Range(0, 158).Select(i => Now.UtcDateTime.AddMinutes(i - 158)).ToArray();
        var manualLimit = options.DailyLimit - options.ManualCommandHeadroom;
        Assert.Null(DaikinStore.BudgetRetryAt(history[..^1], manualLimit, 0, false));
        Assert.NotNull(DaikinStore.BudgetRetryAt(history, manualLimit, 0, false));
        Assert.Null(DaikinStore.BudgetRetryAt(history, options.DailyLimit, options.ManualReserve, true));
    }

    [Fact]
    public async Task DiscoveryRequestsRevalidationAndIdentifiesAgedResponses()
    {
        using var client = Client((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.True(request.Headers.CacheControl?.NoCache);
            var response = Response(HttpStatusCode.OK, Fixture);
            response.Headers.Age = TimeSpan.FromSeconds(10);
            return Task.FromResult(response);
        });
        var device = Assert.Single(await client.DiscoverAsync("fixture", default));
        Assert.True(device.CachedResponse);
        Assert.Equal(Now, device.ProviderReceivedAt);
    }

    [Fact]
    public async Task ThrottleCarriesRetryAfterAndAmbiguousPatchIsSentOnlyOnce()
    {
        var requests = 0;
        using var client = Client(async (request, ct) =>
        {
            requests++;
            if (request.Method == HttpMethod.Patch)
            {
                Assert.EndsWith("/characteristics/onOffMode", request.RequestUri!.AbsolutePath);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
                Assert.Equal("off", body.RootElement.GetProperty("value").GetString());
                return Response(HttpStatusCode.GatewayTimeout, "");
            }
            var throttle = Response(HttpStatusCode.TooManyRequests, "");
            throttle.Headers.RetryAfter = new(TimeSpan.FromMinutes(10));
            return throttle;
        }, writes: true);
        var error = await Assert.ThrowsAsync<DaikinFailure>(() => client.DiscoverAsync("fixture", default));
        Assert.Equal("rateLimited", error.Status);
        Assert.Equal(Now.AddMinutes(10), error.RetryAt);
        using var json = JsonDocument.Parse(Fixture);
        var device = Assert.Single(DaikinMapping.Discover(json.RootElement, Now));
        var change = DaikinMapping.Validate(device, new("power", "off"))!;
        Assert.Equal("unavailable", (await Assert.ThrowsAsync<DaikinFailure>(() =>
            client.PatchAsync("fixture", device, change, default))).Status);
        Assert.Equal(2, requests);
    }

    [Theory]
    [InlineData(false, "18.5")]
    [InlineData(true, "22.5")]
    public async Task AcceptedTemperaturePatchWaitsForASeparateMatchingProviderRead(bool dx23, string target)
    {
        using var json = JsonDocument.Parse(dx23 ? Dx23Fixture("heating", 10, 30) : Fixture);
        var ac = Assert.Single(DaikinMapping.Discover(json.RootElement, Now)) with { Connectivity = Connectivity.Online };
        var requested = new DaikinCommand("temperature", target, "heating");
        var value = dx23 ? 22.5m : 18.5m;
        var change = DaikinService.ResolveManualChange(ac, requested);
        using var client = Client(async (request, ct) =>
        {
            Assert.Equal(HttpMethod.Patch, request.Method);
            Assert.EndsWith("/characteristics/temperatureControl", request.RequestUri!.AbsolutePath);
            using var content = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal("/operationModes/heating/setpoints/roomTemperature", content.RootElement.GetProperty("path").GetString());
            Assert.Equal(value, content.RootElement.GetProperty("value").GetDecimal());
            return Response(HttpStatusCode.NoContent, "");
        }, writes: true);

        await client.PatchAsync("fixture", ac, change, default);
        var audit = new DaikinOutcome("fixture", requested.Operation, requested.Value, "pending", Now, "heating");
        Assert.False(DaikinService.MatchesCommand(ac, audit));
        var readback = ac with { Target = value, SourceAt = null, ProviderReceivedAt = Now.AddSeconds(5) };
        Assert.True(DaikinService.MatchesCommand(readback, audit));
        Assert.False(DaikinService.MatchesCommand(readback with { Connectivity = Connectivity.Unknown }, audit));
    }

    // A unit whose fanSpeed differs per operating mode: heating offers auto, quiet and fixed; cooling the given values.
    private static string FanFixture(string mode, string current, int stored = 2, string coolingValues = "\"auto\",\"fixed\"") => """
        [{"_id":"fixture","type":"dx4","deviceModel":"dx4","lastUpdateReceived":"2026-11-21T11:55:00Z",
          "isCloudConnectionUp":{"value":true},"managementPoints":[
          {"embeddedId":"zone","managementPointType":"climateControl","name":{"value":"Bedroom"},
           "onOffMode":{"settable":true,"values":["on","off"],"value":"on"},
           "operationMode":{"settable":true,"values":["heating","cooling"],"value":"__MODE__"},
           "sensoryData":{"value":{"roomTemperature":{"value":18}}},
           "fanControl":{"value":{"operationModes":{
             "heating":{"fanSpeed":{"currentMode":{"settable":true,"values":["auto","quiet","fixed"],"value":"__CURRENT__"},
               "modes":{"fixed":{"settable":true,"minValue":1,"maxValue":5,"stepValue":1,"value":__STORED__}}}},
             "cooling":{"fanSpeed":{"currentMode":{"settable":true,"values":[__COOLING__],"value":"__CURRENT__"},
               "modes":{"fixed":{"settable":true,"minValue":1,"maxValue":3,"stepValue":1,"value":__STORED__}}}}}}}
          },{"embeddedId":"indoor","managementPointType":"indoorUnit"}]}]
        """.Replace("__MODE__", mode).Replace("__CURRENT__", current).Replace("__STORED__", stored.ToString(System.Globalization.CultureInfo.InvariantCulture)).Replace("__COOLING__", coolingValues);

    private static DaikinDevice FanDevice(string mode, string current, int stored = 2, string coolingValues = "\"auto\",\"fixed\"")
    {
        using var json = JsonDocument.Parse(FanFixture(mode, current, stored, coolingValues));
        return Assert.Single(DaikinMapping.Discover(json.RootElement, Now));
    }

    private sealed record SentPatch(string Characteristic, string Path, string Value);

    // Plans and dispatches one request through the real DaikinClient over a mocked ONECTA transport.
    private static async Task<(IReadOnlyList<DaikinService.DaikinStepResult> Results, List<SentPatch> Sent, List<string> Audit)> Dispatch(
        DaikinDevice device, DaikinCommand command, Func<int, HttpStatusCode>? status = null)
    {
        var sent = new List<SentPatch>();
        var audit = new List<string>();
        using var client = Client(async (request, ct) =>
        {
            Assert.Equal(HttpMethod.Patch, request.Method);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            sent.Add(new(request.RequestUri!.AbsolutePath.Split('/')[^1], body.RootElement.GetProperty("path").GetString()!,
                body.RootElement.GetProperty("value").ToString()));
            return Response(status?.Invoke(sent.Count) ?? HttpStatusCode.NoContent, "");
        }, writes: true);
        var steps = DaikinService.PlanManualChange(device, command);
        var results = await DaikinService.DispatchAsync(steps,
            step => { audit.Add($"start {step.Command.Operation}={step.Command.Value}"); return Task.FromResult($"audit-{audit.Count}"); },
            change => client.PatchAsync("token", device, change, default),
            (id, result) => { audit.Add($"{id} {result}"); return Task.CompletedTask; },
            _ => Task.CompletedTask);
        return (results, sent, audit);
    }

    [Fact]
    public void FanModesAndTheStoredFixedSpeedAreReadForTheActiveOperatingMode()
    {
        var quiet = FanDevice("heating", "quiet");
        Assert.Equal("quiet", quiet.FanMode);
        Assert.Null(quiet.Fan);
        Assert.Equal(2, quiet.FixedFan);
        Assert.Equal(["auto", "quiet", "fixed"], quiet.Controls.FanModes!);
        Assert.Equal(new DaikinRange(1, 5, 1), quiet.Controls.Fan);

        var cooling = FanDevice("cooling", "auto");
        Assert.Equal(["auto", "fixed"], cooling.Controls.FanModes!);
        Assert.Equal(new DaikinRange(1, 3, 1), cooling.Controls.Fan);

        var noFixed = FanDevice("cooling", "auto", coolingValues: "\"auto\",\"quiet\"");
        Assert.Null(noFixed.Controls.Fan);
        Assert.Null(DaikinMapping.Validate(noFixed, new("fan", "2")));

        // A snapshot stored before fan modes existed still reads and keeps fixed-speed control in fixed mode.
        var legacy = JsonSerializer.Deserialize<DaikinDevice>(JsonSerializer.Serialize(FanDevice("heating", "fixed"))
            .Replace(",\"FanModes\":[\"auto\",\"quiet\",\"fixed\"]", ""))!;
        Assert.Null(legacy.Controls.FanModes);
        Assert.NotNull(DaikinMapping.Validate(legacy, new("fan", "3")));
        Assert.Null(DaikinMapping.Validate(legacy, new("fanMode", "auto")));
    }

    [Fact]
    public async Task QuietToFixedSwitchesTheFanModeFirstThenWritesTheSpeedAndEachStepIsAudited()
    {
        var device = FanDevice("heating", "quiet") with { Connectivity = Connectivity.Online };
        var (results, sent, audit) = await Dispatch(device, new("fan", "3", "heating"));
        Assert.Equal([
            new SentPatch("fanControl", "/operationModes/heating/fanSpeed/currentMode", "fixed"),
            new SentPatch("fanControl", "/operationModes/heating/fanSpeed/modes/fixed", "3")], sent);
        Assert.Equal(["start fanMode=fixed", "audit-1 awaitingConfirmation", "start fan=3", "audit-3 awaitingConfirmation"], audit);
        Assert.Equal(["fanMode", "fan"], results.Select(result => result.Step.Command.Operation));

        var outcome = (DaikinService.DaikinStepResult result) => new DaikinOutcome(result.Audit, result.Step.Command.Operation,
            result.Step.Command.Value, result.Status, Now.AddMinutes(-10), "heating");
        var readback = FanDevice("heating", "fixed", stored: 3) with { Connectivity = Connectivity.Online };
        Assert.All(results, result => Assert.True(DaikinService.MatchesCommand(readback, outcome(result))));
        Assert.All(results, result => Assert.False(DaikinService.MatchesCommand(device, outcome(result))));
    }

    [Fact]
    public async Task QuietToTheStoredFixedSpeedOnlySwitchesTheFanMode()
    {
        var (results, sent, _) = await Dispatch(FanDevice("heating", "quiet", stored: 3), new("fan", "3", "heating"));
        Assert.Equal([new SentPatch("fanControl", "/operationModes/heating/fanSpeed/currentMode", "fixed")], sent);
        Assert.Equal("fanMode", Assert.Single(results).Step.Command.Operation);
    }

    [Theory]
    [InlineData("fixed", 3, "auto")]
    [InlineData("auto", 2, "quiet")]
    [InlineData("quiet", 2, "auto")]
    public async Task FanModeChangesWriteOnlyTheCurrentMode(string current, int stored, string requested)
    {
        var device = FanDevice("heating", current, stored);
        var (results, sent, _) = await Dispatch(device, new("fanMode", requested, "heating"));
        Assert.Equal([new SentPatch("fanControl", "/operationModes/heating/fanSpeed/currentMode", requested)], sent);
        Assert.Equal(DaikinCommandStatus.Awaiting, Assert.Single(results).Status);
        var readback = FanDevice("heating", requested, stored) with { Connectivity = Connectivity.Online };
        var audit = new DaikinOutcome("cmd", "fanMode", requested, DaikinCommandStatus.Awaiting, Now.AddMinutes(-10), "heating");
        Assert.True(DaikinService.MatchesCommand(readback, audit));
        Assert.False(DaikinService.MatchesCommand(readback, audit with { ModeContext = "cooling" }));
        Assert.True(DaikinService.ResolveManualChange(readback, new("fanMode", requested, "heating")).AlreadyApplied);
    }

    [Fact]
    public async Task ASecondStepRejectionIsReportedAndTheFirstStepStillAwaitsReadback()
    {
        var (results, sent, audit) = await Dispatch(FanDevice("heating", "quiet"), new("fan", "3", "heating"),
            call => call == 2 ? HttpStatusCode.BadRequest : HttpStatusCode.NoContent);
        Assert.Equal(2, sent.Count);
        Assert.Equal([DaikinCommandStatus.Awaiting, "failed"], results.Select(result => result.Status));
        Assert.Equal("audit-3 failed", audit[^1]);
    }

    [Fact]
    public async Task AnAmbiguousFirstStepIsUncertainAndTheSpeedIsNeverSent()
    {
        var (results, sent, _) = await Dispatch(FanDevice("heating", "quiet"), new("fan", "3", "heating"),
            _ => HttpStatusCode.GatewayTimeout);
        Assert.Single(sent);
        Assert.Equal(DaikinCommandStatus.Uncertain, Assert.Single(results).Status);
    }

    [Theory]
    [InlineData("fanMode", "turbo", "heating", "unsupportedCommand")]
    [InlineData("fanMode", "Quiet", "heating", "unsupportedCommand")]
    [InlineData("fan", "6", "heating", "unsupportedCommand")]
    [InlineData("fan", "2.5", "heating", "unsupportedCommand")]
    [InlineData("fanMode", "auto", "cooling", "modeChanged")]
    [InlineData("fanMode", "auto", null, "modeChanged")]
    public async Task InvalidFanRequestsAreRefusedBeforeAnythingIsSent(string operation, string value, string? mode, string expected)
    {
        var device = FanDevice("heating", "quiet");
        var error = await Assert.ThrowsAsync<DaikinFailure>(() => Dispatch(device, new(operation, value, mode)));
        Assert.Equal(expected, error.Status);
        // Cooling on this unit does not offer quiet, so it is refused there as well.
        Assert.Equal("unsupportedCommand", Assert.Throws<DaikinFailure>(() =>
            DaikinService.PlanManualChange(FanDevice("cooling", "auto"), new("fanMode", "quiet", "cooling"))).Status);
    }

    [Fact]
    public void FanSpeedAndFanModeWaitForEachOthersReadbackAndForAModeChange()
    {
        DaikinOutcome Awaiting(string operation) => new("open", operation, "x", DaikinCommandStatus.Awaiting, Now);
        Assert.True(DaikinCommandStatus.Blocks(Awaiting("fanMode"), "fan"));
        Assert.True(DaikinCommandStatus.Blocks(Awaiting("fan"), "fanMode"));
        Assert.True(DaikinCommandStatus.Blocks(Awaiting("mode"), "fanMode"));
        Assert.True(DaikinCommandStatus.Blocks(Awaiting("fanMode"), "mode"));
        Assert.False(DaikinCommandStatus.Blocks(Awaiting("fanMode"), "power"));
        Assert.False(DaikinCommandStatus.Blocks(Awaiting("fanMode"), "temperature"));
    }

    private static DaikinOptions Options() => new()
    {
        ClientId = "fixture-client", ClientSecret = "fixture-marker",
        RedirectUri = "http://localhost:5173/api/v1/daikin/callback",
        OperatorEmail = "operator@example.test", TokenKey = Convert.ToBase64String(new byte[32])
    };
    private static DaikinClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> call, bool writes = false)
    {
        var options = Options();
        options.EnableWrites = writes;
        return new(new HttpClient(new Handler(call)), options, new FixedClock());
    }
    private static HttpResponseMessage Response(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => send(request, ct);
    }
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
