using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

// One operator-owned Linux machine per workspace. The portal stores the last acknowledged
// state and at most one reviewed change. It never needs a Docker socket or SSH credential.
internal sealed class WebServers(IConfiguration config, IWebHostEnvironment environment, TimeProvider time)
{
    internal sealed record Register(string Name, string Domain);
    internal sealed record Pair(string Domain, string Credential, string Platform, string Prefix, int Port);
    internal sealed record Heartbeat(Guid Revision, string? Failure, string[] Healthy, bool Gateway);
    internal sealed record Edit(Guid Revision, string Action, string Label, DefinitionReference? Version = null);
    internal sealed record Release(Guid Id, DefinitionReference Version, string Name, WorkloadSpec Service);
    internal sealed record Site(string Label, Release Current, Release? Previous, bool Connected);
    internal sealed record Change(Guid Id, Guid Revision, string Action, string Label, Site? Before, Site? After, long Expires);
    private sealed record Machine(Guid Id, string Name, string Domain, string Hash, DateTimeOffset Expires,
        Guid Revision, Site[] Sites, string? Prefix = null, string? Platform = null, int Port = 443,
        DateTimeOffset? Seen = null, Change? Pending = null, string? Error = null, string[]? Healthy = null, bool Gateway = false);
    static readonly Lock Gate = new();
    readonly string? directory = config["WebServers:Directory"];
    readonly bool lab = environment.IsDevelopment() && config.GetValue<bool>("WebServers:LocalTest");
    internal bool Enabled => directory is { Length: > 0 } && Path.IsPathFullyQualified(directory);
    DateTimeOffset Now => time.GetUtcNow();
    bool Online(Machine m) => m.Seen > Now.AddSeconds(-30);
    static bool Label(string? s) => s is {Length: > 0 and <= 63} &&
        Regex.IsMatch(s, @"\A[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\z");
    static bool Key(string? s) => s is {Length:64} && s.All(char.IsAsciiHexDigit);
    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    static bool Auth(HttpContext http, Machine m)
    {
        var header = http.Request.Headers.Authorization.ToString();
        return header.Length == 71 && header.StartsWith("Bearer ", StringComparison.Ordinal) &&
            CryptographicOperations.FixedTimeEquals(Convert.FromHexString(m.Hash), Convert.FromHexString(Hash(header[7..])));
    }

    // One portal process for the pilot. Atomic replacement also makes interrupted writes recoverable.
    string FileFor(Guid org) => Path.Combine(directory!, $"{org:N}.json");
    Machine? Load(Guid org) => !File.Exists(FileFor(org)) ? null :
        PortalJson.Decode<Machine>(File.ReadAllText(FileFor(org)));
    void Save(Guid org, Machine m)
    {
        Directory.CreateDirectory(directory!);
        var path = FileFor(org);
        using (var stream = new FileStream(path + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(PortalJson.Encode(m)));
            stream.Flush(true);
        }
        File.Move(path + ".tmp", path, true);
    }

    // Only a preference for the caller, so an unreadable record must not fail its request.
    internal string? Platform(Guid org)
    {
        if (!Enabled) return null;
        try { lock (Gate) return Load(org)?.Platform; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    static IResult Conflict(string error) => Results.Conflict(new {error});

    internal IResult Status(Guid org)
    {
        lock (Gate)
        {
            var m = Load(org);
            return Results.Ok(new {lab, server = m is null ? null : new
            {
                m.Id, m.Name, m.Domain, m.Revision, m.Expires, m.Prefix, m.Platform, m.Port, m.Seen,
                online = Online(m), m.Gateway, m.Error, pending = m.Pending?.Action, m.Healthy,
                sites = m.Sites.Select(s => new { s.Label, s.Connected, current = Summary(s.Current), previous = Summary(s.Previous) })
            }});
        }
    }
    static object? Summary(Release? r) => r is null ? null : new
        {r.Name, r.Version, r.Service.Image, r.Service.Port, r.Service.Path, r.Service.Readiness,
            inputs = r.Service.Settings.Select(s => new {s.Name, s.Secret})};

    internal IResult Begin(Guid org, Register input)
    {
        if (input.Name is not {Length:>0 and <=64} || input.Name.Trim() != input.Name || input.Name.Any(char.IsControl) ||
            input.Domain is not {Length:>2 and <=189} || !input.Domain.Contains('.') ||
            !input.Domain.Split('.').All(Label) || !input.Domain.Split('.')[^1].All(char.IsAsciiLetter) ||
            lab != input.Domain.EndsWith(".test",StringComparison.Ordinal) ||
            input.Domain.Split('.')[^1] is "localhost" or "local" or "internal" or "invalid" or "example")
            return Conflict(lab ? "Enter a name and a local zone ending in .test." : "Enter a name and a DNS zone you control, such as apps.example.org.");
        lock (Gate)
        {
            if (Load(org) is { } existing && (existing.Seen is not null || existing.Expires > Now))
                return Conflict("A server is already registered or waiting for setup.");
            var code = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            var id = Guid.NewGuid();
            Save(org, new(id, input.Name, input.Domain, Hash(code), Now.AddMinutes(10), id, []));
            return Results.Ok(new { code });
        }
    }

    internal IResult Forget(Guid org, Guid revision)
    {
        lock (Gate)
        {
            if (Load(org) is not { } m || m.Revision != revision || m.Pending != null || m.Sites.Length != 0)
                return Conflict("Check the server and remove its websites first.");
            File.Delete(FileFor(org));
            return Results.Ok(new { removed = true });
        }
    }

    internal IResult Enroll(Guid org, HttpContext http, Pair input)
    {
        lock (Gate)
        {
            if (!Enabled || Load(org) is not {Seen:null} m || m.Expires <= Now || !Auth(http,m) ||
                input.Domain != m.Domain || !Key(input.Credential) || Hash(input.Credential) == m.Hash ||
                input.Platform is not ("linux/amd64" or "linux/arm64") || input.Port != (lab ? 8443 : 443) ||
                input.Prefix is not {Length: > 2 and <= 255} ||
                !Regex.IsMatch(input.Prefix, @"\A[a-z0-9][a-z0-9.-]+(:[0-9]{1,5})?(/[a-z0-9][a-z0-9._-]*)+\z"))
                return Results.Unauthorized();
            var revision = Guid.NewGuid();
            Save(org,m with {Hash=Hash(input.Credential), Platform=input.Platform, Prefix=input.Prefix,
                Revision=revision, Port=input.Port, Seen=Now});
            return Results.Ok(new { revision });
        }
    }

    internal IResult Sync(Guid org, HttpContext http, Heartbeat input)
    {
        lock (Gate)
        {
            if (!Enabled || Load(org) is not {Seen:not null} m || !Auth(http,m)) return Results.Unauthorized();
            if (input.Healthy is not {Length:<=32} || !input.Healthy.All(Label)) return Results.BadRequest();
            // The agent durably acknowledges the change ID even on failure. Retrying a lost response is safe.
            if (m.Pending is { } change && change.Id == input.Revision)
            {
                var sites = m.Sites;
                if (input.Failure is null)
                {
                    sites = sites.Where(s => s.Label != change.Label).ToArray();
                    if (change.After is not null) sites = [..sites, change.After];
                }
                m = m with { Revision=change.Id, Pending=null, Sites=sites, Error=input.Failure switch
                {
                    null => null,
                    "storage" => "This image declares a volume. Choose a stateless image for this server.",
                    "image" => "Image unavailable. Check the registry, architecture and pull access on the server.",
                    "secrets" => "Supply the required secret file on the server, then review again.",
                    "health" => "The release failed its HTTP check. Choose a path that returns a 2xx response and check the application logs.",
                    "expired" => "The change expired before delivery. Review it again.",
                    _ => "The server could not apply the change. Inspect Docker and Caddy on the host."
                }};
            }
            if (m.Revision != input.Revision) return Conflict("Server and portal state differ. Reconcile this server.");
            m = m with {Seen=Now, Healthy=input.Healthy, Gateway=input.Gateway};
            Save(org,m);
            return Results.Ok(new { command = m.Pending });
        }
    }

    /// <summary>What the program on that server would leave out without a word.</summary>
    internal static string? Unsupported(WorkloadSpec service) =>
        service.Command is not null ? $"{service.Name} has its own start command. A web server of your own only starts what the image says."
        : service.Settings.Any(setting => setting.Password is not null) ? $"{service.Name} uses a password that Packboat makes. A web server of your own can’t get one. Ask for it as an ordinary secret."
        : null;

    internal IResult Review(Guid org, Edit request, SavedDefinition? version, IDataProtector protector, string? ticket)
    {
        lock (Gate)
        {
            if (Load(org) is not {Prefix:not null} m || request.Revision != m.Revision || m.Pending != null ||
                !Online(m) || !m.Gateway) return Conflict("The server changed or is unavailable. Refresh and review again.");
            if (!Label(request.Label)) return Conflict("Use one subdomain with lowercase letters, digits and internal hyphens.");
            var site = m.Sites.SingleOrDefault(x => x.Label == request.Label);
            Site? after;
            if (request.Action is "deploy" or "update")
            {
                if ((site is null) != (request.Action == "deploy") || site is null && m.Sites.Length >= 32)
                    return Conflict("Choose a free hostname on this server (up to 32 websites).");
                if (version is null || version.Definition is not {Services:[var service], Resources:[], Connections:[]} app ||
                    service.Path is null || service.Port is null || service.Mount != null || service.Restart != "always" ||
                    app.Validate() != null)
                    return Conflict("Save one HTTP service with restart set to Unless stopped, without storage, resources or connections.");
                if (Unsupported(service) is { } problem) return Conflict(problem);
                if (ApplicationSettings.Empty.Resolve(app).Missing is { Length: > 0 } missing)
                    return Conflict($"A web server uses the defaults of a version. Give {string.Join(", ", missing)} a default and save a new version.");
                var repository = service.Image.Registry + "/" + service.Image.Repository;
                if (repository != m.Prefix && !repository.StartsWith(m.Prefix + "/", StringComparison.Ordinal))
                    return Conflict("This repository is outside the operator's approved image source.");
                if (site != null && (!site.Connected || site.Current.Version.Id != version.Reference.Id ||
                    site.Current.Version == version.Reference)) return Conflict("Select a different saved version of this application.");
                var release = new Release(Guid.NewGuid(), version.Reference, app.Name, service);
                after = new(request.Label,release,site?.Current,true);
            }
            else
            {
                if (site is null || request.Version != null) return Conflict("Review an existing website.");
                switch (request.Action)
                {
                    case "rollback" when site is { Connected:true, Previous:not null }:
                        after = site with {Current=site.Previous, Previous=site.Current}; break;
                    case "disconnect" when site.Connected: after=site with { Connected=false }; break;
                    case "connect" when !site.Connected: after=site with { Connected=true }; break;
                    case "remove" when !site.Connected: after=null; break;
                    default: return Conflict("The website changed. Disconnect a website before removing it.");
                }
            }
            var guard = protector.ToTimeLimitedDataProtector();
            if (ticket is null)
                return Results.Ok(new {ticket=guard.Protect(PortalJson.Encode(request),TimeSpan.FromMinutes(10)),
                    host=request.Label+"."+m.Domain, m.Port, m.Name, current=Summary(site?.Current), destination=Summary(after?.Current),
                    previous=Summary(site?.Previous)});
            var command = new Change(Guid.NewGuid(),m.Revision,request.Action,request.Label,site,after,Now.AddMinutes(5).ToUnixTimeSeconds());
            Save(org,m with {Pending=command,Error=null});
            return Results.Ok(new { queued=command.Id });
        }
    }
}
