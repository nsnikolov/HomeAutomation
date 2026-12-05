using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;

namespace HomeAutomation.Infrastructure.DaikinLocal;

public static class DaikinLocalRegistration
{
    /// <summary>Options from <c>DaikinLocal</c> (off by default), the read-only client, the status registry and the poller.</summary>
    public static IServiceCollection AddDaikinLocal(this IServiceCollection services)
    {
        services.AddSingleton(provider =>
        {
            try { return provider.GetRequiredService<IConfiguration>().GetSection("DaikinLocal").Get<DaikinLocalOptions>() ?? new DaikinLocalOptions(); }
            catch (InvalidOperationException) { return new DaikinLocalOptions { PollSeconds = -1 }; }
        });
        services.AddSingleton<DaikinLocalStatus>();
        services.AddHttpClient<DaikinLocalClient>(DaikinLocalClient.Configure)
            .ConfigurePrimaryHttpMessageHandler(DaikinLocalClient.Handler)
            .RemoveAllLoggers();
        services.AddSingleton<IDaikinLocalStore, DaikinLocalStore>();
        services.AddTransient<DaikinLocalPoller>();
        return services;
    }
}
