using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class OciRuntimeEndpoints
{
    internal static WebServers ServerHost(HttpContext http) =>
        http.Features.Get<PortalHostServices>()!.Provider.GetRequiredService<WebServers>();

    // Agent credentials are separate from browser sessions and local runner credentials.
    internal static void MapWebServerAgent(this WebApplication app)
    {
        if (!app.Services.GetRequiredService<WebServers>().Enabled) return;
        var agent = app.MapGroup("/server-agent/{org:guid}").WithMetadata(new RequestSizeLimitAttribute(8192));
        agent.MapPost("/pair", (Guid org, HttpContext http, WebServers.Pair input, WebServers host) =>
            host.Enroll(org,http,input));
        agent.MapPost("/sync", (Guid org, HttpContext http, WebServers.Heartbeat input, WebServers host) =>
            host.Sync(org,http,input));
    }

    private static void MapWebServers(RouteGroupBuilder runtime)
    {
        var group = runtime.MapGroup("/server").RequirePermission(Permission.InfrastructureRead).AddEndpointFilter((context, next) =>
            ServerHost(context.HttpContext).Enabled ? next(context) : ValueTask.FromResult<object?>(Results.NotFound()));
        var changes = group.MapGroup("").RequirePermission(Permission.InfrastructureManage);
        group.MapGet("/", (Guid org, HttpContext http) => ServerHost(http).Status(org));
        group.MapGet("/installer", () => Results.File(typeof(WebServers).Assembly.GetManifestResourceStream("packboat-server.py")!,
            "application/octet-stream", "packboat-server.py"));
        changes.MapPost("/register", (Guid org, HttpContext http, WebServers.Register input) => ServerHost(http).Begin(org,input));
        changes.MapPost("/{revision:guid}/forget", (Guid org, Guid revision, HttpContext http) => ServerHost(http).Forget(org,revision));
        changes.MapPost("/review", (Guid org, HttpContext http, WebServers.Edit edit, LocalBerthClient runner, PortalDb db, IDataProtectionProvider protection,
            IConfiguration config, CancellationToken ct) => ReviewServerAsync(org,http,runner,edit,null,db,protection,config,ct));
        changes.MapPost("/apply", (Guid org, HttpContext http, ApplyApplication input, LocalBerthClient runner, PortalDb db, IDataProtectionProvider protection,
            IConfiguration config, CancellationToken ct) => ReviewServerAsync(org,http,runner,null,input,db,protection,config,ct));
    }

    static async Task<IResult> ReviewServerAsync(Guid org, HttpContext http, LocalBerthClient runner, WebServers.Edit? edit, ApplyApplication? apply,
        PortalDb db, IDataProtectionProvider protection, IConfiguration config, CancellationToken ct)
    {
        static IResult Invalid(string error) => Results.BadRequest(new {error});
        var guard = Tickets(org,http,protection).CreateProtector("linux-server.v1");
        if (apply != null)
        {
            if (apply.Ticket is not {Length:>0 and <8192}) return Invalid("Review this change first.");
            try { edit = PortalJson.Decode<WebServers.Edit>(guard.ToTimeLimitedDataProtector().Unprotect(apply.Ticket)); }
            catch (System.Security.Cryptography.CryptographicException) { return Invalid("The review expired. Review this change again."); }
        }
        if (edit is null) return Invalid("Review this change first.");
        var host = ServerHost(http);
        SavedDefinition? saved = null;
        if (edit.Version is { } v)
        {
            saved = await LoadDefinition(org,v.Id,v.Version,db,ct);
            if (saved is null) return Results.NotFound();
            var grants = await GrantedSourcesAsync(org,runner.Enabled,db,config,ct);
            if (saved.Definition.Services.Any(w => !grants.Any(g => g.Registry == w.Image.Registry && g.Contains(w.Image.Repository))))
                return Results.Conflict(new {error="The workspace no longer has access to this image."});
        }
        return host.Review(org,edit,saved,guard,apply?.Ticket);
    }
}
