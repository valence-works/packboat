using System.Security.Cryptography;
using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

// Operator-owned local descriptions. No commands, credentials or registry permissions come from this file.
internal sealed record ComposerCatalog(string Revision, ComposerCatalog.Image[] Images)
{
    internal sealed record Need(string Name, string Protocol, string Role, string[] Features,
        string Host, string? Port = null, string? Prefix = null, string? Shared = null);
    internal sealed record Offer(string Protocol, string[] Roles, string[] Features, int Port);
    internal sealed record Image(string Name, string Service, string Registry, string Repository, string Digest,
        Need? Need = null, Offer? Offer = null, int? HttpPort = null, string? Resource = null)
    {
        public bool Valid() => !string.IsNullOrWhiteSpace(Name) && ContainerSettings.ValidService(Service) &&
            !string.IsNullOrWhiteSpace(Registry) && !string.IsNullOrEmpty(Repository) && WorkspaceAddresses.IsRepository(Repository) &&
            ContainerRegistryReleases.IsDigest(Digest) && HttpPort is null or >= 1 and <= 65535 &&
            (Need, Offer) switch
            {
                ({ } n, null) => Resource is null && !string.IsNullOrWhiteSpace(n.Name) &&
                    !string.IsNullOrWhiteSpace(n.Protocol) && !string.IsNullOrWhiteSpace(n.Role) && n.Features is not null && !n.Features.Any(string.IsNullOrWhiteSpace) &&
                    ContainerSettings.ValidKey(n.Host) && (n.Prefix is null
                        ? n.Port != n.Host && ContainerSettings.ValidKey(n.Port)
                        : n.Port is null && n.Host == n.Prefix + "HOST" && new ResourceBinding("app", n.Prefix).ValidInput()),
                (null, { } o) => o.Port is >= 1 and <= 65535 && !string.IsNullOrWhiteSpace(o.Protocol) &&
                    o.Roles is { Length: > 0 } && o.Features is not null &&
                    !o.Roles.Concat(o.Features).Any(string.IsNullOrWhiteSpace) && (Resource is null ||
                        DatabaseProviders.Find(Resource) is { } db && Registry == "docker.io" && Repository == db.Repository &&
                        Digest == db.Digest && o.Port == db.Port),
                _ => false
            };
    }

    public static ComposerCatalog Read(IConfiguration config, Guid org)
    {
        if (config["Composer:Directory"] is not { Length: > 0 } folder) return new("", []);
        try
        {
            var bytes = File.ReadAllBytes(Path.Combine(folder, $"{org:N}.json"));
            var images = JsonSerializer.Deserialize<Image[]>(bytes, JsonSerializerOptions.Web);
            if (images is null || images.Any(x => x is null || !x.Valid()) ||
                images.DistinctBy(x => (x.Registry, x.Repository, x.Digest)).Count() != images.Length ||
                images.DistinctBy(x => x.Service).Count() != images.Length) throw new JsonException();
            return new(Convert.ToHexString(SHA256.HashData(bytes)), images);
        }
        catch (FileNotFoundException) { return new("", []); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { throw new InvalidDataException("Check the local composer descriptions for this workspace."); }
    }

    public object[] Discover(OciSource[] sources)
    {
        var visible = Images.Select(image => new { image, source = sources.FirstOrDefault(s =>
            s.Registry == image.Registry && s.Contains(image.Repository) && (image.Resource is null || s.Id == "docker-hub")) })
            .Where(x => x.source is not null).ToArray();
        return visible.Select(x => (object)new
        {
            x.image, SourceId = x.source!.Id,
            Choices = x.image.Need is { } need ? visible.Where(p => p.image.Offer is not null)
                .Select(p => new { p.image.Service, Reason = Mismatch(need, p.image) }).ToArray() : null
        }).ToArray();
    }

    private static string? Mismatch(Need need, Image provider)
    {
        if (provider.Offer is not { } offer) return "No verified provider description.";
        if (offer.Protocol != need.Protocol) return $"Offers {offer.Protocol}. Requires {need.Protocol}.";
        if ((need.Prefix is null) != (provider.Resource is null)) return "Different connection inputs.";
        if (!offer.Roles.Contains(need.Role)) return $"Does not support {need.Role}.";
        var missing = need.Features.Except(offer.Features).ToArray();
        return missing.Length == 0 ? null : "Missing " + string.Join(", ", missing) + ".";
    }

    // Repeat the comparison against resolved launches for both saved versions and direct review.
    public string? Check(ContainerApplication app)
    {
        Image? Describe(ApplicationMember member) => Images.FirstOrDefault(i =>
            member.Launch.Source is { } s && i.Registry == s.Registry && i.Repository == s.Repository &&
            i.Digest == s.SourceDigest && i.Resource == member.ResourceKind);
        var shared = new Dictionary<string, string>();
        foreach (var member in app.Members)
        {
            if (Describe(member)?.Need is not { } need) continue;
            var edges = (app.Connections ?? []).Where(e => e.Consumer == member.Service).ToArray();
            var host = edges.FirstOrDefault(e => e.Variable == need.Host && e.Format == "host");
            var message = $"{member.Service} needs {need.Name}. ";
            if (host is null || Describe(app.Members.Single(m => m.Service == host.Provider)) is not { } provider)
                return message + "Choose a described provider.";
            if (Mismatch(need, provider) is { } reason) return message + reason;
            if (host.Binding?.Prefix != need.Prefix || host.Binding?.GrantId is not null && need.Role == "read-write" ||
                host.Port is not null && host.Port != provider.Offer!.Port ||
                need.Port is not null && !edges.Any(e => e.Provider == host.Provider && e.Variable == need.Port &&
                    e.Format == "port" && e.Port == provider.Offer!.Port && e.Binding is null))
                return message + "Check the connection inputs and access.";
            if (need.Shared is { } key)
            {
                if (shared.TryGetValue(key, out var other) && other != host.Provider)
                    return message + $"Use {other} for the shared connection.";
                shared[key] = host.Provider;
            }
        }
        return null;
    }
}
