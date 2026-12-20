namespace Nuplane.Portal.Persistence;

// Only the portal supplies the approved release and its digest-pinned images.
public sealed record DeploymentCommand(string Action, string Reference, string? Approval = null);
public sealed record LocalApplicationRequest(DeploymentCommand Command, Guid BuildId, string Preset, string Revision,
    int ProjectRevision, LocalApplicationImage[] Images);
public sealed record LocalApplicationImage(string Id, string Reference, string Platform);
