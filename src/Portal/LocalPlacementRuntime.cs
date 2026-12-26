using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static class LocalPlacementRuntime
{
    public static async Task<IResult> SerializeAsync(PortalDb db, Guid org, HttpContext http, Func<Task<IResult>> apply, CancellationToken ct,
        string permission = Permission.InfrastructureManage)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Lock the organization while admitting a scoped launch or changing its associations.
        // Keep access revisions unchanged because the transaction changes deployment state only.
        await db.Organizations.Where(row => row.Id == org)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.AccessRevision, row => row.AccessRevision), ct);
        var member = await OnboardingEndpoints.MembershipsFor(db, http.User).AsNoTracking()
            .SingleOrDefaultAsync(row => row.OrganizationId == org, ct);
        if (member is null) return Results.NotFound();
        if (!Rights.Of(member).Contains(permission)) return Access.Forbidden();
        var result = await apply();
        if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 }) await tx.CommitAsync(ct);
        return result;
    }

    public static Task<bool> IsLinkedElsewhereAsync(PortalDb db, Guid org, Guid placement, Guid launch, CancellationToken ct) =>
        db.ServicePlacements.AnyAsync(row => row.OrganizationId == org && row.Id != placement && !row.Detached && row.LocalLaunchId == launch, ct);

    public static async Task<bool> HasLaunchAsync(LocalBerthClient client, Guid org, Guid placement, CancellationToken ct)
    {
        var records = await client.ReadAsync<BerthLaunchRecord[]>(org, TemplatePlacement.SlotFor(placement), "launches", ct)
            ?? throw new HttpRequestException("The placement launch journal is unavailable.");
        return records.Any(record => record.Run.Launch.Source?.Template?.Placement?.Id == placement);
    }
}
