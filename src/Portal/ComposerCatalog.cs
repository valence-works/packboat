using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

// The operator file is immutable through the portal. Owners can describe ordinary
// images in a separate workspace file. Neither file grants registry or database access.
internal sealed record ComposerCatalog(string Revision, ComposerCatalog.Image[] Images, int OperatorCount)
{
    internal sealed record Need(string Name, string Protocol, string Role, string[] Features,
        string Host, string? Port = null, string? Prefix = null, string? Shared = null)
    {
        public IEnumerable<string> Keys() => Prefix is null ? [Host, Port!] :
            [Prefix + "HOST", Prefix + "USER", Prefix + "PASSWORD", Prefix + "DATABASE"];
    }
    // Operator profiles are data only. They expand to ordinary settings and edges before save.
    internal sealed record LaunchProfile(string Name, Dictionary<string, string> Values, string[]? Include = null);
    internal sealed record Listing(string Version, string Summary, LaunchProfile[] Profiles,
        Dictionary<string, string>? PasswordInputs = null);

    internal sealed record Image(string Name, string Service, string Registry, string Repository, string Digest,
        Need[] Needs, ProvidedInterface[] Offers, int? HttpPort = null, string? Resource = null, DeclaredSetting[]? Settings = null, Listing? Gallery = null)
    {
        static bool Text(string? text) => text is { Length: > 0 and <= 100 } && text == text.Trim() && !text.Any(char.IsControl);
        static bool List(string[]? items) => items is { Length: <= 16 } && items.All(Text) && items.Distinct().Count() == items.Length;
        public string Fingerprint() => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(this, Format)));

        public ServiceMetadata Describe(bool workspace) => new(workspace ? "Workspace descriptor" : "Operator descriptor",
            Name, Digest, Needs.Select(n => new InputRequirement(n.Shared ?? n.Name, n.Protocol, n.Role,
                n.Features, Service, n.Name, n.Shared is null ? "declared" : "shared")).ToArray(), Offers, Settings ?? [], DescriptorDigest: Fingerprint());

        public string? Error()
        {
            if (!Text(Name) || !ContainerSettings.ValidService(Service) || !Text(Registry) ||
                string.IsNullOrEmpty(Repository) || !WorkspaceAddresses.IsRepository(Repository) ||
                !ContainerRegistryReleases.IsDigest(Digest) || HttpPort is < 1 or > 65535)
                return "Check the name, service identifier, pinned image and optional HTTP port.";
            if (Needs is not { Length: <= 12 } || Offers is not { Length: <= 12 } || Needs.Length + Offers.Length + (Settings?.Length ?? 0) == 0)
                return "Describe at least one setting, requirement or offer. Use up to 12 requirements and 12 offers.";
            var keys = new HashSet<string>();
            foreach (var n in Needs)
            {
                if (n is null || !Text(n.Name) || !Text(n.Protocol) || !Text(n.Role) || !List(n.Features) ||
                    n.Shared is not null && !Text(n.Shared) || n.Prefix is not null &&
                    (n.Port is not null || n.Shared is not null || n.Host != n.Prefix + "HOST" ||
                     !new ResourceBinding("app", n.Prefix).ValidInput()))
                    return "Check the requirement, protocol, role, features and input mapping.";
                if (n.Keys().Any(k => !ContainerSettings.ValidKey(k) || !keys.Add(k)) || keys.Count > 24)
                    return "Use distinct environment names across requirements, up to 24 inputs.";
            }
            if (Settings is { } settings && (settings.Length > 24 || settings.Any(s =>
                s is null || !s.Valid() || !keys.Add(s.Name)) || keys.Count > 24 || Resource is not null))
                return "Check setting types, distinct variable names and image defaults. Required and secret settings cannot have defaults.";
            if (Offers.Any(o => o is null || !Text(o.Protocol) || o.Port is < 1 or > 65535 ||
                !List(o.Roles) || o.Roles.Length == 0 || !List(o.Features)) || Offers.DistinctBy(o => o.Port).Count() != Offers.Length)
                return "Give each offer a protocol, roles and a distinct port from 1 to 65535.";
            if (Gallery is { } listing)
            {
                var fields = Settings ?? [];
                if (!Text(listing.Version) || !Text(listing.Summary) ||
                    listing.Profiles is not { Length: > 0 and <= 12 } profiles ||
                    profiles.Any(p => p is null || !Text(p.Name) || p.Values is null ||
                        p.Values.Any(v => v.Value is null || !fields.Any(f => !f.Secret && f.Name == v.Key && f.Accepts(v.Value))) ||
                        fields.Any(f => f.Required && !f.Secret && !p.Values.ContainsKey(f.Name)) ||
                        p.Include is { } names && (names.Length > 31 || names.Any(n => !ContainerSettings.ValidService(n) || n == Service) ||
                            names.Distinct().Count() != names.Length)) ||
                    profiles.DistinctBy(p => p.Name).Count() != profiles.Length ||
                    listing.PasswordInputs is { } inputs && (inputs.Values.Distinct().Count() != inputs.Count ||
                        inputs.Any(v => !fields.Any(f => f.Secret && f.Required && f.Name == v.Value) ||
                            !Needs.Any(n => n.Port != null && n.Host == v.Key) && !Offers.Any(o => o.Port.ToString() == v.Key))))
                    return "Check the gallery version, launch profiles and declared inputs.";
            }
            if (Needs.Count(n => n.Prefix is not null) > 1)
                return "A service supports one managed database along with its other connections.";
            if (Resource is not null && (DatabaseProviders.Find(Resource) is not { } db || Registry != "docker.io" ||
                Repository != db.Repository || Digest != db.Digest || Offers.Length != 1 || Offers[0].Port != db.Port || Needs.Length > 0))
                return "A managed provider must match its approved database image.";
            return null;
        }
    }

    // Accept the original single-interface pilot operator files.
    private sealed record Seed(string Name, string Service, string Registry, string Repository, string Digest,
        Need? Need = null, ProvidedInterface? Offer = null, int? HttpPort = null, string? Resource = null,
        Need[]? Needs = null, ProvidedInterface[]? Offers = null, DeclaredSetting[]? Settings = null, Listing? Gallery = null)
    {
        public Image Normalize() => new(Name, Service, Registry, Repository, Digest,
            Need is null ? Needs ?? [] : [Need, .. Needs ?? []],
            Offer is null ? Offers ?? [] : [Offer, .. Offers ?? []], HttpPort, Resource, Settings, Gallery);
    }

    internal static readonly JsonSerializerOptions Format = new(JsonSerializerDefaults.Web)
        { AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static string LocalFile(string folder, Guid org) => Path.Combine(folder, $"{org:N}.descriptors.json");
    private static byte[] ReadFile(string path)
    {
        try { return File.ReadAllBytes(path); }
        catch (FileNotFoundException) { return "[]"u8.ToArray(); }
        catch (DirectoryNotFoundException) { return "[]"u8.ToArray(); }
    }

    public static ComposerCatalog Read(IConfiguration config, Guid org)
    {
        if (config["Composer:Directory"] is not { Length: > 0 } folder) return new("", [], 0);
        try
        {
            var seeds = ReadFile(Path.Combine(folder, $"{org:N}.json"));
            var local = ReadFile(LocalFile(folder, org));
            var supplied = JsonSerializer.Deserialize<Seed[]>(seeds, Format) ?? throw new JsonException();
            var own = JsonSerializer.Deserialize<Image[]>(local, Format) ?? throw new JsonException();
            if (supplied.Any(s => s is null) || own.Any(i => i is null || i.Resource is not null || i.Gallery is not null)) throw new JsonException();
            var images = supplied.Select(s => s.Normalize()).Concat(own).ToArray();
            var operatorServices = images.Take(supplied.Length).Select(i => i.Service).ToHashSet();
            if (images.Any(x => x.Error() is not null) ||
                images.Any(x => x.Gallery?.Profiles.Any(p => p.Include?.Any(n => !operatorServices.Contains(n)) == true) == true) ||
                images.DistinctBy(x => (x.Registry, x.Repository, x.Digest)).Count() != images.Length ||
                images.DistinctBy(x => x.Service).Count() != images.Length) throw new JsonException();
            var revision = Convert.ToHexString(SHA256.HashData([.. seeds, 0, .. local]));
            return new(revision, images, supplied.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        { throw new InvalidDataException("Check the local composer descriptions for this workspace."); }
    }

    public object[] Discover(OciSource[] sources)
    {
        var visible = Images.Select((image, index) => new { image, index, source = sources.FirstOrDefault(s =>
            s.Registry == image.Registry && s.Contains(image.Repository) && (image.Resource is null || s.Id == "docker-hub")) })
            .Where(x => x.source is not null).ToArray();
        return visible.Select(x => (object)new
        {
            x.image, Metadata = x.image.Describe(x.index >= OperatorCount), SourceId = x.source!.Id, Workspace = x.index >= OperatorCount,
            Choices = from need in x.image.Needs from p in visible from offer in p.image.Offers
                      select new { need.Host, p.image.Service, offer.Port, Reason = Mismatch(need, p.image, offer) }
        }).ToArray();
    }

    private static string? Mismatch(Need need, Image provider, ProvidedInterface offer)
    {
        if (offer.Protocol != need.Protocol) return $"Offers {offer.Protocol}. Requires {need.Protocol}.";
        if ((need.Prefix is null) != (provider.Resource is null)) return "Different connection inputs.";
        if (!offer.Roles.Contains(need.Role)) return $"Does not support {need.Role}.";
        var missing = need.Features.Except(offer.Features).ToArray();
        return missing.Length == 0 ? null : "Missing " + string.Join(", ", missing) + ".";
    }

    // A namespace grant replaces the managed connection, never the application's protocol contract.
    // The operator owns the database. Only the logical provider kind and scoped access are portable.
    private string? DatabaseMismatch(Need need, KubernetesGrant grant)
    {
        if (need.Prefix != grant.Binding.Prefix) return "Check the database input prefix.";
        if (need.Role == "read-write" && grant.Access != "readWrite") return "Read and write access required.";
        var provider = Images.FirstOrDefault(i => i.Resource == grant.Kind);
        return provider is null ? "Choose a described database provider." : Mismatch(need, provider, provider.Offers.Single());
    }

    public bool Allows(KubernetesGrant grant)
    {
        var consumer = Images.FirstOrDefault(i => i.Resource is null && i.Registry == grant.Image.Registry &&
            i.Repository == grant.Image.Repository && i.Digest == grant.Image.Digest);
        var database = consumer?.Needs.SingleOrDefault(n => n.Prefix is not null);
        return database is null || DatabaseMismatch(database, grant) is null;
    }

    public Image? Find(ImageIdentity pin) => Images.FirstOrDefault(i =>
        i.Registry == pin.Registry && i.Repository == pin.Repository && i.Digest == pin.Digest);

    public ContainerApplication Stamp(ContainerApplication app) => app with
    {
        Members = app.Members.Select(member =>
        {
            if (!member.Create || member.Launch.Source is not { } source ||
                Find(new(source.Registry, source.Repository, source.SourceDigest)) is not { } image) return member;
            var metadata = image.Describe(Array.IndexOf(Images, image) >= OperatorCount);
            return member with { Descriptor = new(metadata.Origin, metadata.Name, metadata.DescriptorDigest!) };
        }).ToArray()
    };

    public string? CheckSettings(ImageIdentity pin, SettingSpec[] supplied)
    {
        var image = Find(pin);
        foreach (var setting in image?.Settings ?? [])
        {
            var input = supplied.FirstOrDefault(v => v.Name == setting.Name);
            if (input is null)
            {
                if (setting.Required) return $"Provide {setting.Title} ({setting.Name}).";
                continue;
            }
            if (setting.Secret != input.Secret) return $"Check the secret designation for {setting.Name}.";
            if (!input.Secret && input.Value is not null && CheckValue(pin, input.Name, input.Value) is { } problem) return problem;
        }
        return null;
    }

    public string? CheckValue(ImageIdentity pin, string name, string value) =>
        Find(pin)?.Settings?.FirstOrDefault(s => s.Name == name) is { Secret: not true } setting && !setting.Accepts(value)
            ? $"Enter a valid {setting.Type} for {setting.Title} ({setting.Name})." : null;

    // Recheck resolved launches, including versions saved before a description was added.
    public string? Check(ContainerApplication app, IEnumerable<BerthRequest> starts)
    {
        foreach (var start in starts)
        {
            var source = start.Launch.Source!;
            var values = (start.Variables ?? []).Select(v => new SettingSpec(v.Name, v.Secret, v.Value)).ToArray();
            if (CheckSettings(new(source.Registry, source.Repository, source.SourceDigest), values) is { } problem)
                return $"{start.Launch.Name} · {problem}";
        }
        Image? Describe(ApplicationMember member) => Images.FirstOrDefault(i =>
            member.Launch.Source is { } s && i.Registry == s.Registry && i.Repository == s.Repository &&
            i.Digest == s.SourceDigest && i.Resource == member.ResourceKind);
        var shared = new Dictionary<string, (string Provider, int Port)>();
        foreach (var member in app.Members)
        foreach (var need in Describe(member)?.Needs ?? [])
        {
            var edges = (app.Connections ?? []).Where(e => e.Consumer == member.Service).ToArray();
            var host = edges.FirstOrDefault(e => e.Variable == need.Host && e.Format == "host");
            var message = $"{member.Service} needs {need.Name}. ";
            if (need.Prefix is not null && member.DatabaseGrant is { } grant)
            {
                if (DatabaseMismatch(need, grant) is { } problem) return message + problem;
                continue;
            }
            if (host is null || Describe(app.Members.Single(m => m.Service == host.Provider)) is not { } provider)
                return message + "Choose a described provider.";
            if (provider.Offers.Length == 0) return message + "No verified provider description.";
            var port = need.Port is null ? host.Port : edges.FirstOrDefault(e => e.Provider == host.Provider &&
                e.Variable == need.Port && e.Format == "port" && e.Binding is null)?.Port;
            if (provider.Offers.FirstOrDefault(o => o.Port == port) is not { } offer ||
                host.Port is not null && host.Port != port || host.Binding?.Prefix != need.Prefix || host.Binding?.Into is not null ||
                host.Binding?.GrantId is not null && need.Role == "read-write")
                return message + "Check the connection inputs and access.";
            if (Mismatch(need, provider, offer) is { } reason) return message + reason;
            if (need.Shared is { } key)
            {
                if (shared.TryGetValue(key, out var other) && other != (host.Provider, offer.Port))
                    return message + $"Use {other.Provider} on port {other.Port} for the shared connection.";
                shared[key] = (host.Provider, offer.Port);
            }
        }
        return null;
    }

    // One portal process owns this local directory. Replace atomically and reject stale edits.
    private static readonly object WriteLock = new();
    public static ComposerCatalog Save(IConfiguration config, Guid org, string revision, Image image, bool replace)
    {
        lock (WriteLock)
        {
            var current = Read(config, org);
            if (current.Revision != revision) throw new InvalidDataException("The catalog changed. Reopen it before saving.");
            var folder = config["Composer:Directory"]!;
            var index = Array.FindIndex(current.Images, i => (i.Registry,i.Repository,i.Digest) == (image.Registry,image.Repository,image.Digest));
            if (index >= 0 && index < current.OperatorCount) throw new InvalidDataException("The operator manages this image.");
            if ((index >= 0) != replace) throw new InvalidDataException("Open the current descriptor to review changes before replacing it.");
            if (current.Images.Any(i => i.Service == image.Service && (index < 0 || i != current.Images[index])))
                throw new InvalidDataException("Choose a different service identifier. This one is already in the catalog.");
            var local = current.Images.Skip(current.OperatorCount).ToList();
            if (index >= 0) local[index - current.OperatorCount] = image;
            else if (local.Count < 64) local.Add(image);
            else throw new InvalidDataException("This local workspace already has 64 image descriptions.");
            var path = LocalFile(folder, org);
            var temp = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                Directory.CreateDirectory(folder);
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(local, Format));
                File.Move(temp, path, true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { throw new InvalidDataException("The local descriptor could not be saved. Check the workspace directory."); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return Read(config, org);
        }
    }
}
