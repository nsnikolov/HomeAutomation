using System.Globalization;
using System.Text.Json;
using HomeAutomation.Domain;

namespace HomeAutomation.Infrastructure.Daikin;

public sealed record DaikinRange(decimal Min, decimal Max, decimal Step)
{
    public bool Allows(decimal value) => Step > 0 && value >= Min && value <= Max && (value - Min) % Step == 0;
}

/// <summary>
/// Writable controls. <paramref name="Fan"/> is the fixed-speed range, present when the unit is in fixed mode or can switch to it.
/// <paramref name="FanModes"/> lists the advertised writable fanSpeed.currentMode values (auto, quiet, fixed); older snapshots omit it.
/// </summary>
public sealed record DaikinControls(string[] Power, string[] Modes, DaikinRange? Temperature, DaikinRange? Fan,
    string[]? FanModes = null);
public enum DaikinEquipment { Unknown, AirConditioner, HeatPump }
public sealed record DaikinWater(decimal? Leaving, decimal? Target, DaikinRange? TargetRange,
    string? ControlMode, string? SetpointMode, bool? Warning, bool? Emergency,
    string? ProviderUnit = null, bool? TargetAdvertisedWritable = null);

internal sealed record DaikinDevice(string Gateway, string Point, string Name, string Model, Connectivity Connectivity,
    DateTimeOffset ObservedAt, DateTimeOffset? SourceAt, string? Power, string? Mode, decimal? Indoor, decimal? Outdoor,
    decimal? Target, decimal? Humidity, decimal? Fan, string? FanMode, DaikinControls Controls, string? Fault,
    DaikinEquipment Equipment = DaikinEquipment.Unknown, DaikinWater? Water = null, bool? Available = null,
    DateTimeOffset? GatewayTimestamp = null, DateTimeOffset? ProviderReceivedAt = null, bool InvalidSourceTime = false,
    bool CachedResponse = false, decimal? FixedFan = null, DaikinConsumption? Consumption = null)
{
    // Fan stays the active fixed speed (null outside fixed mode); FixedFan is the stored fixed speed in any fan mode.
    public string ExternalId => Gateway + ":" + Point;
}

/// <summary>
/// One ONECTA consumption series. Each array holds the previous period first and the current period second (the layout the
/// open-source ONECTA client library documents): <c>D</c> 24 two-hour buckets (yesterday, today), <c>W</c> 14 days (last week,
/// this week, Monday first), <c>M</c> 24 months (last year, this year, January first). Null is a bucket the provider has not
/// published; zero is a published zero.
/// </summary>
public sealed record DaikinEnergySeries(decimal?[]? D, decimal?[]? W, decimal?[]? M);

/// <param name="ElectricalHeating">consumptionData.electrical.heating, verified in kWh.</param>
/// <param name="HeatProduced">consumptionData.thermal.heating when ONECTA supplies it in kWh. Not returned by the observed Altherma.</param>
/// <param name="Keys">Every source.purpose pair the response carried, for diagnostics.</param>
public sealed record DaikinConsumption(DaikinEnergySeries? ElectricalHeating, DaikinEnergySeries? HeatProduced, string[] Keys);

public sealed record DaikinCommand(string Operation, string Value, string? ExpectedMode = null);
internal sealed record DaikinChange(string Characteristic, string? Path, object Value, bool AlreadyApplied);

internal static class DaikinMapping
{
    public static DaikinControls ReadOnlyControls { get; } = new([], [], null, null);

    public static IReadOnlyList<DaikinDevice> Discover(JsonElement body, DateTimeOffset received, bool cachedResponse = false)
    {
        if (body.ValueKind != JsonValueKind.Array) throw new DaikinFailure("invalidResponse");
        var devices = new Dictionary<string, DaikinDevice>(StringComparer.Ordinal);
        foreach (var gateway in body.EnumerateArray())
        {
            var id = gateway.Node("_id").Text();
            if (!SafeId(id)) continue;
            if (gateway.Node("managementPoints").ValueKind != JsonValueKind.Array)
                throw new DaikinFailure("invalidResponse");
            var timestamp = gateway.Node("lastUpdateReceived");
            var sourceValue = timestamp.ValueKind == JsonValueKind.Object ? timestamp.Value() : timestamp;
            var source = Timestamp(sourceValue, received);
            var invalidSource = source is null && sourceValue.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
            var reachability = gateway.Node("isCloudConnectionUp").Value().ValueKind switch
            {
                JsonValueKind.True => Connectivity.Online,
                JsonValueKind.False => Connectivity.Offline,
                _ => Connectivity.Unknown
            };
            var managementPoints = gateway.Node("managementPoints");
            var gatewayType = gateway.Node("type").Text();
            var hydronicGateway = gatewayType == "heating-wlan" || managementPoints.EnumerateArray().Any(point =>
                point.Node("managementPointType").Text() == "indoorUnitHydro");
            var gatewayModel = gateway.Node("deviceModel").Text();
            var dx23 = gatewayType == "dx23" && gatewayModel == "dx23";
            var airGateway = gatewayModel is "air-to-air-heat-pump" or "air-conditioner" ||
                gatewayType is "dx23" or "dx4" && gatewayModel == gatewayType &&
                managementPoints.EnumerateArray().Any(point => point.Node("managementPointType").Text() == "indoorUnit");
            var gatewayTimestamp = Timestamp(gateway.Node("timestamp"), received);
            foreach (var point in managementPoints.EnumerateArray())
            {
                var pointId = point.Node("embeddedId").Text();
                if (point.Node("managementPointType").Text() != "climateControl" || !SafeId(pointId)) continue;

                var mode = point.Node("operationMode").Value().Text();
                var power = point.Node("onOffMode").Value().Text();
                var temperature = point.Node("temperatureControl");
                var modes = temperature.Value().Node("operationModes");
                var setpoint = modes.Node(mode).Node("setpoints").Node("roomTemperature");
                var fan = point.Node("fanControl").Value().Node("operationModes").Node(mode).Node("fanSpeed");
                var fanMode = fan.Node("currentMode").Value().Text();
                var fanModes = Values(fan.Node("currentMode"), "auto", "quiet", "fixed");
                var speed = fan.Node("modes").Node("fixed");
                var storedSpeed = speed.Value().Number() is >= 0 and var stored ? stored : (decimal?)null;
                var sensors = point.Node("sensoryData").Value();
                var leaving = sensors.Node("leavingWaterTemperature");
                var heatingWater = modes.Node("heating").Node("setpoints").Node("leavingWaterTemperature");
                var equipment = hydronicGateway || leaving.ValueKind == JsonValueKind.Object ||
                    heatingWater.ValueKind == JsonValueKind.Object ? DaikinEquipment.HeatPump
                    : airGateway ? DaikinEquipment.AirConditioner
                    : DaikinEquipment.Unknown;
                var water = equipment == DaikinEquipment.HeatPump
                    ? new DaikinWater(Celsius(leaving), Celsius(heatingWater),
                        IsCelsius(heatingWater) ? Range(heatingWater, requireSettable: false) : null,
                        Label(point.Node("controlMode").Value().Text(), 32), Label(point.Node("setpointMode").Value().Text(), 32),
                        Flag(point.Node("isInWarningState").Value()), Flag(point.Node("isInEmergencyState").Value()),
                        IsCelsius(leaving) ? leaving.Node("unit").Text() :
                        IsCelsius(heatingWater) ? heatingWater.Node("unit").Text() : null,
                        Flag(heatingWater.Node("settable")))
                    : null;
                var fault = point.Node("isInErrorState").Value().ValueKind == JsonValueKind.True
                    ? Label(point.Node("errorCode").Value().Text(), 64) ?? "DEVICE_FAULT" : null;
                var device = new DaikinDevice(id!, pointId!, Label(point.Node("name").Value().Text(), 128) ?? "Daikin climate device",
                    Label(gateway.Node("deviceModel").Text(), 128) ?? Label(point.Node("modelInfo").Value().Text(), 128) ?? "",
                    reachability, source ?? received, source, Label(power, 32), Label(mode, 32),
                    sensors.Node("roomTemperature").Value().Number(), sensors.Node("outdoorTemperature").Value().Number(),
                    setpoint.Value().Number(), Percent(sensors.Node("roomHumidity").Value().Number()),
                    fanMode == "fixed" ? storedSpeed : null, Label(fanMode, 32),
                    equipment == DaikinEquipment.AirConditioner
                        ? new DaikinControls(Values(point.Node("onOffMode"), "on", "off"), Values(point.Node("operationMode"), "heating", "cooling"),
                            RoomTargetRange(temperature, setpoint, mode, dx23),
                            fanMode == "fixed" || fanModes.Contains("fixed") ? Range(speed) : null, fanModes)
                        : ReadOnlyControls, fault, equipment, water, Available: true, GatewayTimestamp: gatewayTimestamp,
                    ProviderReceivedAt: received, InvalidSourceTime: invalidSource, CachedResponse: cachedResponse,
                    FixedFan: storedSpeed,
                    Consumption: equipment == DaikinEquipment.HeatPump ? Consumption(point.Node("consumptionData").Value()) : null);
                if (!devices.TryAdd(device.ExternalId, device)) throw new DaikinFailure("duplicateIdentity");
            }
        }
        return devices.Values.ToArray();
    }

    public static DaikinChange? Validate(DaikinDevice device, DaikinCommand command)
    {
        if (device.Equipment != DaikinEquipment.AirConditioner || command.Value is null or { Length: > 32 }) return null;
        return command.Operation switch
        {
            "power" when device.Controls.Power.Contains(command.Value) =>
                new("onOffMode", null, command.Value, device.Power == command.Value),
            "mode" when device.Controls.Modes.Contains(command.Value) =>
                new("operationMode", null, command.Value, device.Mode == command.Value),
            "temperature" when Numeric(command.Value, device.Controls.Temperature) is { } temperature =>
                new("temperatureControl", $"/operationModes/{device.Mode}/setpoints/roomTemperature", temperature, device.Target == temperature),
            // A speed outside fixed mode is valid only when the unit can switch to fixed; the service plans that switch first.
            "fan" when Numeric(command.Value, device.Controls.Fan) is { } speed && FanWritableMode(device) &&
                (device.FanMode == "fixed" || CanSelectFanMode(device, "fixed")) =>
                new("fanControl", $"/operationModes/{device.Mode}/fanSpeed/modes/fixed", speed, device.Fan == speed),
            "fanMode" when FanWritableMode(device) && CanSelectFanMode(device, command.Value) =>
                new("fanControl", $"/operationModes/{device.Mode}/fanSpeed/currentMode", command.Value, device.FanMode == command.Value),
            _ => null
        };
    }

    private static bool FanWritableMode(DaikinDevice device) =>
        device.Mode is "heating" or "cooling" or "auto" or "fanOnly" or "dry";

    private static bool CanSelectFanMode(DaikinDevice device, string value) =>
        value is "auto" or "quiet" or "fixed" && (device.Controls.FanModes ?? []).Contains(value);

    /// <summary>Reads consumptionData.value; a series is kept only with a kWh unit and arrays of the documented lengths.</summary>
    internal static DaikinConsumption? Consumption(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        var keys = new List<string>();
        foreach (var source in value.EnumerateObject())
            if (source.Value.ValueKind == JsonValueKind.Object)
                foreach (var purpose in source.Value.EnumerateObject())
                    if (purpose.Value.ValueKind == JsonValueKind.Object) keys.Add($"{source.Name}.{purpose.Name}");
        var electrical = Series(value.Node("electrical"));
        var heat = Series(value.Node("thermal"));
        return electrical is null && heat is null && keys.Count == 0 ? null : new(electrical, heat, keys.Order(StringComparer.Ordinal).ToArray());

        static DaikinEnergySeries? Series(JsonElement source)
        {
            if (source.Node("unit").Text() != "kWh" || source.Node("heating") is not { ValueKind: JsonValueKind.Object } heating) return null;
            var series = new DaikinEnergySeries(Buckets(heating.Node("d"), 24), Buckets(heating.Node("w"), 14), Buckets(heating.Node("m"), 24));
            return series.D is null && series.W is null && series.M is null ? null : series;
        }

        static decimal?[]? Buckets(JsonElement array, int length)
        {
            if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() != length) return null;
            return array.EnumerateArray().Select(item => item.Number() is >= 0 and <= 1_000_000 and var number ? number : (decimal?)null).ToArray();
        }
    }

    private static bool IsCelsius(JsonElement characteristic) => characteristic.Node("unit").Text() is "C" or "°C";

    private static DaikinRange? RoomTargetRange(JsonElement characteristic, JsonElement setpoint, string? mode, bool dx23)
    {
        if (mode is not ("heating" or "cooling") || Range(setpoint) is not { } range) return null;
        if (IsCelsius(setpoint)) return range;

        // These dx23 profiles omit the unit. ONECTA returned the same profiles in Celsius on a dx4 gateway.
        if (!dx23 || setpoint.Node("unit").ValueKind != JsonValueKind.Undefined || !characteristic.Settable() ||
            setpoint.Value().Number() is not { } current || !range.Allows(current))
            return null;
        return mode == "heating" && range is { Min: 10, Max: 30, Step: 0.5m } ||
            mode == "cooling" && range is { Min: 18, Max: 32, Step: 0.5m } ? range : null;
    }

    private static decimal? Celsius(JsonElement characteristic) => IsCelsius(characteristic) ? characteristic.Value().Number() : null;

    private static bool? Flag(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    private static decimal? Numeric(string value, DaikinRange? range) =>
        range is not null && decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var result) && range.Allows(result) ? result : null;

    private static DaikinRange? Range(JsonElement node, bool requireSettable = true) => (!requireSettable || node.Settable()) &&
        node.Node("minValue").Number() is >= -100 and <= 200 and var min &&
        node.Node("maxValue").Number() is >= -100 and <= 200 and var max &&
        node.Node("stepValue").Number() is > 0 and <= 100 and var step && min <= max ? new(min, max, step) : null;

    private static string[] Values(JsonElement node, params string[] allowed)
    {
        var values = node.Node("values");
        return node.Settable() && values.ValueKind == JsonValueKind.Array
            ? allowed.Where(value => values.EnumerateArray().Any(item => item.Text() == value)).ToArray() : [];
    }

    private static DateTimeOffset? Timestamp(JsonElement value, DateTimeOffset received) =>
        value.Text() is { Length: >= 20 } text && (text.EndsWith('Z') || text[^6] is '+' or '-') &&
            value.TryGetDateTimeOffset(out var at) &&
            at > DateTimeOffset.UnixEpoch && at <= received ? at.ToUniversalTime() : null;

    private static decimal? Percent(decimal? value) => value is >= 0 and <= 100 ? value : null;
    private static bool SafeId(string? value) => value is { Length: > 0 and <= 63 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
    private static string? Label(string? value, int max) => value is not null && !string.IsNullOrWhiteSpace(value) &&
        value.Length <= max && !value.Any(char.IsControl) ? value : null;

    internal static JsonElement Node(this JsonElement node, string? key) => key is not null &&
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) ? value : default;
    internal static JsonElement Value(this JsonElement node) => node.Node("value");
    internal static string? Text(this JsonElement node) => node.ValueKind == JsonValueKind.String ? node.GetString() : null;
    internal static decimal? Number(this JsonElement node) =>
        node.ValueKind == JsonValueKind.Number && node.TryGetDecimal(out var number) ? number : null;
    private static bool Settable(this JsonElement node) => node.Node("settable").ValueKind == JsonValueKind.True;
}
