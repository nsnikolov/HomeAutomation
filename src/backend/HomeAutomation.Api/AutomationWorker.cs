using System.Collections.Concurrent;
using HomeAutomation.Application;
using HomeAutomation.Infrastructure.MySql;
using Microsoft.AspNetCore.SignalR;

namespace HomeAutomation.Api;

/// <summary>Collects properties whose telemetry or incidents changed. Memory is bounded by the number of properties.</summary>
public sealed class AutomationTriggerQueue : IAutomationTrigger
{
    private readonly ConcurrentDictionary<long, byte> changed = new();
    private readonly SemaphoreSlim signal = new(0, 1);

    public void PropertyChanged(long propertyId)
    {
        changed.TryAdd(propertyId, 0);
        try { signal.Release(); }
        catch (SemaphoreFullException) { }
    }

    public async Task<IReadOnlyCollection<long>> WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (changed.IsEmpty) await signal.WaitAsync(timeout, ct);
        var drained = new List<long>();
        foreach (var property in changed.Keys)
            if (changed.TryRemove(property, out _)) drained.Add(property);
        return drained;
    }
}

/// <summary>
/// Evaluates automation rules independently of open browsers: soon after telemetry or incidents change, and in a sweep for schedules,
/// hold periods and readback of live commands. Each evaluation uses a fresh scope for the provider controls. Failures are logged by type only.
/// </summary>
internal sealed class AutomationWorker(AutomationTriggerQueue trigger, AutomationEngine engine, IServiceScopeFactory scopes,
    NotificationDispatcher dispatcher, Migrations migrations, AutomationOptions options, IHubContext<MonitoringHub> hub, TimeProvider clock,
    ILogger<AutomationWorker> logger) : BackgroundService
{
    private static readonly TimeSpan Coalesce = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan SchemaRetry = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested && !await ReadyAsync(stoppingToken))
            await Task.Delay(SchemaRetry, clock, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
        var nextSweep = clock.GetUtcNow();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = clock.GetUtcNow();
                HashSet<long> due;
                if (now >= nextSweep)
                {
                    due = [.. await engine.PropertiesDueAsync(stoppingToken), .. await trigger.WaitAsync(TimeSpan.Zero, stoppingToken)];
                    nextSweep = now + TimeSpan.FromSeconds(options.SweepSeconds);
                }
                else
                {
                    var changed = await trigger.WaitAsync(nextSweep - now, stoppingToken);
                    if (changed.Count == 0) continue;
                    await Task.Delay(Coalesce, clock, stoppingToken);
                    due = [.. changed, .. await trigger.WaitAsync(TimeSpan.Zero, stoppingToken)];
                }
                foreach (var property in due.Order())
                {
                    try
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        var controls = scope.ServiceProvider.GetServices<IAutomationDeviceControl>().ToArray();
                        var result = await engine.EvaluateAsync(property, controls, stoppingToken);
                        if (result.Notifications.Count > 0 || result.IncidentsChanged)
                            await dispatcher.DispatchAsync(new AlertEvaluationResult(property, result.IncidentsChanged, result.Notifications), stoppingToken);
                        if (result.Runs > 0 || result.IncidentsChanged)
                            await hub.Clients.Group(MonitoringHub.Group(property)).SendAsync("automationsChanged", new { propertyId = property }, stoppingToken);
                    }
                    catch (Exception error) when (error is not OperationCanceledException)
                    {
                        logger.LogWarning("Automation evaluation for property {PropertyId} failed ({ErrorType}).", property, error.GetType().Name);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                logger.LogWarning("Automation sweep failed ({ErrorType}); retrying at the next sweep.", error.GetType().Name);
                nextSweep = clock.GetUtcNow() + TimeSpan.FromSeconds(options.SweepSeconds);
                await Task.Delay(TimeSpan.FromSeconds(options.SweepSeconds), clock, stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
            }
        }
    }

    private async Task<bool> ReadyAsync(CancellationToken ct)
    {
        try
        {
            if (await migrations.VerifyAutomationsAsync(ct)) return true;
            logger.LogInformation("Automation evaluation waits for database migrations 021 and 027.");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning("Automation evaluation could not check the database schema ({ErrorType}).", error.GetType().Name);
        }
        return false;
    }
}
