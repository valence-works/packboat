using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Nuplane.Portal.Persistence;

// Supplied by the namespace operator. A grant names an existing allocation, never a secret value.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KubernetesGrant(Guid Id, DefinitionReference Definition, string Consumer, ImageIdentity Image,
    string Requirement, string Kind, DatabaseIntent Binding, Guid Allocation, string Access, string Host, Guid ServiceUid, string ServiceVersion)
{
    public bool Valid() => Id != Guid.Empty && Allocation != Guid.Empty && ServiceUid != Guid.Empty &&
        Definition is { Version: > 0 } && Definition.Id != Guid.Empty && Image is not null &&
        ContainerSettings.ValidService(Consumer) && ContainerSettings.ValidService(Requirement) &&
        DatabaseProviders.Find(Kind) is not null && Binding is { Into: null } && new ResourceBinding(Binding.Scope, Binding.Prefix).ValidInput() &&
        (Binding.ConnectionString is null || Kind == DatabaseProviders.Postgres.Id && ContainerSettings.ValidKey(Binding.ConnectionString)) &&
        Access is "read" or "readWrite" && Host is { Length: > 0 and <= 63 } &&
        Regex.IsMatch(Host, @"\A[a-z](?:[a-z0-9-]*[a-z0-9])?\z") && ServiceVersion is { Length: > 0 and <= 128 };

    public bool Matches(SavedDefinition saved) => Valid() && Definition == saved.Reference &&
        saved.Definition.Resources.Contains(new ResourceSpec(Requirement, Kind)) &&
        saved.Definition.Services.Any(s => s.Name == Consumer && s.Image == Image) &&
        saved.Definition.Connections.Where(e => e.Provider == Requirement).ToArray() is [var link] &&
        link.Consumer == Consumer && link.Binding == Binding;
}
