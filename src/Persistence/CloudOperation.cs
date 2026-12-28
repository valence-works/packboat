namespace Nuplane.Portal.Persistence;

public enum CloudOperationKind { Registry, Deployment, Environment, Application }
public enum CloudOperationStatus { PreviewQueued, ReadyToApply, ApplyQueued, DeployQueued, Succeeded, Failed, Discarded }

public sealed class CloudOperation
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public Guid ConnectionId { get; init; }
    public required string ScopeHash { get; init; }
    public CloudOperationKind Kind { get; init; }
    public CloudOperationStatus Status { get; set; }
    public required string Target { get; init; }
    public string? ActiveTarget { get; set; }
    public required string Input { get; init; }
    public required string Actor { get; init; }
    /// <summary>Whether somebody already said yes to the plan. A plan only ever adds things, and the worker refuses any other.</summary>
    public bool Approved { get; init; }
    public DateTime RequestedUtc { get; init; }
    public DateTime? CompletedUtc { get; set; }
    public Guid? LeaseId { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public string? Plan { get; set; }
    public string? Result { get; set; }
    public string? Error { get; set; }
}

public sealed record RegistryProvisionInput(string Name, string RegistryName);
public sealed record CloudPreview(IReadOnlyDictionary<string, int> Changes, IReadOnlyList<CloudPreviewResource>? NewResources = null);
public sealed record CloudPreviewResource(string Kind, string Name);
public sealed record RegistryProvisionResult(string Host, string ResourceId);
public sealed record DeploymentInput(Guid ProjectId, Guid PublicationId, Guid RegistryId, string Image, string Digest, string? PreviousVersion = null, string? PreviousRevision = null);
public sealed record DeploymentResult(string Revision, string Image);
// Both are fixed at the first request, so a repeated attempt continues with the same Azure resources, also after a rename.
/// <param name="Postgres">Whether the environment gets a PostgreSQL server. It can also be added later.</param>
public sealed record EnvironmentProvisionInput(string Name, Guid EnvironmentId, bool Postgres = false);
