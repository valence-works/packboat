using System.Text.Json.Serialization;

namespace Nuplane.Portal.Persistence;

// Only this display contract crosses the local runner boundary.
public sealed record ConsumerChange(string Consumer, string Current, string Proposed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Logical = null);
public sealed record ImportSelection(Guid Build, Guid Database);
public sealed record StudioBuild(Guid Id, DateTimeOffset CreatedAt);
public sealed record DatabaseOption(Guid Id, string Name);
public sealed record ImportOptions(string RecipeUrl, StudioBuild[] Builds, DatabaseOption[] Databases, bool Offline);
public sealed record ConnectionChange(string State, string? ImageDigest = null, ConsumerChange[]? Consumers = null,
    string? Review = null, ImportOptions? Options = null, Guid? Build = null, bool? Ready = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ServiceMetadata? Metadata = null);
public sealed record ConnectionCommand(TemplatePlacement Placement, string Action, string? Review, string? Manifest = null, ImportSelection? Selection = null);
