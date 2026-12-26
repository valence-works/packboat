namespace Nuplane.Portal.Persistence;

/// <summary>The last check of an application that runs in the cloud. An application that was removed has no row.</summary>
public sealed class ApplicationHealth
{
    public Guid OrganizationId { get; init; }
    /// <summary>The same key as <see cref="CloudOperation.Target"/>.</summary>
    public required string Target { get; init; }
    /// <summary>When a worker last started a check. It keeps two workers from doing the same one.</summary>
    public DateTime StartedUtc { get; set; }
    /// <summary>When a check last got an answer. It stays behind while Azure can't be reached.</summary>
    public DateTime? CheckedUtc { get; set; }
    public string? Report { get; set; }

    /// <summary>An older answer says nothing about now.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromMinutes(3);

    /// <param name="release">What should run now.</param>
    /// <param name="deployed">When the last change of the application ended.</param>
    public static (HealthReading State, ApplicationHealthReport? Report) Read(ApplicationHealth? row, Guid release, DateTime deployed, DateTime now)
    {
        var report = row is { CheckedUtc: { } at, Report: { } saved } && at >= deployed ? ApplicationHealthReport.Parse(saved) : null;
        if (report?.Release != release) report = null;
        if (now - (report is null ? deployed : row!.CheckedUtc!.Value) > Fresh) return (HealthReading.Unknown, null);
        return report is null ? (HealthReading.Checking, null) : ((HealthReading)report.State, report);
    }
}

/// <summary>From best to worst.</summary>
public enum HealthState { Ready, Degraded, Down }

/// <summary>What somebody sees. Without a recent answer that is never one of the three real states.</summary>
public enum HealthReading { Ready = HealthState.Ready, Degraded = HealthState.Degraded, Down = HealthState.Down, Checking, Unknown }

/// <summary>What one check saw of a service.</summary>
/// <param name="Ready">The copies that accept visitors.</param>
/// <param name="Restarts">How often Azure restarted each copy that exists now.</param>
/// <param name="Reason">Why a copy isn't ready, when Azure tells.</param>
/// <param name="Site">Why the public address doesn't work, if it doesn't.</param>
/// <param name="Detour">Where visitors go instead of to this version. The address can still work.</param>
public sealed record ServiceObservation(string Service, int Ready, Dictionary<string, int> Restarts, string? Reason = null, string? Site = null, string? Detour = null);

/// <param name="SinceUtc">When this state began. A service that is down was so from its first failed check.</param>
/// <param name="FailedUtc">The first of the failed checks in a row, if the last one failed.</param>
/// <param name="RestartedUtc">When a check last found that Azure had restarted a copy.</param>
public sealed record ServiceHealth(string Service, HealthState State, string? Reason, DateTime SinceUtc, DateTime? FailedUtc, DateTime? RestartedUtc, Dictionary<string, int> Restarts);

/// <summary>What the checks of one release add up to.</summary>
public sealed record ApplicationHealthReport(Guid Release, ServiceHealth[] Services)
{
    private static readonly TimeSpan Remembered = TimeSpan.FromMinutes(15);

    /// <summary>One service that is down takes the application down, because Packboat can't know which ones matter less.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public HealthState State => Services.Select(service => service.State).DefaultIfEmpty().Max();

    /// <returns>Null when another version of Packboat wrote something else. The next check then starts again.</returns>
    public static ApplicationHealthReport? Parse(string saved)
    {
        try { return PortalJson.Decode<ApplicationHealthReport>(saved) is { Services: not null } report ? report : null; }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <param name="before">The check before this one, if it is recent. It doesn't count when it was about another release.</param>
    public static ApplicationHealthReport Next(ApplicationHealthReport? before, AzureRelease release, IReadOnlyCollection<ServiceObservation> seen, DateTime now) =>
        new(release.Id, [.. release.Services.Select(service => Next(
            before?.Release == release.Id ? before.Services.FirstOrDefault(old => old.Service == service.Name) : null,
            service, seen.Single(row => row.Service == service.Name), now))]);

    private static ServiceHealth Next(ServiceHealth? before, AzureService service, ServiceObservation seen, DateTime now)
    {
        var failure = seen.Ready == 0 ? seen.Reason ?? "No copy is ready." : seen.Site;
        DateTime? failed = failure is null ? null : before?.FailedUtc ?? now;
        // The first check can't tell when the restarts were.
        var restarted = before is not null && seen.Restarts.Any(copy => copy.Value > before.Restarts.GetValueOrDefault(copy.Key))
            ? now : before?.RestartedUtc;
        var (state, reason) = (failure, seen.Ready < service.Copies, seen.Detour, now - restarted < Remembered) switch
        {
            // One failed check can be a hiccup. The next one tells.
            (not null, _, _, _) => (before?.FailedUtc is null ? HealthState.Degraded : HealthState.Down, failure),
            (_, true, _, _) => (HealthState.Degraded, $"{seen.Ready} of {service.Copies} copies {(seen.Ready == 1 ? "is" : "are")} ready. {seen.Reason}".Trim()),
            (_, _, { } detour, _) => (HealthState.Degraded, detour),
            (_, _, _, true) => (HealthState.Degraded, "Azure restarted it in the last 15 minutes."),
            _ => (HealthState.Ready, (string?)null)
        };
        var since = state == HealthState.Down ? failed!.Value : before?.State == state ? before.SinceUtc : now;
        return new(service.Name, state, reason, since, failed, restarted, seen.Restarts);
    }
}
