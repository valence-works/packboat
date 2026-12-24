using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalBerths
{
    // One writer per runner. Hostnames are unique across workspaces. An empty claim retains
    // the last generation so an old "connect" review cannot be replayed after disconnect.
    private sealed record Claim(Guid Organization, Guid Generation, LocalWebsite? Site);
    private readonly SemaphoreSlim websites = new(1, 1);
    private string SitesDir => Path.Combine(paths.Root, "local-websites");
    private int? WebsitePort => configuration.GetValue<int?>("Runner:WebHosting:Port") is >= 1024 and <= 65535 and int port &&
        configuration["Runner:WebHosting:Key"] is { Length: >= 32 } ? port : null;
    private static bool ValidLabel(string? label) => label is { Length: >0 and <= 63 } &&
        Regex.IsMatch(label, @"\A[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\z");
    private string ClaimFile(string label) => Path.Combine(SitesDir, label + ".json");
    private static Claim ReadClaim(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
        return PortalJson.Decode<Claim>(reader.ReadToEnd());
    }

    private LocalWebsite[] Sites(Guid org) => !Directory.Exists(SitesDir) ? [] :
        Directory.EnumerateFiles(SitesDir, "*.json").Select(ReadClaim)
            .Where(c => c.Organization == org && c.Site is not null).Select(c => c.Site!).OrderBy(s => s.Label).ToArray();

    private bool HoldsWebsite(Guid org, Guid application) => environmentId is null &&
        Sites(org).Any(s => s.Current.Application == application || s.Previous?.Application == application);

    internal static void MapWebsites(WebApplication app, RouteGroupBuilder berths)
    {
        berths.MapGet("/websites", (Guid org, Guid project, LocalBerths runtime) => project == Guid.Empty
            ? Results.Ok(new WebsiteDirectory(runtime.WebsitePort, runtime.Sites(org))) : Results.NotFound());
        berths.MapPost("/websites", async (Guid org, Guid project, LocalBerths runtime, WebsiteCommand command, CancellationToken ct) =>
            project == Guid.Empty ? Results.Ok(await runtime.ChangeWebsiteAsync(org, command, ct)) : Results.NotFound());

        // Caddy sends a separate authorization request before forwarding each website request.
        // This endpoint has no access to the runner control token and only ever returns a validated local port.
        if (app.Services.GetRequiredService<LocalBerths>().WebsitePort is null) return;
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(app.Configuration["Runner:WebHosting:Key"]!));
        app.MapGet("/local-website/resolve", async (HttpContext http, LocalBerths runtime, CancellationToken ct) =>
        {
            var supplied = http.Request.Headers["X-Packboat-Resolve"].ToString();
            if (!CryptographicOperations.FixedTimeEquals(key, SHA256.HashData(Encoding.UTF8.GetBytes(supplied))))
                return Results.NotFound();
            const string zone = ".packboat.localhost";
            var host = http.Request.Host.Host.ToLowerInvariant();
            if (!host.EndsWith(zone, StringComparison.Ordinal) || !ValidLabel(host[..^zone.Length])) return Results.NotFound();
            try
            {
                var file = runtime.ClaimFile(host[..^zone.Length]);
                if (!File.Exists(file) || ReadClaim(file) is not { Site: { } site } claim) return Results.NotFound();
                var target = await runtime.WebTargetAsync(claim.Organization, site.Current.Application, site.Current.Service, false, ct);
                if (target is null || target.Value.Destination.Launch != site.Current.Launch ||
                    target.Value.Destination.Digest != site.Current.Digest || ReadClaim(file).Generation != claim.Generation)
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                http.Response.Headers["X-Packboat-Port"] = target.Value.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Results.NoContent();
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
            {
                // Never send developer diagnostics from the runner to a website visitor.
                app.Logger.LogWarning("Cannot resolve a local website ({Error})", error.GetType().Name);
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        });
    }

    private async Task<(WebsiteDestination Destination, int Port)?> WebTargetAsync(Guid org, Guid id, string service, bool probe, CancellationToken ct)
    {
        var path = ReceiptFile(org, id);
        if (!File.Exists(path) || Receipt(path) is not { Phase: "Active", Application: { ResourceOnly: false } app }) return null;
        var member = app.Members.FirstOrDefault(m => m.Service == service && m.Owned && m.ResourceKind is null);
        if (member?.Launch is not { AppPath: { } open, ContainerPort: not null, Source: { } source }) return null;
        var run = await ReadAsync(org, Guid.Empty, ct, serviceName: member.Service);
        if (run is not { Status: "Running", HostPort: int port } || run.Launch.Id != member.Launch.Id) return null;
        if (probe && await ObserveHttpAsync(member with { ReadinessPath = member.ReadinessPath ?? open }, port, ct) != "Passed") return null;
        return (new(id, app.Revision, member.Launch.Id, app.Name, member.Service, source.Digest, open), port);
    }

    private async Task<WebsiteResult> ChangeWebsiteAsync(Guid org, WebsiteCommand command, CancellationToken ct)
    {
        var edit = command.Edit;
        if (WebsitePort is not int port) return new(Error: "Local HTTPS is disabled on this runner.");
        if (edit is null || !ValidLabel(edit.Label)) return new(Error: "Enter a single subdomain using lowercase letters, digits and internal hyphens.");
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (applicationJobs.ContainsKey(org) || SettingsPending(org)) return new(Error: "Wait for the current deployment operation to finish.");
            var file = ClaimFile(edit.Label);
            var claim = File.Exists(file) ? ReadClaim(file) : null;
            var site = claim?.Site;
            if (edit.Action == "connect" && site is not null) return new(Error: "This subdomain is taken. Choose another.");
            if (site is not null && claim!.Organization != org || edit.Revision != site?.Revision ||
                (edit.Action == "connect") != (site is null) || edit.Action is not ("connect" or "switch" or "rollback" or "disconnect" or "retire"))
                return new(Error: "The website changed. Refresh and review again.");

            WebsiteDestination? next = null;
            if (edit.Action is "connect" or "switch" or "rollback")
            {
                var target = await WebTargetAsync(org, edit.Application, edit.Service, true, ct);
                if (target is null) return new(Error: "Choose an owned, running HTTP service that passes its readiness check.");
                next = target.Value.Destination;
                if (edit.Action == "rollback" && site?.Previous != next)
                    return new(Error: "The previous deployment changed. Choose a healthy replacement instead.");
                if (Sites(org).Any(s => s.Current.Application == next.Application ||
                    s.Previous?.Application == next.Application && s.Label != edit.Label))
                    return new(Error: "This deployment already belongs to a website. Choose another deployment.");
            }
            if (edit.Action == "retire")
            {
                if (site?.Previous is null) return new(Error: "No previous deployment is available.");
                next = site.Current;
            }
            var plan = new WebsitePlan(edit, port, claim?.Generation ?? Guid.Empty, site, next);
            if (command.Approval is null) return new(plan);
            if (command.Approval != plan) return new(Error: "The reviewed destination changed. Review the website again.");
            await websites.WaitAsync(ct);
            try
            {
                if ((File.Exists(file) ? ReadClaim(file) : null) != claim)
                    return new(Error: "The subdomain changed during review. Refresh and review again.");
                var revision = Guid.NewGuid();
                var updated = next is null ? null : new LocalWebsite(edit.Label, revision, next,
                    edit.Action == "retire" ? null : site?.Current);
                Directory.CreateDirectory(SitesDir);
                File.WriteAllText(file + ".tmp", PortalJson.Encode(new Claim(org, revision, updated)));
                File.Move(file + ".tmp", file, true);
                return new(plan, Directory: new(port, Sites(org)));
            }
            finally { websites.Release(); }
        }
        finally { gate.Release(); }
    }
}
