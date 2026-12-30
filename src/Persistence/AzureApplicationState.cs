using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

/// <summary>What the operations of one application in one environment add up to.</summary>
/// <param name="Current">What should run now.</param>
/// <param name="Known">The release of the last attempt, also when that failed.</param>
public sealed record AzureApplicationState(AzureRelease? Current, AzureRelease? Previous, string? Address, AzureRelease? Known, CloudOperation? Last)
{
    public static AzureApplicationState From(IEnumerable<CloudOperation> operations)
    {
        var rows = operations.OrderBy(row => row.RequestedUtc).ToArray();
        if (rows.LastOrDefault() is not { } last) return new(null, null, null, null, null);
        var latest = PortalJson.Decode<AzureApplicationInput>(last.Input);
        var known = latest.Release ?? latest.Current;
        if (Array.FindLast(rows, row => row.Status == CloudOperationStatus.Succeeded) is not { } done) return new(null, null, null, known, last);
        var input = PortalJson.Decode<AzureApplicationInput>(done.Input);
        return new(input.Release, input.Release is null ? null : input.Current, Progress(done)?.Address, known, last) { BroughtBy = input.Release is null ? null : done.Id,
            Took = input.Release is null ? null : done.CompletedUtc - done.RequestedUtc };
    }
    /// <summary>The operation that brought <see cref="Current"/>.</summary>
    public Guid? BroughtBy { get; init; }
    /// <summary>Where a person opens the application: its first page at the public address.</summary>
    public string? FirstPage => Address is null ? null : Address.TrimEnd('/') + (Current?.Services.FirstOrDefault(service => service.Public)?.Path ?? "/");
    /// <summary>How long that operation took, so somebody who waits for the next one knows what to expect.</summary>
    public TimeSpan? Took { get; init; }
    public static AzureApplicationProgress? Progress(CloudOperation row) => row.Result is null ? null : PortalJson.Decode<AzureApplicationProgress>(row.Result);
    public Guid[]? Failed => Last is { Status: CloudOperationStatus.Failed } failed ? PortalJson.Decode<AzureApplicationInput>(failed.Input).FailedWithThis() : null;
    public bool Busy => Last?.ActiveTarget is not null;

    /// <summary>The operations that say what an application does now: its last one, and its last success.</summary>
    /// <param name="organization">Without one, those of every workspace.</param>
    public static IQueryable<CloudOperation> Telling(PortalDb db, Guid? organization = null)
    {
        var all = db.CloudOperations.Where(row => row.Kind == CloudOperationKind.Application);
        if (organization is { } org) all = all.Where(row => row.OrganizationId == org);
        // An index starts with the organization, so naming it keeps this fast.
        return all.AsNoTracking().OrderByDescending(row => row.RequestedUtc).Where(row =>
            !all.Any(later => later.OrganizationId == row.OrganizationId && later.Target == row.Target && later.RequestedUtc > row.RequestedUtc) || row.Status == CloudOperationStatus.Succeeded &&
            !all.Any(later => later.OrganizationId == row.OrganizationId && later.Target == row.Target && later.Status == CloudOperationStatus.Succeeded && later.RequestedUtc > row.RequestedUtc));
    }
}
