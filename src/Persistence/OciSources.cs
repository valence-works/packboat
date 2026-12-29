using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Nuplane.Portal.Persistence;

public sealed record OciSource(string Id, string Name, string Registry, string Namespace, Guid? RegistryId = null)
{
    public bool Contains(string repository) => WorkspaceAddresses.IsRepository(repository) &&
        (Namespace.Length == 0 || repository == Namespace || repository.StartsWith(Namespace + "/", StringComparison.Ordinal));

    /// <summary>Whether an image comes from here.</summary>
    public bool Supplies(string registry, string repository) => Registry == registry && Contains(repository);
}

public static partial class OciSources
{
    // Anybody can read public images here without an account. A grant with the same key replaces one of these for everybody, as it always did
    // for Docker Hub, so the others have keys that no operator uses for something else.
    private static readonly OciSource[] Public =
    [
        new("docker-hub", "Docker Hub", "docker.io", ""),
        new("public-quay", "Quay (quay.io)", "quay.io", ""),
        new("public-github", "GitHub (ghcr.io)", "ghcr.io", ""),
        new("public-microsoft", "Microsoft (mcr.microsoft.com)", "mcr.microsoft.com", "")
    ];

    public static IEnumerable<OciSource> For(Guid organization, string? localRegistry, IConfiguration config)
    {
        // The local Docker pilot can pull anonymously. An operator can disable
        // these sources and use only explicit organization/namespace grants.
        var grants = config.GetSection("Oci:Sources").GetChildren().ToArray();
        if (Open(localRegistry, config))
            foreach (var source in Public.Where(source => !grants.Any(section => section.Key == source.Id || Limits(section, source, organization))))
                yield return source;
        if (Local(localRegistry))
        {
            yield return new("local", "Local development registry", localRegistry!, $"packboat/external/{organization:N}");
            // Services published here run without a separate grant. Publishing refuses the namespace of another organization.
            yield return new("built", "Built in Packboat", localRegistry!, $"{InstallationNamespace.Of(config)}/{organization:N}");
        }
        foreach (var section in grants)
        {
            var registry = section["Registry"];
            var prefix = section["Namespace"];
            if (!Guid.TryParse(section["OrganizationId"], out var owner) || owner != organization ||
                section.Key == "local" || section.Key == "built" && Local(localRegistry) || DeploymentTemplates.IsReserved(section.Key) || !KeyPattern().IsMatch(section.Key) || registry is null ||
                !(registry == localRegistry && Local(registry) || IsRegistryHost(registry)) ||
                prefix is null || prefix.Length != 0 && !WorkspaceAddresses.IsRepository(prefix)) continue;
            Guid? resource = null;
            if (section["RegistryId"] is { } id)
            {
                if (!Guid.TryParse(id, out var value) || value == Guid.Empty || !WorkspaceAddresses.IsRegistry(registry)) continue;
                resource = value;
            }
            yield return new(section.Key, section["Name"] ?? registry, registry, prefix, resource);
        }
    }

    /// <summary>Whether everybody can use public images here.</summary>
    // The setting is older than three of the four registries, so it has the name of the first one.
    private static bool Open(string? localRegistry, IConfiguration config) =>
        config.GetValue<bool?>("Oci:PublicDockerHub") ?? (Local(localRegistry) && !config.GetSection("Oci:Sources").GetChildren().Any());

    /// <summary>Whether an organization can run any program, because it can use a whole registry where everybody can publish. Only Microsoft publishes to its own.</summary>
    internal static bool RunsAnything(Guid organization, string? localRegistry, IConfiguration config) =>
        For(organization, localRegistry, config).Any(source => source.Namespace.Length == 0 && source.Registry is ("docker.io" or "quay.io" or "ghcr.io"));

    // An operator who already named one of the later registries for this organization decides which part of it is open, also when
    // there is a mistake in the rest. Docker Hub stays complete, because databases come from there.
    private static bool Limits(IConfigurationSection grant, OciSource source, Guid organization) => source.Id != "docker-hub" &&
        source.Registry.Equals(grant["Registry"], StringComparison.OrdinalIgnoreCase) &&
        (!Guid.TryParse(grant["OrganizationId"], out var owner) || owner == organization);

    /// <summary>Whether a repository lies in a namespace that <see cref="For"/> gives to a different organization.</summary>
    public static bool BelongsToAnother(Guid organization, string repository) =>
        LocalNamespace().Match(repository) is { Success: true } match && match.Groups[1].Value != organization.ToString("N");

    internal static bool IsRegistryHost(string host) => PublicHost().IsMatch(host);
    public static bool Local(string? value) => value is not null && Uri.TryCreate("http://" + value, UriKind.Absolute, out var host) &&
        host.IsLoopback && host.Authority == value && host.UserInfo.Length == 0;
    public static bool IsTag(string value) => TagPattern().IsMatch(value);
    public static bool Reference(string? value) => value is not null && (IsTag(value) || ContainerRegistryReleases.IsDigest(value));
    [GeneratedRegex(@"\A(?:nuplane|packboat|packboat/external)/([0-9a-f]{32})(?:/|\z)")] private static partial Regex LocalNamespace();
    [GeneratedRegex(@"\A[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}\z")] private static partial Regex TagPattern();
    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,62}\z")] private static partial Regex KeyPattern();
    [GeneratedRegex(@"\A(?:[a-z0-9]+(?:-[a-z0-9]+)*\.)+[a-z][a-z0-9-]*\z")] private static partial Regex PublicHost();
}

public sealed record OciArtifact(string SourceId, string Registry, string Repository, string Reference, string SourceDigest,
    string Digest, string Platform, string Verification)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Ticket { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public TemplateBinding? Template { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ContainerSettings? Container { get; init; }
    public string Image => Registry + "/" + Repository;
    public bool Matches(OciSource source) => Ticket is null && Template is null && SourceId == source.Id && Registry == source.Registry && Repository is not null &&
        source.Contains(Repository) && OciSources.Reference(Reference) && ContainerRegistryReleases.IsDigest(SourceDigest) &&
        ContainerRegistryReleases.IsDigest(Digest) && Verification == "Unknown" && Platform is "linux/amd64" or "linux/arm64";
}
