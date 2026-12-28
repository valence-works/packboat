using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Packboat.Client;

/// <summary>Adds Packboat to an app with dependency injection.</summary>
public static class PackboatServices
{
    /// <summary>Lets your classes ask for a <see cref="PackboatClient"/>.</summary>
    /// <param name="services">The services of your app.</param>
    /// <param name="configure">Fills in the address and the key, such as from your configuration.</param>
    /// <returns>Use this to change the HTTP client, such as for a proxy. Keep AddStandardResilienceHandler away from it: that sends changes again after an error, which could deploy twice, and it gives up on a build that is still getting its packages.</returns>
    public static IHttpClientBuilder AddPackboat(this IServiceCollection services, Action<PackboatOptions> configure)
    {
        services.Configure(configure);
        return services.AddHttpClient<PackboatClient>((provider, http) => PackboatClient.Prepare(http, provider.GetRequiredService<IOptions<PackboatOptions>>().Value))
            // Your app can have its own handler for all its clients, such as for a proxy.
            .ConfigurePrimaryHttpMessageHandler((handler, _) =>
            {
                if (handler is SocketsHttpHandler sockets) sockets.AllowAutoRedirect = false;
                else if (handler is HttpClientHandler client) client.AllowAutoRedirect = false;
            });
    }
}
