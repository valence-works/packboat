using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal sealed record DockerEnvironmentChoice(Guid Id, string Name, bool Assigned, bool Compatible);
internal sealed class SupportsEnvironment;

internal sealed partial class LocalDockerTarget
{
    // One target instance per HTTP request. A named destination is always resolved by workspace identity.
    private DockerPlacement? placement;
    internal bool FirstUse => placement?.FirstUse == true;
    internal string Prefix => placement is { } p ? $"environments/{p.Id:D}/{p.Engine}/" : "";

    public async Task<TargetInfo?> DiscoverAsync(Guid org, CancellationToken ct)
    {
        if (!runner.Enabled) return Info;
        var rows = (await db.ServiceEnvironments.AsNoTracking().Where(e => e.OrganizationId == org)
            .OrderBy(e => e.NameKey).Select(e => new { e.Id, e.Name, e.ExecutionTargetId }).ToArrayAsync(ct))
            .Where(e => !AzureEnvironment.IsTarget(e.ExecutionTargetId)).ToArray();
        if (rows.Length == 0) return Info;
        var engine = await runner.ReadAsync<ExecutionTarget>(org, Slot, "docker-target", ct);
        return Info with { Environments = rows.Select(e => new DockerEnvironmentChoice(e.Id, e.Name,
            e.ExecutionTargetId is not null, engine is not null && (e.ExecutionTargetId is null || e.ExecutionTargetId == engine.Id))).ToArray() };
    }

    internal async Task<IResult?> SelectEnvironmentAsync(Guid org, Guid id, HttpContext http, CancellationToken ct)
    {
        var row = await db.ServiceEnvironments.AsNoTracking().SingleOrDefaultAsync(e => e.OrganizationId == org && e.Id == id, ct);
        if (row is null) return Results.NotFound();
        if (row.ExecutionTargetId is null && http.Items[typeof(Membership)] is not Membership { Role:MembershipRole.Owner })
            return Results.Conflict(new { error = "A workspace owner must confirm this environment’s first Docker deployment." });
        var engine = await runner.ReadAsync<ExecutionTarget>(org, Slot, "docker-target", ct);
        if (engine is null || row.ExecutionTargetId is not null && row.ExecutionTargetId != engine.Id)
            return Results.Conflict(new { error = AzureEnvironment.IsTarget(row.ExecutionTargetId)
                ? "This environment runs in Azure. Choose another one for local Docker." : "This environment requires a different Docker engine." });
        placement = new(row.Id, row.Name, row.Revision, engine.Id, row.ExecutionTargetId is null);
        return null;
    }

    internal Task<IResult> AdmitAsync(Guid org, HttpContext http, Func<Task<IResult>> apply, CancellationToken ct, bool requireOwner = false)
    {
        if (placement is not { } reviewed) return apply();
        return LocalPlacementRuntime.SerializeAsync(db, org, http, async () =>
        {
            if (requireOwner && (http.Items[typeof(Membership)] is not Membership actor ||
                !await db.Memberships.AsNoTracking().AnyAsync(m => m.OrganizationId == org && m.Id == actor.Id &&
                    m.Role == MembershipRole.Owner && m.OwnerGeneration == actor.OwnerGeneration && m.Revision == actor.Revision, ct)))
                return Changed();
            var row = await db.ServiceEnvironments.SingleOrDefaultAsync(e => e.OrganizationId == org && e.Id == reviewed.Id, ct);
            if (row is null || row.Revision != reviewed.Revision || row.Name != reviewed.Name ||
                row.ExecutionTargetId != (reviewed.FirstUse ? null : reviewed.Engine)) return Changed();
            if (reviewed.FirstUse)
            {
                row.ExecutionTargetId = reviewed.Engine;
                row.Revision++;
                row.UpdatedUtc = DateTime.UtcNow;
                await db.SaveChangesAsync(ct);
            }
            return await apply();
        }, ct, ownerOnly:requireOwner || reviewed.FirstUse);
    }
}
