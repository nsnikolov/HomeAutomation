using HomeAutomation.Infrastructure.DaikinLocal;
using HomeAutomation.Infrastructure.MySql;

namespace HomeAutomation.Api;

/// <summary>
/// Reads the configured Daikin units over the LAN (read-only), separately from the ONECTA worker, whose polling, budget, commands
/// and confirmation are unchanged. Off unless <c>DaikinLocal:Enabled</c> is true and the settings are valid.
/// </summary>
internal sealed class DaikinLocalWorker(DaikinLocalOptions options, IServiceProvider services, Migrations migrations, TimeProvider clock,
    ILogger<DaikinLocalWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled) return;
        if (options.Problems() is { Count: > 0 } problems)
        {
            logger.LogWarning(6300, "The local Daikin source stays off: {Problems}", string.Join(" ", problems));
            return;
        }
        logger.LogInformation(6301, "The local Daikin source reads {Count} device(s) every {Seconds} s (read-only).",
            options.Devices.Count, options.PollSeconds);
        var poller = services.GetRequiredService<DaikinLocalPoller>();
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = TimeSpan.FromSeconds(options.PollSeconds);
            try
            {
                if (await migrations.VerifyAsync(stoppingToken)) delay = await poller.RunDueAsync(stoppingToken);
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(6302, "The local Daikin pass failed ({ErrorType}); retrying later.", error.GetType().Name);
            }
            await Task.Delay(delay, clock, stoppingToken);
        }
    }
}
