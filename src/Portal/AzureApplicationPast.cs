using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>What came before the present state of an application in Azure, as far as the checks saw.</summary>
/// <param name="LiveUtc">Since when the current release runs.</param>
/// <param name="Deployed">Whether a deployment put it there, and not a rollback.</param>
/// <param name="Suspect">Trouble with a service began shortly after that deployment, and wasn't there before it. Trouble that began while the database server had trouble doesn't count, because a rollback can't repair that.</param>
/// <param name="Before">The release that ran until then, when the checks saw it and found nothing wrong with it.</param>
/// <param name="WatchedUtc">The oldest check that Packboat still knows about.</param>
/// <param name="Unwatched">When nobody checked in the last seven days, or since the oldest check.</param>
/// <param name="Troubles">What is wrong now.</param>
/// <param name="Problems">What is or was wrong, newest first. A lot that comes and goes is thinned out, but every quarter of an hour of the last seven days in which one began is still there.</param>
internal sealed record AzureApplicationPast(DateTime? LiveUtc, bool Deployed, bool Suspect, EarlierRun? Before, DateTime? WatchedUtc, Blank[] Unwatched,
    Trouble[] Troubles, ApplicationHealthPeriod[] Problems)
{
    public TimeSpan Missed => new(Unwatched.Sum(blank => (blank.UntilUtc - blank.SinceUtc).Ticks));
    private static readonly TimeSpan Shortly = TimeSpan.FromHours(1);
    // A deployment also stops the checks for some minutes.
    private static readonly TimeSpan Gap = TimeSpan.FromMinutes(15);

    /// <param name="changes">The last two that succeeded, newest first.</param>
    public static AzureApplicationPast From(IReadOnlyList<CloudOperation> changes, IReadOnlyCollection<ApplicationHealthPeriod> periods, ApplicationHealth? check, DateTime now)
    {
        // A period stays open while nobody looks, but it only says something about the time until the last check.
        if (check?.CheckedUtc is not { } seen || now - seen > ApplicationHealth.Fresh)
            foreach (var period in periods.Where(period => period.UntilUtc is null)) period.UntilUtc = check?.CheckedUtc ?? period.SinceUtc;
        var runs = changes.Select(row => (Input: PortalJson.Decode<AzureApplicationInput>(row.Input), Live: row.CompletedUtc ?? row.RequestedUtc)).ToArray();
        var (current, live) = runs.Length > 0 && runs[0].Input.Release is not null ? (runs[0].Input, runs[0].Live) : default;
        var old = current?.Current is null ? [] : periods.Where(period => period.Release == current.Current.Id && period.SinceUtc < live).ToArray();
        EarlierRun? before = null;
        if (runs.Length > 1 && old.Where(period => (period.UntilUtc ?? now) > runs[1].Live).ToArray() is { Length: > 0 } during && during.All(period => period.State == HealthState.Ready))
        {
            var first = during.Min(period => period.SinceUtc);
            before = new(during[0].Version, first > runs[1].Live ? first : runs[1].Live);
        }
        bool ServerFailed(DateTime at) => periods.Any(period => period is { Service: ServiceObservation.DatabaseServer, State: not HealthState.Ready } &&
            period.SinceUtc - ApplicationHealth.Fresh <= at && at <= (period.UntilUtc ?? now) + ApplicationHealth.Fresh);
        var troubles = current is null ? [] : periods.Where(period => period.Release == current.Release!.Id && period.UntilUtc is null && period.State != HealthState.Ready).Select(period =>
        {
            // The same release can have run before, when this is a rollback.
            var looked = periods.Where(earlier => earlier.Service == period.Service && earlier.Release == period.Release && earlier.UntilUtc <= period.SinceUtc).Select(earlier => earlier.UntilUtc!.Value).Append(live).Max();
            var last = old.Where(earlier => earlier.Service == period.Service).MaxBy(earlier => earlier.SinceUtc);
            var already = last is { State: not HealthState.Ready } && last.State >= period.State && live - (last.UntilUtc ?? now) < Shortly;
            var began = period.Service == ServiceObservation.DatabaseServer ? Began(period, periods) : period.SinceUtc;
            return new Trouble(period.Service, began, began == period.SinceUtc && began - looked > ApplicationHealth.Fresh, already);
        }).ToArray();
        var deployed = current?.Action == AzureApplicationAction.Deploy;
        var watched = periods.Count == 0 ? (DateTime?)null : periods.Min(period => period.SinceUtc);
        return new(current is null ? null : live, deployed, deployed && !ServerFailed(now) && troubles.Any(trouble => trouble.SinceUtc - live < Shortly && !trouble.Already && !ServerFailed(trouble.SinceUtc)), before, watched,
            watched is { } start ? [.. Blanks(periods, start > now.AddDays(-7) ? start : now.AddDays(-7), now)] : [], troubles,
            [.. Listed(periods.Where(period => period.State != HealthState.Ready).OrderByDescending(period => period.SinceUtc).ThenBy(period => period.Service).ToArray(), now)]);
    }

    // A day begins at a whole quarter of an hour in every time zone, so whoever looks still sees the right days.
    private static IEnumerable<ApplicationHealthPeriod> Listed(ApplicationHealthPeriod[] problems, DateTime now) => problems.Take(100).Concat(problems.Skip(100)
        .Where(period => (period.UntilUtc ?? now) >= now.AddDays(-7)).GroupBy(period => (period.Service, period.State, period.SinceUtc.Ticks / Gap.Ticks)).Select(quarter => quarter.MaxBy(period => period.UntilUtc ?? now)!));

    /// <summary>Another release changes nothing about the database server, so its trouble goes on from one release to the next.</summary>
    private static DateTime Began(ApplicationHealthPeriod trouble, IEnumerable<ApplicationHealthPeriod> periods)
    {
        foreach (var earlier in periods.Where(period => period.Service == trouble.Service && period.SinceUtc < trouble.SinceUtc).OrderByDescending(period => period.SinceUtc))
        {
            if (earlier.State == HealthState.Ready || trouble.SinceUtc - earlier.UntilUtc >= Shortly) break;
            trouble = earlier;
        }
        return trouble.SinceUtc;
    }

    private static IEnumerable<Blank> Blanks(IEnumerable<ApplicationHealthPeriod> periods, DateTime from, DateTime now)
    {
        foreach (var (since, until) in periods.Select(period => (period.SinceUtc, period.UntilUtc ?? now)).Order().Append((now, now)))
        {
            if (since - from > Gap) yield return new(from, since);
            if (until > from) from = until;
        }
    }
}

/// <summary>A time without checks.</summary>
internal sealed record Blank(DateTime SinceUtc, DateTime UntilUtc);
/// <param name="SinceUtc">When it started, or when a check first saw it.</param>
internal sealed record EarlierRun(int Version, DateTime SinceUtc);
/// <param name="Found">Nobody looked just before <paramref name="SinceUtc"/>, so it can have begun earlier.</param>
/// <param name="Already">The release before it had trouble with this service until the end, and it was no milder.</param>
internal sealed record Trouble(string Service, DateTime SinceUtc, bool Found, bool Already);
