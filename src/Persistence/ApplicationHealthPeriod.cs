namespace Nuplane.Portal.Persistence;

/// <summary>How long one service was in one state, as far as the checks saw. Between two periods nobody looked.</summary>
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

    /// <summary>Continues or ends the open periods with what a check found, and returns the new ones.</summary>
    /// <param name="watched">Whether this check follows the one before it, without a gap or another release in between.</param>
    /// <param name="lastCheck">When that earlier check was.</param>
    public static List<ApplicationHealthPeriod> Follow(IReadOnlyCollection<ApplicationHealthPeriod> open, CloudOperation last, AzureRelease release,
        ApplicationHealthReport report, bool watched, DateTime? lastCheck)
    {
        List<ApplicationHealthPeriod> added = [];
        foreach (var service in report.Services)
        {
            var before = watched ? open.FirstOrDefault(period => period.Service == service.Service && period.Release == release.Id) : null;
            // A service is down from its first failed check, which was only smoke at that moment.
            if (before is not null && (before.State == service.State || before.SinceUtc >= service.SinceUtc))
            {
                (before.State, before.Reason) = (service.State, service.Reason);
                continue;
            }
            if (before is not null) before.UntilUtc = service.SinceUtc;
            added.Add(new()
            {
                Id = Guid.NewGuid(), OrganizationId = last.OrganizationId, Target = last.Target, Release = release.Id, Version = release.Version.Version,
                Service = service.Service, State = service.State, Reason = service.Reason, SinceUtc = service.SinceUtc
            });
        }
        if (!watched)
            foreach (var period in open) period.UntilUtc = lastCheck > period.SinceUtc ? lastCheck : period.SinceUtc;
        return added;
    }
}
