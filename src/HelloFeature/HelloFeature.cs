using CShells.AspNetCore.Features;
using CShells.Features;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[ShellFeature("Hello")]
public sealed class HelloFeature : IWebShellFeature
{
    public string Greeting { get; set; } = "Hello from the Nuplane developer portal.";
    public int AttemptLimit { get; set; } = 3;

    public void ConfigureServices(IServiceCollection services) => services.AddSingleton(new HelloMessage(Greeting));

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment)
    {
        // People open the address of an application without a path.
        foreach (var path in new[] { "/", "/hello" }) endpoints.MapGet(path, ([FromServices] HelloMessage message) => message.Text);
    }
}

public sealed record HelloMessage(string Text);
