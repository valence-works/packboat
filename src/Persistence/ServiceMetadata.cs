using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nuplane.Portal.Persistence;

// A read model, never a deployment command. Keep logical inputs separate from their delivery mechanism.
public sealed record InputRequirement(string Connection, string Protocol, string Role, string[] Features,
    string Consumer, string Slot, string Source);
public sealed record ProvidedInterface(string Protocol, string[] Roles, string[] Features, int Port);
public sealed record ServiceMetadata(string Origin, string Name, string ImageDigest, InputRequirement[] Requirements,
    ProvidedInterface[] Offers, DeclaredSetting[] Settings, string? ManifestDigest = null,
    string? PlanDigest = null, MappingIdentity? Mapping = null, string? Target = null, string? Platform = null,
    string? DescriptorDigest = null);
public sealed record MappingIdentity(string Id, string Revision, string Sha256);

public sealed record DeclaredSetting(string Name, string Title, string Type, string? Description = null,
    bool Required = false, bool Secret = false, string? Default = null)
{
    // Defaults document what the image does if the variable is omitted. Never inject them.
    public bool Valid() => ContainerSettings.ValidKey(Name) && Title is { Length: > 0 and <= 100 } &&
        Title.Trim() == Title && !Title.Any(char.IsControl) &&
        (Description is null || Description.Length <= 320 && !Description.Any(char.IsControl)) &&
        Type is "string" or "boolean" or "integer" && (!Secret || Type == "string" && Default is null) &&
        (Default is null || !Required && Accepts(Default));

    public bool Accepts(string value) => value.Length <= 2048 && !value.Any(char.IsControl) && Type switch
    {
        "string" => !Required || !string.IsNullOrWhiteSpace(value),
        "boolean" => value is "true" or "false",
        "integer" => int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _),
        _ => false
    };
}

public static class ApplicationRequirements
{
    private sealed record Manifest(string Schema, string Application, Target[] Targets, Connection[] Connections,
        Requirement[] Requirements, string? PlanDigest, MappingIdentity? Mapping);
    private sealed record Target(string Id, string Platform, string ImageDigest);
    private sealed record Connection(string Id, string Type, string Provider, string[] Roles);
    private sealed record Requirement(string Target, string Consumer, string? Slot, string Category, string Type,
        string Provider, string Role, string Connection, string? Source, string Stage);
    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, MaxDepth = 12
    };

    public static ServiceMetadata Import(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > 16384) throw new InvalidDataException("Choose a requirements file up to 16 KiB.");
        return Parse(bytes, "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)), false);
    }

    // Early registry releases carried a reduced document. The registry has already verified the raw layer digest.
    public static ServiceMetadata FromRegistry(JsonElement manifest, string verifiedDigest) =>
        Parse(System.Text.Encoding.UTF8.GetBytes(manifest.GetRawText()), verifiedDigest, true);

    private static bool Id(string? id) => id is { Length: > 0 and <= 160 } && id.All(c =>
        char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '-' or '_' or ':');

    private static ServiceMetadata Parse(ReadOnlySpan<byte> bytes, string digest, bool registry)
    {
        Manifest? m;
        try { m = JsonSerializer.Deserialize<Manifest>(bytes, Strict); }
        catch (JsonException) { throw new InvalidDataException("Check the JSON. Duplicate or unsupported fields cannot be imported."); }
        if (m?.Schema != "acs/application-requirements/pilot-1" || !Id(m.Application))
            throw new InvalidDataException("Use an ACS pilot-1 application requirements file.");
        if (m.Targets is not [ { } target ] || !Id(target.Id) || !Id(target.Platform) ||
            !ContainerRegistryReleases.IsDigest(target.ImageDigest))
            throw new InvalidDataException("Choose one target with a platform and an immutable image digest.");
        var legacy = registry && m.Mapping is null && m.PlanDigest is null;
        if (!legacy && (m.Mapping is not { } map || !Id(map.Id) || !Id(map.Revision) ||
            !ContainerRegistryReleases.IsDigest("sha256:" + map.Sha256) || !ContainerRegistryReleases.IsDigest(m.PlanDigest)))
            throw new InvalidDataException("The plan digest and mapping identity are required.");
        if (m.Connections is not { Length: > 0 and <= 16 } ||
            m.Connections.Any(c => c is not { Type:"relational", Provider:"postgresql", Roles:["read-write"] } || !Id(c.Id)) ||
            m.Connections.DistinctBy(c => c.Id).Count() != m.Connections.Length)
            throw new InvalidDataException("This importer supports distinct read-write PostgreSQL connections.");
        if (m.Requirements is not { Length: > 0 and <= 64 } ||
            m.Requirements.Any(r => r is not { Category:"persistence", Type:"relational", Provider:"postgresql",
                Stage:"deployment", Role:"read-write" } || r.Target != target.Id || !Id(r.Consumer) ||
                !(legacy && r.Slot is null && r.Source is null || Id(r.Slot) && r.Source is "default" or "explicit") ||
                !m.Connections.Any(c => c.Id == r.Connection)) ||
            m.Requirements.DistinctBy(r => (r.Consumer, r.Slot)).Count() != m.Requirements.Length ||
            m.Requirements.Where(r => r.Source == "default").Select(r => r.Connection).Distinct().Count() > 1 ||
            m.Connections.Any(c => !m.Requirements.Any(r => r.Connection == c.Id)))
            throw new InvalidDataException("Check the persistence consumers, their slots and their connection references. Only deployment-time PostgreSQL access is supported.");
        return new("ACS", m.Application, target.ImageDigest,
            m.Requirements.Select(r => new InputRequirement(r.Connection, r.Provider, r.Role, [],
                r.Consumer, r.Slot ?? "persistence", r.Source ?? "unspecified")).ToArray(),
            [], [], digest, m.PlanDigest, m.Mapping, target.Id, target.Platform);
    }
}
