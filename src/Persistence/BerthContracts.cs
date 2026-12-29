using System.Text.Json.Serialization;

namespace Nuplane.Portal.Persistence;

public sealed record BerthLaunch(Guid Id, Guid? PublicationId, int? ContainerPort, string? AppPath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] OciArtifact? Source = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null)
{
    public bool IsValid() => Id != Guid.Empty &&
        (Source?.Container is null || Source.Template is null && Source.Container.IsValid()) && (Source is null
        ? PublicationId is { } publication && publication != Guid.Empty && Name is null
        : PublicationId is null && Name is { Length: > 0 and <= 100 } && Name.Trim() == Name && !Name.Any(char.IsControl)) &&
        (Source is not null && ContainerPort is null && AppPath is null || ContainerPort is >= 1 and <= 65535 &&
        (Source?.Container is not null && AppPath is null ||
        AppPath is { Length: > 0 and <= 300 } && AppPath.StartsWith('/') && !AppPath.StartsWith("//", StringComparison.Ordinal) &&
        !AppPath.Contains('\\') && !AppPath.Any(char.IsControl)));
}

public sealed record BerthRequest(BerthLaunch Launch, string Image, string? PullToken = null, ContainerVariable[]? Variables = null);
/// <param name="Commands">Whether the runner allows a <see cref="StartCommand"/>.</param>
public sealed record BerthPlatform(string Platform, OciSource[] Sources, bool Commands);
public sealed record BerthRun(BerthLaunch Launch, string Image, string Status, int? HostPort = null, int? ExitCode = null, string? Error = null, string? ContainerId = null, string? Health = null, string? FinishedAt = null, string? ContainerName = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Readiness = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AuxiliarySqliteReceipt? AuxiliarySqlite = null);
public sealed record AuxiliarySqliteReceipt(ProjectionAuxiliarySqlite Preparation, string Path, int Uid, int Gid, DateTimeOffset VerifiedAt);
public sealed record BerthState(bool Enabled, bool CanManage, BerthRun? Run, bool CanLaunchHere = false);
public sealed record BerthLaunchRecord(bool IsLatest, BerthRun Run);
public sealed record BerthLog(string Text);
