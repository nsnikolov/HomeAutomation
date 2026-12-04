using HomeAutomation.Domain;

namespace HomeAutomation.Application;

// The property's daily and weekly energy report: totals per local day kept in MySQL, the cost of grid import at one tariff, and short
// summaries sent through the notification channels. Values are measured (provider counters) or estimated (power integrated over the
// covered time); the two are never added silently: a total that includes an estimate is an estimate.

/// <param name="Source">measured, estimated or none.</param>
/// <param name="Coverage">For an estimate, the covered share of the elapsed day (0..1).</param>
/// <param name="Partial">Some inputs are missing or incomplete for the day.</param>
public sealed record EnergyAmount(double? Kwh, string Source, double? Coverage = null, bool Partial = false)
{
    public static readonly EnergyAmount None = new(null, "none");
}

/// <param name="Provider">ewelink or daikin.</param>
public sealed record EnergyDeviceDay(long DeviceId, string Name, string Provider, EnergyAmount Energy);

/// <param name="SolarShare">Share of consumption not covered by grid import, approximate (0..1).</param>
/// <param name="SurplusHours">Hours with the solar surplus rule's power-on change applied, and its estimated energy.</param>
public sealed record EnergyDay(DateOnly Date, DateTimeOffset Start, DateTimeOffset End, bool Closed, EnergyAmount Solar, EnergyAmount Consumption,
    EnergyAmount GridImport, EnergyAmount BatteryCharged, EnergyAmount BatteryDischarged, IReadOnlyList<EnergyDeviceDay> Devices, double? SolarShare,
    double? SurplusHours, double? SurplusKwh, bool SurplusSimulated, DateTimeOffset ComputedAt);

/// <summary>Cost of grid import and the approximate value of the consumption that solar covered, at the property's single tariff.</summary>
public sealed record EnergyCost(decimal? PricePerKwh, string Currency, decimal? ImportCost, decimal? SolarSavings);

/// <param name="Weekday">1 = Monday .. 7 = Sunday.</param>
public sealed record EnergyReportSettings(decimal? GridPricePerKwh, bool DailyEnabled = true, string DailyTime = "08:00", bool WeeklyEnabled = true,
    int WeeklyDay = 1, string WeeklyTime = "08:00");

/// <param name="Period">day or week.</param>
/// <param name="Totals">The sum of the days (for a day, the day itself).</param>
public sealed record EnergyReportView(string Period, DateOnly From, DateOnly To, IReadOnlyList<EnergyDay> Days, EnergyDay Totals, EnergyCost Cost,
    bool CanEdit, EnergyReportSettings Settings, string TimeZone);

public interface IEnergyReports
{
    /// <summary>A day, or the Monday-to-Sunday week that contains <paramref name="date"/>. Null when the property is not the user's.</summary>
    Task<EnergyReportView?> ReportAsync(string user, long property, string period, DateOnly date, CancellationToken ct);
    Task<ManagementResult> SaveSettingsAsync(string user, long property, EnergyReportSettings settings, CancellationToken ct);
}

public static class EnergyReportMath
{
    /// <summary>
    /// The sum of several amounts. Measured plus estimated is an estimate; any missing or partial part makes the sum partial; no value at
    /// all gives no value. Coverage is the lowest coverage of the estimated parts.
    /// </summary>
    public static EnergyAmount Sum(IEnumerable<EnergyAmount> parts)
    {
        var items = parts.ToArray();
        var known = items.Where(item => item.Kwh is not null).ToArray();
        if (known.Length == 0) return items.Length == 0 ? EnergyAmount.None : EnergyAmount.None with { Partial = items.Any(item => item.Partial) };
        var estimated = known.Any(item => item.Source == "estimated");
        var coverage = known.Where(item => item.Coverage is not null).Select(item => item.Coverage!.Value).DefaultIfEmpty().Min();
        return new EnergyAmount(Math.Round(known.Sum(item => item.Kwh!.Value), 3), estimated ? "estimated" : "measured",
            estimated ? coverage : null, items.Any(item => item.Partial || item.Kwh is null));
    }

    /// <summary>Approximate share of consumption covered by solar and the battery it charged: 1 − import / consumption, kept within 0..1.</summary>
    public static double? SolarShare(EnergyAmount consumption, EnergyAmount import) =>
        consumption.Kwh is > 0 and var load && import.Kwh is { } grid ? Math.Round(Math.Clamp(1 - grid / load, 0, 1), 3) : null;

    public static EnergyCost Cost(EnergyDay day, decimal? price)
    {
        if (price is not { } tariff) return new EnergyCost(null, "EUR", null, null);
        decimal? Money(double? kwh) => kwh is { } value ? Math.Round((decimal)value * tariff, 2) : null;
        var covered = day.Consumption.Kwh is { } load && day.GridImport.Kwh is { } grid ? Math.Max(0, load - grid) : (double?)null;
        return new EnergyCost(tariff, "EUR", Money(day.GridImport.Kwh), Money(covered));
    }

    /// <summary>The days added up: amounts by <see cref="Sum"/>, devices by id, surplus hours and energy.</summary>
    public static EnergyDay Total(IReadOnlyList<EnergyDay> days, DateOnly from, DateOnly to, DateTimeOffset now)
    {
        if (days.Count == 1) return days[0];
        var devices = days.SelectMany(day => day.Devices).GroupBy(device => device.DeviceId)
            .Select(group => new EnergyDeviceDay(group.Key, group.Last().Name, group.Last().Provider, Sum(group.Select(item => item.Energy)))).ToArray();
        var consumption = Sum(days.Select(day => day.Consumption));
        var import = Sum(days.Select(day => day.GridImport));
        double? Add(Func<EnergyDay, double?> value) => days.Any(day => value(day) is not null) ? Math.Round(days.Sum(day => value(day) ?? 0), 3) : null;
        return new EnergyDay(from, days.Count == 0 ? now : days[0].Start, days.Count == 0 ? now : days[^1].End, days.All(day => day.Closed),
            Sum(days.Select(day => day.Solar)), consumption, import, Sum(days.Select(day => day.BatteryCharged)), Sum(days.Select(day => day.BatteryDischarged)),
            devices, SolarShare(consumption, import), Add(day => day.SurplusHours), Add(day => day.SurplusKwh), days.Any(day => day.SurplusSimulated), now);
    }

    private static string Kwh(EnergyAmount amount) => amount.Kwh is { } value
        ? $"{(amount.Source == "estimated" ? "~" : "")}{value.ToString("0.0", System.Globalization.CultureInfo.GetCultureInfo("bg-BG"))} kWh" : "—";

    /// <summary>“Солар 18,4 kWh · консумация 12,1 kWh · внос ~1,2 kWh (0,30 €) · солар 90% · бойлер от излишък 2,5 ч”.</summary>
    public static string Summary(EnergyDay day, EnergyCost cost)
    {
        var bg = System.Globalization.CultureInfo.GetCultureInfo("bg-BG");
        var parts = new List<string> { $"Солар {Kwh(day.Solar)}", $"консумация {Kwh(day.Consumption)}",
            $"внос {Kwh(day.GridImport)}{(cost.ImportCost is { } money ? $" ({money.ToString("0.00", bg)} €)" : "")}" };
        if (day.SolarShare is { } share) parts.Add($"солар ~{Math.Round(share * 100):0}% от консумацията");
        if (day.SurplusHours is > 0 and var hours)
            parts.Add($"бойлер от излишък {hours.ToString("0.0", bg)} ч{(day.SurplusSimulated ? " (симулация)" : "")}");
        return string.Join(" · ", parts);
    }

    /// <summary>The Monday of the week that contains the date.</summary>
    public static DateOnly Monday(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
}
