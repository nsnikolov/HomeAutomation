using System.Globalization;
using HomeAutomation.Application;
using HomeAutomation.Infrastructure.MySql;
using MySqlConnector;

namespace HomeAutomation.Api;

internal sealed class AutomationExamplesArgumentException(string message) : Exception(message);

/// <summary>
/// Explicit, idempotent creation of the example automations for one property. The default is a read-only plan; <c>--execute</c> creates the
/// missing examples, disabled and in simulation, as the property's Owner. Device settings such as allowAutomation are never changed.
/// </summary>
internal static class AutomationExamplesCommand
{
    public const string Command = "--create-automation-examples";
    private const string Property = "--automation-property";
    private const string Execute = "--execute";

    internal sealed record Options(long PropertyId, bool Execute);

    public static bool IsArgument(string arg) => arg is Command || arg == Property || arg.StartsWith(Property + "=", StringComparison.Ordinal);

    public static Options? Parse(string[] args)
    {
        var arguments = args.Where(IsArgument).ToArray();
        if (!arguments.Contains(Command))
        {
            if (arguments.Length > 0) throw new AutomationExamplesArgumentException($"Use {Property} only with {Command}.");
            return null;
        }
        var values = arguments.Where(arg => arg.StartsWith(Property + "=", StringComparison.Ordinal)).ToArray();
        if (arguments.Count(arg => arg == Command) != 1 || values.Length != 1 || arguments.Contains(Property))
            throw new AutomationExamplesArgumentException($"Use {Command} with one {Property}=<id> and optionally {Execute}.");
        return long.TryParse(values[0][(Property.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? new(id, args.Contains(Execute, StringComparer.Ordinal))
            : throw new AutomationExamplesArgumentException("Use a positive numeric property identifier.");
    }

    public static async Task<int> RunAsync(WebApplication app, Options options)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var logger = app.Logger;
        try
        {
            if (!await app.Services.GetRequiredService<Migrations>().VerifyAutomationsAsync(timeout.Token))
            {
                logger.LogError("Automation examples require migrations 021 and 027. Apply migrations with the migration account first.");
                return 1;
            }
            await using var scope = app.Services.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<AutomationStore>();
            var (exists, owner, plan) = await store.PlanExamplesAsync(options.PropertyId, timeout.Token);
            if (!exists || owner is null)
            {
                logger.LogError("Property {PropertyId} does not exist or has no Owner.", options.PropertyId);
                return 1;
            }
            foreach (var (rule, summary, problem) in plan)
                logger.LogInformation("Example {Template} ({Trigger} trigger) {Summary}; disabled, simulate. {Outcome}",
                    rule.TemplateCode, rule.Trigger.Kind, summary, problem is null ? "Will be created." : "Skipped: " + problem);
            var work = plan.Count(item => item.Problem is null);
            logger.LogInformation("Automation examples for property {PropertyId}: {CreateCount} to create, {SkipCount} skipped. Mode: {Mode}.",
                options.PropertyId, work, plan.Count - work, options.Execute ? "execute" : "dry run");
            if (!options.Execute)
            {
                logger.LogInformation("Dry run complete. Nothing was written. Add {ExecuteFlag} to create them.", Execute);
                return 0;
            }
            if (work == 0) return 0;
            var result = await store.CreateExamplesAsync(owner, options.PropertyId, timeout.Token);
            if (result.Status != ManagementStatus.Done)
            {
                logger.LogError("Automation examples were not created: {Message}", result.Message);
                return 1;
            }
            logger.LogInformation("Created the automation examples for property {PropertyId}, disabled and in simulation. Rerunning skips them.",
                options.PropertyId);
            return 0;
        }
        catch (MySqlException error)
        {
            logger.LogError("Automation examples failed with MySQL error {ErrorCode} and SQL state {SqlState}. Nothing was committed.",
                error.ErrorCode, error.SqlState);
            return 1;
        }
    }
}
