using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>What came before the present state of an application in Azure.</summary>
/// <param name="LiveUtc">Since when the current version runs.</param>
/// <param name="Deployed">Whether a deployment put it there, and not a rollback.</param>
/// <param name="Before">The version that ran until then, when the checks saw it and found nothing wrong with it.</param>
/// <param name="WatchedUtc">The oldest check that Packboat still knows about.</param>
/// <param name="Problems">Newest first.</param>
internal sealed record AzureApplicationPast(DateTime? LiveUtc, bool Deployed, EarlierRun? Before, DateTime? WatchedUtc, ApplicationHealthPeriod[] Problems)
{
    /// <param name="changes">The last two that succeeded, newest first.</param>
    public static AzureApplicationPast From(IReadOnlyList<CloudOperation> changes, IReadOnlyCollection<ApplicationHealthPeriod> periods, ApplicationHealth? check, DateTime now)
    {
        // A period stays open while nobody looks, but it only says something about the time until the last check.
        if (check?.CheckedUtc is not { } seen || now - seen > ApplicationHealth.Fresh)
            foreach (var period in periods.Where(period => period.UntilUtc is null)) period.UntilUtc = check?.CheckedUtc ?? period.SinceUtc;
        var runs = changes.Select(row => (Input: PortalJson.Decode<AzureApplicationInput>(row.Input), Live: row.CompletedUtc ?? row.RequestedUtc)).ToArray();
        var current = runs.Length > 0 && runs[0].Input.Release is not null ? runs[0] : default;
        EarlierRun? before = null;
        if (current.Input is not null && runs.Length > 1 && runs[1].Input.Release is { } old)
        {
            var during = periods.Where(period => period.Release == old.Id && period.SinceUtc < current.Live && (period.UntilUtc ?? now) > runs[1].Live).ToArray();
            if (during.Length > 0 && during.All(period => period.State == HealthState.Ready)) before = new(old.Version.Version, runs[1].Live);
        }
        return new(current.Input is null ? null : current.Live, current.Input?.Action == AzureApplicationAction.Deploy, before,
            periods.Count == 0 ? null : periods.Min(period => period.SinceUtc),
            [.. periods.Where(period => period.State != HealthState.Ready).OrderByDescending(period => period.SinceUtc).ThenBy(period => period.Service).Take(100)]);
    }
}

internal sealed record EarlierRun(int Version, DateTime SinceUtc);
