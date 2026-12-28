using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nuplane.Portal;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Support;

/// <summary>The real portal in this process, with its own SQLite database. A request says who sends it in a header, so no sign-in service is needed.</summary>
public sealed class PortalHost : WebApplicationFactory<PortalFeature>
{
    internal const string Issuer = "https://identity.test";
    private readonly string _folder = Directory.CreateTempSubdirectory("packboat-portal-").FullName;

    /// <summary>Where the portal looks up images.</summary>
    internal SimulatedDockerHub Images { get; } = new();
    internal SimulatedKeyVault Vault { get; } = new();
    internal SimulatedAzureLogin Azure { get; } = new();
    /// <summary>Where the portal gets packages.</summary>
    internal SimulatedFeed Packages { get; } = new();

    /// <summary>Has the images that projects published.</summary>
    internal SimulatedRegistry Releases { get; } = new();

    /// <summary>False for a Packboat that only works with keys.</summary>
    internal bool Website { get; init; } = true;
    /// <summary>Signs people in for real. Without it, a header says who sends a request.</summary>
    internal SimulatedProvider? Provider { get; init; }
    internal Dictionary<string, string> More { get; init; } = [];
    internal Action<IServiceCollection>? Change { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Portal", $"Data Source={Path.Combine(_folder, "portal.db")}");
        builder.UseSetting("Portal:Artifacts", Path.Combine(_folder, "artifacts"));
        builder.UseSetting("Oci:PublicDockerHub", "true");
        if (Website)
        {
            builder.UseSetting("Identity:Authority", Issuer);
            builder.UseSetting("Identity:ClientSecret", "unused");
            builder.UseSetting("Identity:OperatorSubjects:0", "operator");
        }
        else builder.UseSetting("Portal:Website", "false");
        foreach (var (name, value) in More) builder.UseSetting(name, value);
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IAzureApplicationAccess>(Vault);
            services.AddHttpClient(OciRegistry.PublicClient).ConfigurePrimaryHttpMessageHandler(() => Images);
            services.AddHttpClient(WorkspaceNetwork.Client).ConfigurePrimaryHttpMessageHandler(() => Packages);
            services.AddHttpClient<ContainerRegistryReleases>().ConfigurePrimaryHttpMessageHandler(() => Releases);
            services.AddHttpClient(AzureConnecting.Client).ConfigurePrimaryHttpMessageHandler(() => Azure);
            if (Provider is { } provider)
                services.Configure<OpenIdConnectOptions>(OpenIdConnectDefaults.AuthenticationScheme, options => options.BackchannelHttpHandler = provider);
            else if (Website)
                services.AddAuthentication(options => options.DefaultScheme = options.DefaultAuthenticateScheme = options.DefaultChallengeScheme = HeaderSignIn.Scheme)
                    .AddScheme<AuthenticationSchemeOptions, HeaderSignIn>(HeaderSignIn.Scheme, null);
            Change?.Invoke(services);
        });
    }

    internal async Task SaveAsync(params object[] rows)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        db.AddRange(rows);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>A browser in which this person is signed in, ready to send changes.</summary>
    internal async Task<HttpClient> SignInAsync(string subject)
    {
        var client = CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add(HeaderSignIn.Scheme, subject);
        var session = await client.GetFromJsonAsync<JsonElement>("/api/session", TestContext.Current.CancellationToken);
        client.DefaultRequestHeaders.Add("X-CSRF", session.GetProperty("csrfToken").GetString());
        return client;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_folder, recursive: true);
    }

    private sealed class HeaderSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        internal new const string Scheme = "X-Test-Subject";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Request.Headers[Scheme].ToString() is not { Length: > 0 } subject) return Task.FromResult(AuthenticateResult.NoResult());
            var person = new ClaimsPrincipal(new ClaimsIdentity([new("sub", subject), new(PortalFeature.IssuerClaim, Issuer)], Scheme));
            return Task.FromResult(AuthenticateResult.Success(new(person, Scheme)));
        }
    }
}
