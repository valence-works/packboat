using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace Nuplane.Portal.Persistence;

public sealed record ProjectionDeclaration(string Kind, int SchemaVersion, ImmutableDictionary<string, string> OverlaySha256);
public sealed record ProjectionSelection(string Kind, Guid Id, int Revision);
public sealed record ProjectionSecretReference(Guid Id, string Revision);
public sealed record ProjectionConnection(Guid Id, int Revision, Guid ResourceId, int ResourceRevision, ProjectionSecretReference SecretReference);
public sealed record ProjectionAssignment(string Slot, ProjectionSelection Selection, ProjectionConnection Connection);

public sealed record EnvironmentProjection(string Kind, int SchemaVersion, string Layout, string IntentSha256, string OverlaySha256,
    ImmutableArray<ProjectionAssignment> Assignments)
{
    public bool Equals(EnvironmentProjection? other) => other is not null && Kind == other.Kind && SchemaVersion == other.SchemaVersion &&
        Layout == other.Layout && IntentSha256 == other.IntentSha256 && OverlaySha256 == other.OverlaySha256 &&
        (Assignments.IsDefault || other.Assignments.IsDefault ? Assignments.IsDefault == other.Assignments.IsDefault : Assignments.SequenceEqual(other.Assignments));

    public override int GetHashCode() => HashCode.Combine(Kind, SchemaVersion, Layout, IntentSha256, OverlaySha256);
}

public sealed record ProjectionAuxiliarySqlite(Guid Id, int Revision, string Sha256);

public sealed record ProjectionTarget(int Revision, string AuthoritySha256,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DisposableBootstrap = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProjectionAuxiliarySqlite? AuxiliarySqlite = null);
public sealed record ProjectionReviewRequest(string Layout, TemplatePlacement Placement);
public sealed record ProjectionReview(string State, EnvironmentProjection? Projection = null, ProjectionTarget? Target = null);

public static class WorkbenchProjection
{
    public const string Id = "elsa-workbench-postgresql";
    public const string Shared = "shared-primary";
    public const string Paired = "paired-diagnostics";
    public const string PrimarySlot = "primary-persistence";
    public const string DiagnosticsSlot = "diagnostics-persistence";
    public const string OverlayPath = "/app/shells.json";

    public static bool Supports(string? layout) => layout is Shared or Paired;

    public static string Sha256(ReadOnlySpan<byte> bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    public static byte[] Overlay(ProjectionDeclaration declaration, string layout)
    {
        if (!Supports(layout) || !declaration.OverlaySha256.TryGetValue(layout, out var expected))
            throw new InvalidDataException("Unsupported Workbench PostgreSQL layout.");
        using var stream = typeof(WorkbenchProjection).Assembly.GetManifestResourceStream("Templates.elsa-workbench-" + layout + ".shells.json")
            ?? throw new InvalidDataException("Missing pinned Workbench shell settings.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var bytes = buffer.ToArray();
        return Sha256(bytes) == expected ? bytes : throw new InvalidDataException("Pinned Workbench shell settings changed.");
    }

    public static bool Matches(DeploymentTemplate template, EnvironmentProjection? projection, ProjectionTarget? target) =>
        template.Definition.EnvironmentProjection is { } declaration && projection is not null && target is { Revision: > 0 } &&
        ContainerRegistryReleases.IsDigest(target.AuthoritySha256) &&
        (target.AuxiliarySqlite is null || !target.DisposableBootstrap && ValidAuxiliarySqlite(target.AuxiliarySqlite)) &&
        projection.Kind == Id && projection.SchemaVersion == 1 &&
        Supports(projection.Layout) && projection.IntentSha256 == template.ContractDigest &&
        declaration.OverlaySha256.GetValueOrDefault(projection.Layout) == projection.OverlaySha256 &&
        !projection.Assignments.IsDefault && projection.Assignments.Length == (projection.Layout == Shared ? 1 : 2) &&
        ValidAssignment(projection.Assignments[0], PrimarySlot) &&
        (projection.Layout == Shared || ValidAssignment(projection.Assignments[1], DiagnosticsSlot));

    public static bool ValidAuxiliarySqlite(ProjectionAuxiliarySqlite? seed) =>
        seed is { Revision: > 0 } && seed.Id != Guid.Empty && ContainerRegistryReleases.IsDigest(seed.Sha256);

    private static bool ValidAssignment(ProjectionAssignment? assignment, string slot) =>
        assignment is { Selection: { Revision: > 0 } selection, Connection: { Revision: > 0, ResourceRevision: > 0 } connection } &&
        assignment.Slot == slot && (selection.Kind == "explicit" || slot == PrimarySlot && selection.Kind == "environment-default") &&
        selection.Id != Guid.Empty && connection.Id != Guid.Empty && connection.ResourceId != Guid.Empty &&
        connection.SecretReference is { Id: var id, Revision: { Length: > 0 and <= 128 } revision } &&
        id != Guid.Empty && !revision.Any(char.IsControl);
}
