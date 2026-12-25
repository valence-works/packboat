using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;

internal static class HostedPortal
{
    // Use the application's actual entry point, authentication, and Kestrel. Replace only the Azure read adapter.
    public static async Task RunAsync()
    {
        var address = new Uri(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")!);
        if (!address.IsLoopback) throw new InvalidOperationException("The test portal must use loopback.");
        var contentRoot = Environment.GetEnvironmentVariable("ASPNETCORE_CONTENTROOT")!;
        await using var application = new WebApplicationFactory<PortalFeature>().WithWebHostBuilder(builder =>
        {
            builder.UseContentRoot(contentRoot);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IHostedBerthObserver>();
                services.RemoveAll<IAzureApplicationAccess>();
                services.AddSingleton<IAzureApplicationAccess, FixtureAzureAccess>();
                services.AddHttpContextAccessor();
                services.AddHttpClient<FixtureHostedTarget>();
                services.AddSingleton<IHostedBerthObserver>(services => services.GetRequiredService<FixtureHostedTarget>());
            });
        });
        application.UseKestrel(options => options.Listen(IPAddress.Loopback, address.Port));
        application.StartServer();
        var stopped = application.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;
        try { await Task.Delay(Timeout.Infinite, stopped); }
        catch (OperationCanceledException) when (stopped.IsCancellationRequested) { }
    }
}
