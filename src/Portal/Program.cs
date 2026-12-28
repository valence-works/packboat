using System.Security.Claims;
using CShells.AspNetCore.Configuration;
using CShells.AspNetCore.Extensions;
using CShells.DependencyInjection;
using CShells.Lifecycle;
using MinimalEndpoints;
using Nuplane.Portal;
using Nuplane.Portal.Api;
using Nuplane.Portal.Identity;
using Nuplane.Portal.Persistence;

if (args is ["--installation", var command])
{
    Environment.ExitCode = await InstallationCommands.RunAsync(command, Console.In);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = BuildEndpoints.UploadLimit);
// Without its website, Packboat only works through its API, with keys. Then it needs nobody who signs people in.
var website = builder.Configuration.GetValue("Portal:Website", true);
builder.AddPortalInfrastructure();
builder.Services.AddHttpClient<ConfiguredFeed>().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<OciRegistry>();
builder.Services.AddScoped<AzureDeployments>();
builder.Services.AddScoped<ProjectBuilds>();
builder.Services.AddScoped<CloudRequests>();
builder.Services.AddScoped<ResourceRegistration>();
builder.Services.AddScoped<AccessControl>();
builder.Services.AddScoped<IApplicationTarget, LocalDockerTarget>();
builder.Services.AddScoped<IApplicationTarget, KubernetesTarget>();
builder.Services.AddHttpClient<IHostedBerthObserver, AzureHostedBerthObserver>(client => client.Timeout = TimeSpan.FromSeconds(10))
    .RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddHttpClient<IAzureApplicationAccess, AzureApplicationAccess>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddHttpClient(OciRegistry.PublicClient, client => client.Timeout = TimeSpan.FromSeconds(15)).RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(services => WorkspaceNetwork.CreateHandler(services.GetRequiredService<IWebHostEnvironment>(),
        services.GetRequiredService<IConfiguration>(), developmentLoopback: false));
builder.Services.AddHttpClient(WorkspaceNetwork.Client).RedactLoggedHeaders(_ => true).ConfigurePrimaryHttpMessageHandler(services =>
    WorkspaceNetwork.CreateHandler(services.GetRequiredService<IWebHostEnvironment>(), services.GetRequiredService<IConfiguration>()));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<WebServers>();
builder.Services.AddSingleton<BackupWarning>();
builder.Services.AddHostedService<AutomaticBuildService>();
builder.Services.AddHostedService<ProjectBuildService>();
builder.Services.AddHttpClient<ContainerRegistryReleases>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .RedactLoggedHeaders(_ => true)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddHttpClient<LocalBerthClient>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .RedactLoggedHeaders(_ => true)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
if (website)
{
    builder.Services.AddCShellsAspNetCore(shells => shells
        .WithAssemblies(typeof(PortalFeature).Assembly)
        .WithConfigurationProvider(builder.Configuration)
        .WithWebRouting(options =>
        {
            options.EnablePathRouting = true;
            // The API for programs belongs to the host. Inside the shell at /api it would get its own copy of every service, and that copy never starts.
            options.ExcludePaths = [PublicApi.Path];
        }));
    builder.Services.AddMinimalEndpoints();
    builder.Services.AddSingleton<InvitationEmail>();
    builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF");
    builder.AddSignIn();
    var operatorSubjects = builder.Configuration.GetSection("Identity:OperatorSubjects").Get<string[]>() ?? [];
    builder.Services.AddAuthorization(options => options.AddPolicy(Permission.InstallationManage, policy => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(context => operatorSubjects.Contains(context.User.FindFirstValue("sub"), StringComparer.Ordinal))));
}

builder.Services.AddHttpClient(AzureConnecting.Client, client => client.Timeout = TimeSpan.FromSeconds(30))
    .RemoveAllLoggers().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddPublicApi();

var app = builder.Build();
await app.InitializePortalDatabaseAsync(builder.Configuration.Authority() ?? "", website && builder.Environment.IsDevelopment() && builder.Configuration.GetValue<bool>("Portal:Seed"));
app.UsePublicApi();
if (website)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", () => Results.Ok());
app.MapPublicApi();
app.MapRunnerFeed();
app.MapWebServerAgent();
if (website)
{
    app.MapGet(InvitationEmail.ReturnPath, (HttpContext http) =>
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        // The browser carries the invitation fragment to the redirect destination.
        return Results.LocalRedirect("/");
    });
    app.MapSignIn();

    // The outbox belongs to the running host. Preserve its request scope before CShells switches providers.
    app.Use((context, next) =>
    {
        context.Features.Set(new PortalHostServices(context.RequestServices));
        return next(context);
    });
    app.MapShells();
    var shell = await app.Services.GetRequiredService<IShellRegistry>().GetOrActivateAsync("api", CancellationToken.None);
    KeycloakFeature.RequireWhenConfigured(shell.ServiceProvider, builder.Configuration);
}
else app.MapGet("/", () => $"This Packboat has no website. Programs use its API at {PublicApi.Path}, with a key.\n");
app.Run();

internal sealed record PortalHostServices(IServiceProvider Provider);
