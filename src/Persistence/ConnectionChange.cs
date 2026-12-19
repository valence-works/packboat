namespace Nuplane.Portal.Persistence;

// Only this display contract crosses the local runner boundary.
public sealed record ConsumerChange(string Consumer, string Current, string Proposed);
public sealed record ConnectionChange(string State, string? ImageDigest = null, ConsumerChange[]? Consumers = null,
    string? Review = null);
public sealed record ConnectionCommand(TemplatePlacement Placement, string Action, string? Review);
