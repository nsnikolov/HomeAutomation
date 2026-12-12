using HomeAutomation.Infrastructure.DaikinLocal;
using HomeAutomation.Infrastructure.MySql;

namespace HomeAutomation.Api;

/// <summary>
/// Reads the configured Daikin units over the LAN (read-only), separately from the ONECTA worker, whose polling, budget, commands
/// and confirmation are unchanged. On every pass it applies the current settings: the property profiles from Settings (a save wakes it
/// at once), else the installation configuration; <c>DaikinLocal:Enabled=false</c> set explicitly keeps it off whatever the profiles say.
/// </summary>
internal sealed class DaikinLocalWorker(DaikinLocalOptions options, DaikinLocalConfiguration configuration, DaikinLocalProfiles profiles,
    DaikinLocalSignal signal, IServiceProvider services, Migrations migrations, TimeProvider clock, ILogger<DaikinLocalWorker> logger)
    : BackgroundService
{
    /// <summary>How often settings are re-read while nothing is due.</summary>
    internal static readonly TimeSpan Recheck = TimeSpan.FromSeconds(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (configuration.ExplicitlyDisabled)
        {
            options.Apply(false, options.PollSeconds, []);
            logger.LogInformation(6303, "DaikinLocal:Enabled=false is set in the installation configuration; the local Daikin source stays off and property profiles are not used.");
            return;
        }
        var poller = services.GetRequiredService<DaikinLocalPoller>();
        string? reported = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            var delay = Recheck;
            try
            {
                if (await migrations.VerifyAsync(stoppingToken))
                {
                    var choice = DaikinLocalEffective.Resolve(configuration, await profiles.AllAsync(stoppingToken));
                    options.Apply(choice.Enabled, choice.PollSeconds, choice.Devices);
                    var summary = $"{choice.Enabled}|{choice.Source}|{choice.PollSeconds}|{string.Join(",", choice.Devices.Select(device => $"{device.DeviceId}@{device.Host}"))}|{string.Join(" ", choice.Problems)}";
                    if (summary != reported)
                    {
                        reported = summary;
                        if (choice.Problems.Count > 0)
                            logger.LogWarning(6300, "The local Daikin source stays off ({Source}): {Problems}", choice.Source, string.Join(" ", choice.Problems));
                        else if (choice.Enabled)
                            logger.LogInformation(6301, "The local Daikin source reads {Count} device(s) every {Seconds} s from the {Source} (read-only).",
                                choice.Devices.Count, choice.PollSeconds, choice.Source);
                        else
                            logger.LogInformation(6304, "The local Daikin source is off ({Source}).", choice.Source);
                    }
                    if (choice.Enabled)
                    {
                        var due = await poller.RunDueAsync(stoppingToken);
                        if (due < delay) delay = due;
                    }
                }
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(6302, "The local Daikin pass failed ({ErrorType}); retrying later.", error.GetType().Name);
            }
            await signal.WaitAsync(delay, clock, stoppingToken);
        }
    }
}
