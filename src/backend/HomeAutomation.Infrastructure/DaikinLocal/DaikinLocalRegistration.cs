using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace HomeAutomation.Infrastructure.DaikinLocal;

public static class DaikinLocalRegistration
{
    /// <summary>Options from <c>DaikinLocal</c> (off by default), the read-only client, the status registry and the poller.</summary>
    public static IServiceCollection AddDaikinLocal(this IServiceCollection services)
    {
        services.AddSingleton(provider => DaikinLocalConfiguration.From(provider.GetRequiredService<IConfiguration>()));
        // The effective settings, shared with the Daikin page and the readers; the worker applies the profiles or configuration to it.
        services.AddSingleton(provider =>
        {
            var configuration = provider.GetRequiredService<DaikinLocalConfiguration>();
            var effective = new DaikinLocalOptions();
            if (!configuration.ExplicitlyDisabled)
                effective.Apply(configuration.Configured.Enabled, configuration.Configured.PollSeconds, configuration.Configured.Devices);
            return effective;
        });
        services.AddSingleton<DaikinLocalStatus>();
        services.AddSingleton<DaikinLocalSignal>();
        services.AddSingleton<DaikinLocalProfiles>();
        services.AddHttpClient<DaikinLocalClient>(DaikinLocalClient.Configure)
            .ConfigurePrimaryHttpMessageHandler(DaikinLocalClient.Handler)
            .RemoveAllLoggers();
        services.AddSingleton<IDaikinLocalStore, DaikinLocalStore>();
        services.AddTransient<DaikinLocalPoller>();
        return services;
    }
}
