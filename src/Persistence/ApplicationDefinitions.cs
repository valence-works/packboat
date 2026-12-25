using System.Text.Json.Serialization;

namespace Nuplane.Portal.Persistence;

// The primary key also arbitrates concurrent appends to the same parent version.
public sealed class ApplicationVersion
{
    public Guid OrganizationId { get; init; }
    public Guid DefinitionId { get; init; }
    public int Version { get; init; }
    public required string Name { get; init; }
    public required string Document { get; init; }
    // Where the canvas shows each service. Moving a block never changes the version itself.
    public string? Layout { get; set; }
    public DateTime CreatedUtc { get; init; }
}

public sealed record DefinitionReference(Guid Id, int Version);
public sealed record SavedDefinition(DefinitionReference Reference, ApplicationDefinition Definition,
    Dictionary<string, CanvasPosition>? Layout = null);

public sealed record CanvasPosition(int X, int Y)
{
    public bool IsValid() => X is >= 0 and <= 20000 && Y is >= 0 and <= 20000;
}

// A version with the values of one destination filled in. SettingsVersion is null when only defaults apply.
public sealed record DeployableDefinition(SavedDefinition Saved, ResolvedSetting[] Values, int? SettingsVersion);

// Pin the source manifest (possibly multi-platform). Each target resolves its platform at review.
public sealed record ImageIdentity(string Registry, string Repository, string Digest);
// An ordinary setting without a value has no default. Each environment must supply one.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SettingSpec(string Name, bool Secret, string? Value = null)
{
    public static bool Accepts(string? value) => value is { Length: <= 2048 } && !value.Any(char.IsControl);
}
/// <param name="Tag">The tag that pointed at <paramref name="Image"/> when somebody chose it. Only the digest decides what runs.</param>
public sealed record WorkloadSpec(string Name, ImageIdentity Image, SettingSpec[] Settings, int? Port = null,
    string? Path = null, string? Readiness = null, string? Mount = null, string? User = null, string Restart = "never", string? Tag = null);
public sealed record ResourceSpec(string Name, string Kind);
/// <param name="ConnectionString">A setting that gets the complete .NET connection string, for a program that can't put one together itself.</param>
public sealed record DatabaseIntent(string Prefix, string Scope, string? ConnectionString = null);
public sealed record LinkSpec(string Consumer, string Provider, string Variable, string Format, int? Port, DatabaseIntent? Binding = null);
public sealed record ApplicationDefinition(string Name, WorkloadSpec[] Services, ResourceSpec[] Resources, LinkSpec[] Connections)
{
    public string? Validate()
    {
        if (Name is not { Length: > 0 and <= 80 } || Name != Name.Trim() || Name.Any(char.IsControl))
            return "Enter an application name of up to 80 characters.";
        if (Services is not { Length: > 0 and <= ContainerApplication.MaxMembers } || Resources is null ||
            Services.Length + Resources.Length > ContainerApplication.MaxMembers || Connections is not { Length: <= 256 })
            return "Use 1–32 services and resources and at most 256 connections.";

        var names = new HashSet<string>();
        var keys = new Dictionary<string, HashSet<string>>();
        foreach (var service in Services)
        {
            if (service is null || !ContainerSettings.ValidService(service.Name) || !names.Add(service.Name))
                return "Use unique service names with lowercase letters, digits and hyphens.";
            if (service.Image is not { Registry.Length: > 0 and <= 255, Repository: not null, Digest: not null } image ||
                !(OciSources.IsRegistryHost(image.Registry) || OciSources.Local(image.Registry)) ||
                !WorkspaceAddresses.IsRepository(image.Repository) || !ContainerRegistryReleases.IsDigest(image.Digest))
                return "Inspect each image to pin its manifest before saving.";
            if (service.Tag is not null && !OciSources.IsTag(service.Tag)) return $"Check the image tag of {service.Name}.";
            if (service.Port is < 1 or > 65535 || service.Path is not null && (service.Port is null || !ValidPath(service.Path)) ||
                service.Readiness is { } check && (service.Path is null || !ValidPath(check) || check.Length > 240 || check.Contains('?') || check.Contains('#')) ||
                service.Mount is not null && !ContainerSettings.ValidMount(service.Mount) ||
                service.Restart is not ("never" or "on-failure" or "always") || !ContainerSettings.ValidUser(service.User))
                return $"Check the endpoint, readiness, mount and runtime settings for {service.Name}.";
            var variables = keys[service.Name] = [];
            if (service.Settings is not { Length: <= 24 } || service.Settings.Any(s => s is null ||
                !ContainerSettings.ValidKey(s.Name) || !variables.Add(s.Name) ||
                s.Value is not null && (s.Secret || !SettingSpec.Accepts(s.Value))))
                return $"Check the settings for {service.Name}. Save only the names of secrets.";
        }
        foreach (var resource in Resources)
            if (resource is null || !ContainerSettings.ValidService(resource.Name) || !names.Add(resource.Name) ||
                !ContainerSettings.ValidService(resource.Kind))
                return "Give each required resource a unique name and a kind.";

        var dependencies = Services.ToDictionary(s => s.Name, _ => new HashSet<string>());
        var bound = new HashSet<string>();
        foreach (var edge in Connections)
        {
            if (edge is null || !new ApplicationConnection(edge.Consumer, edge.Provider, edge.Variable, edge.Format, edge.Port).IsValid() ||
                !keys.TryGetValue(edge.Consumer, out var variables) || !names.Contains(edge.Provider))
                return "Connect a service to a different service or required resource.";
            dependencies[edge.Consumer].Add(edge.Provider);
            if (edge.Binding is { } binding)
            {
                if (keys.ContainsKey(edge.Provider) || !bound.Add(edge.Consumer) || edge.Format != "host" || edge.Port is not null ||
                    edge.Variable != binding.Prefix + "HOST" || !new ResourceBinding(binding.Scope, binding.Prefix).ValidInput() ||
                    new[] { "HOST", "DATABASE", "USER", "PASSWORD" }.Any(s => !variables.Add(binding.Prefix + s)))
                    return "Use one scoped database per service with an unused variable prefix.";
                if (binding.ConnectionString is { } whole)
                {
                    if (Resources.First(r => r.Name == edge.Provider).Kind != DatabaseProviders.Postgres.Id) return "Only PostgreSQL offers a complete connection string.";
                    if (!ContainerSettings.ValidKey(whole)) return "The setting for the connection string needs a name with only letters, digits and underscores, up to 128 characters.";
                    if (!variables.Add(whole)) return $"{edge.Consumer} already has a setting {whole}. Remove it, or use another one for the connection string.";
                }
            }
            else if (!keys.ContainsKey(edge.Provider) || !variables.Add(edge.Variable))
                return "Use a unique setting for each service connection. Database requirements need a scoped binding.";
            if (variables.Count > 24) return "Use at most 24 settings per service including connections.";
        }
        if (Resources.Any(r => !Connections.Any(e => e.Provider == r.Name)))
            return "Connect every required resource to a service.";
        while (dependencies.Count > 0)
        {
            var next = dependencies.FirstOrDefault(d => !d.Value.Any(dependencies.ContainsKey)).Key;
            if (next is null) return "The connections form a cycle.";
            dependencies.Remove(next);
        }
        return null;
    }

    private static bool ValidPath(string path) => path.Length is > 0 and <= 300 && path.StartsWith('/') &&
        !path.StartsWith("//", StringComparison.Ordinal) && !path.Contains('\\') && !path.Any(char.IsControl);
}
