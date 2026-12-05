namespace HomeAutomation.Domain;

/// <summary>
/// Which stream's reading a live view shows when several streams report one metric of one endpoint (for example the ONECTA cloud
/// and the local Daikin LAN adapter, or Tuya snapshots and sensor reports). One rule for the device pages, the dashboard, the
/// property state, alert evaluation and the automation signal reader:
/// <list type="number">
/// <item>a reading still inside its own stream's freshness window beats one that is not;</item>
/// <item>among those, the newest observation wins;</item>
/// <item>on an equal observation time the local stream wins.</item>
/// </list>
/// When no stream is fresh, the newest reading is shown (and marked stale by the caller). Streams are never merged.
/// </summary>
public static class SourceSelection
{
    /// <summary>The local, read-only Daikin LAN adapter (classic <c>/aircon/*</c> HTTP API).</summary>
    public const string DaikinLocal = "daikin-local";

    /// <summary>Lower is preferred when two fresh readings have the same observation time.</summary>
    public static int TieBreak(string source) => source == DaikinLocal ? 0 : 1;

    /// <param name="freshness">Each stream's own freshness window (the same hold the live views and history use).</param>
    public static T? Pick<T>(IEnumerable<T> candidates, Func<T, DateTimeOffset?> observedAt, Func<T, string> source,
        Func<T, TimeSpan> freshness, DateTimeOffset now) where T : class =>
        Pick(candidates, observedAt, source, item => Telemetry.Quality(observedAt(item), now, freshness(item)) == ReadingQuality.Fresh);

    /// <param name="fresh">Whether the candidate is inside its stream's freshness window.</param>
    public static T? Pick<T>(IEnumerable<T> candidates, Func<T, DateTimeOffset?> observedAt, Func<T, string> source,
        Func<T, bool> fresh) where T : class =>
        candidates
            .OrderByDescending(fresh)
            .ThenByDescending(item => observedAt(item) ?? DateTimeOffset.MinValue)
            .ThenBy(item => TieBreak(source(item)))
            .FirstOrDefault();
}
