using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Packboat.Client;

/// <summary>Adds Packboat to an app with dependency injection.</summary>
public static class PackboatServices
{
    /// <summary>Lets your classes ask for a <see cref="PackboatClient"/>.</summary>
    /// <param name="services">The services of your app.</param>
    /// <param name="configure">Fills in the address and the key, such as from your configuration.</param>
    /// <returns>Use this to change the HTTP client, such as for a proxy. Don't let it send changes again after an error: that could deploy or roll back twice. With the standard resilience handler, call DisableForUnsafeHttpMethods.</returns>
    public static IHttpClientBuilder AddPackboat(this IServiceCollection services, Action<PackboatOptions> configure)
    {
        services.Configure(configure);
        return services.AddHttpClient<PackboatClient>((provider, http) => PackboatClient.Prepare(http, provider.GetRequiredService<IOptions<PackboatOptions>>().Value))
            .ConfigurePrimaryHttpMessageHandler(PackboatClient.Handler);
    }
}
