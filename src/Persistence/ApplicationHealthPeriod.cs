namespace Nuplane.Portal.Persistence;

/// <summary>
/// A time in which the checks saw one service, or the database server, without a problem or with one. Trouble that comes and goes between smoke and fire is one
/// period, with the worst state it had. Between two periods nobody looked.
/// </summary>
public sealed class ApplicationHealthPeriod
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    /// <summary>The same key as <see cref="CloudOperation.Target"/>.</summary>
    public required string Target { get; init; }
    public Guid Release { get; init; }
    public int Version { get; init; }
    public required string Service { get; init; }
    public HealthState State { get; set; }
    public string? Reason { get; set; }
    public DateTime SinceUtc { get; init; }
    /// <summary>Empty as long as the checks go on and see the same.</summary>
    public DateTime? UntilUtc { get; set; }

    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);
    /// <summary>Trouble from before a gap that is still there after it is the same trouble, unless the gap was longer than this.</summary>
    private static readonly TimeSpan Bridged = TimeSpan.FromHours(1);

    /// <summary>Continues or ends the open periods with what a check found, and returns the new ones.</summary>
    /// <param name="watched">Whether this check follows the one before it, without a gap or another release in between.</param>
    /// <param name="lastCheck">When that earlier check was.</param>
    public static List<ApplicationHealthPeriod> Follow(IReadOnlyCollection<ApplicationHealthPeriod> open, CloudOperation last, AzureRelease release,
        ApplicationHealthReport report, bool watched, DateTime? lastCheck, DateTime now)
    {
        List<ApplicationHealthPeriod> added = [];
        var ended = open.ToHashSet();
        foreach (var service in report.Services)
        {
            var (before, trouble) = (open.FirstOrDefault(period => period.Service == service.Service && period.Release == release.Id), service.State != HealthState.Ready);
            if (before is not null && before.State != HealthState.Ready == trouble && (watched || trouble && now - lastCheck <= Bridged))
            {
                ended.Remove(before);
                if (service.State >= before.State) (before.State, before.Reason) = (service.State, service.Reason);
                continue;
            }
            added.Add(new()
            {
                Id = Guid.NewGuid(), OrganizationId = last.OrganizationId, Target = last.Target, Release = release.Id, Version = release.Version.Version,
                Service = service.Service, State = service.State, Reason = service.Reason, SinceUtc = now
            });
        }
        foreach (var period in ended) period.UntilUtc = watched ? now : lastCheck > period.SinceUtc ? lastCheck : period.SinceUtc;
        return added;
    }
}
