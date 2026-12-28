using System.Security.Claims;
using CShells.AspNetCore.Configuration;
using CShells.AspNetCore.Extensions;
using CShells.DependencyInjection;
using CShells.Lifecycle;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using MinimalEndpoints;
using Nuplane.Portal;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;

if (args is ["--installation", var command])
{
    Environment.ExitCode = await InstallationCommands.RunAsync(command, Console.In);
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = BuildEndpoints.UploadLimit);
var local = builder.Environment.IsDevelopment();
var authority = builder.Configuration["Identity:Authority"] ?? throw new InvalidOperationException("Set Identity:Authority.");
if (!local && !authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
    throw new InvalidOperationException("Identity:Authority must be an HTTPS address.");
builder.AddPortalInfrastructure();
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
builder.Services.AddHttpClient<ConfiguredFeed>().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<OciRegistry>();
builder.Services.AddScoped<AzureDeployments>();
builder.Services.AddScoped<ProjectBuilds>();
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
builder.Services.AddSingleton<InvitationEmail>();
builder.Services.AddHttpClient(nameof(InvitationEmail)).RemoveAllLoggers()
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddHostedService<AutomaticBuildService>();
builder.Services.AddHostedService<ProjectBuildService>();
builder.Services.AddHttpClient<ContainerRegistryReleases>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .RedactLoggedHeaders(_ => true)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddHttpClient<LocalBerthClient>(client => client.Timeout = TimeSpan.FromSeconds(15))
    .RedactLoggedHeaders(_ => true)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });
builder.Services.AddAntiforgery(options => options.HeaderName = "X-CSRF");
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = InstallationNamespace.Of(builder.Configuration) + ".session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = local ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        options.Events.OnValidatePrincipal = SignedIn.RejectEndedAsync;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    })
    .AddOpenIdConnect(options =>
    {
        options.Authority = authority;
        options.ClientId = builder.Configuration["Identity:ClientId"] ?? "nuplane-portal";
        options.ClientSecret = builder.Configuration["Identity:ClientSecret"]
            ?? throw new InvalidOperationException("Set Identity:ClientSecret.");
        options.RequireHttpsMetadata = !(local && new Uri(authority).IsLoopback);
        if (builder.Configuration["Identity:MetadataAddress"] is { Length: > 0 })
        {
            // On one server the portal reads the keys and exchanges codes inside the machine. The browser and the issuer keep the public address.
            var metadata = InternalAddress.Require(builder.Configuration, "Identity:MetadataAddress");
            options.MetadataAddress = metadata.AbsoluteUri;
            options.RequireHttpsMetadata = metadata.Scheme == Uri.UriSchemeHttps;
        }
        options.ResponseType = "code";
        options.UsePkce = true;
        options.MapInboundClaims = false;
        options.SaveTokens = true;
        options.Events.OnTicketReceived = context =>
        {
            // Keep the ID token for single sign-out. The portal itself uses its session cookie.
            if (context.Properties is { } properties)
            {
                var idToken = properties.GetTokens().Where(token => token.Name == "id_token").ToArray();
                properties.StoreTokens(idToken);
            }
            return Task.CompletedTask;
        };
        options.Scope.Add("email");
        options.Events.OnTokenValidated = context =>
        {
            if (context.Principal?.Identity is ClaimsIdentity identity)
            {
                identity.AddClaim(new Claim(PortalFeature.IssuerClaim, context.SecurityToken.Issuer));
                SignedIn.Mark(identity, TimeProvider.System.GetUtcNow());
            }
            return Task.CompletedTask;
        };
    });
var operatorSubjects = builder.Configuration.GetSection("Identity:OperatorSubjects").Get<string[]>() ?? [];
builder.Services.AddAuthorization(options => options.AddPolicy(Permission.InstallationManage, policy => policy
    .RequireAuthenticatedUser()
    .RequireAssertion(context => operatorSubjects.Contains(context.User.FindFirstValue("sub"), StringComparer.Ordinal))));

builder.Services.AddPublicApi();

var app = builder.Build();
await app.InitializePortalDatabaseAsync(authority.TrimEnd('/'), local && builder.Configuration.GetValue<bool>("Portal:Seed"));
app.UsePublicApi();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/health", () => Results.Ok());
app.MapGet(InvitationEmail.ReturnPath, (HttpContext http) =>
{
    http.Response.Headers.CacheControl = "no-store";
    http.Response.Headers["Referrer-Policy"] = "no-referrer";
    // The browser carries the invitation fragment to the redirect destination.
    return Results.LocalRedirect("/");
});
app.MapPublicApi();
app.MapRunnerFeed();
app.MapWebServerAgent();
app.MapGet("/auth/login", (string? returnQuery) =>
{
    var query = returnQuery is { Length: > 1 and <= 1024 } && returnQuery[0] == '?' &&
        !returnQuery.Contains('#') && !returnQuery.Any(char.IsControl) ? returnQuery : "";
    return Results.Challenge(new AuthenticationProperties { RedirectUri = "/" + query },
        [OpenIdConnectDefaults.AuthenticationScheme]);
});
app.MapPost("/auth/logout", async (HttpContext context, IAntiforgery antiforgery) =>
{
    if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
    return Results.SignOut(new AuthenticationProperties { RedirectUri = "/" },
        [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
}).RequireAuthorization();

// The outbox belongs to the running host. Preserve its request scope before CShells switches providers.
app.Use((context, next) =>
{
    context.Features.Set(new PortalHostServices(context.RequestServices));
    return next(context);
});
app.MapShells();
await app.Services.GetRequiredService<IShellRegistry>().GetOrActivateAsync("api", CancellationToken.None);
app.Run();

internal sealed record PortalHostServices(IServiceProvider Provider);
