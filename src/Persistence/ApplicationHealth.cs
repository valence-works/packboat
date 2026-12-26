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

/// <summary>What one check saw of a service, or of the database server that they share.</summary>
/// <param name="Ready">The copies that accept visitors.</param>
/// <param name="Restarts">How often Azure restarted each copy that exists now.</param>
/// <param name="Reason">Why a copy isn't ready, when Azure tells.</param>
/// <param name="Site">Why the public address doesn't work, if it doesn't.</param>
/// <param name="Detour">Where visitors go instead of to this version. The address can still work.</param>
/// <param name="Requests">What visitors and other services got lately. Empty for a service that doesn't speak HTTP.</param>
/// <param name="Uncounted">Azure should know the requests, but didn't say. That is no sign that all is well.</param>
public sealed record ServiceObservation(string Service, int Ready, Dictionary<string, int> Restarts, string? Reason = null, string? Site = null, string? Detour = null, RequestCount? Requests = null, bool Uncounted = false)
{
    /// <summary>Stands for the server in the place of a service. The space keeps it apart, because a service can't have one in its name.</summary>
    public const string DatabaseServer = "database server";
}

/// <param name="Failed">The requests that got a server error. "Not found" is a normal answer.</param>
public sealed record RequestCount(long Total, long Failed)
{
    /// <summary>The time that one count covers.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5);
    /// <summary>One error among a few requests says little.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool TooMany => Total >= 20 && Failed * 20 >= Total;
}

/// <param name="Failed">Whether this check failed. The next one that fails makes the service down.</param>
/// <param name="RestartedUtc">When a check last found that Azure had restarted a copy.</param>
/// <param name="Requests">The last count, and when that was. A later check that can't read it still uses this one for a while.</param>
public sealed record ServiceHealth(string Service, HealthState State, string? Reason, bool Failed, DateTime? RestartedUtc, Dictionary<string, int> Restarts,
    RequestCount? Requests = null, DateTime? CountedUtc = null, bool Uncounted = false);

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
        new(release.Id, [.. seen.Select(row => Next(
            before?.Release == release.Id ? before.Services.FirstOrDefault(old => old.Service == row.Service) : null,
            row, release.Services.FirstOrDefault(service => service.Name == row.Service)?.Copies ?? 1, now))]);

    private static ServiceHealth Next(ServiceHealth? before, ServiceObservation seen, int copies, DateTime now)
    {
        var failure = seen.Ready == 0 ? seen.Reason ?? "No copy is ready." : seen.Site;
        // The first check can't tell when the restarts were.
        var restarted = before is not null && seen.Restarts.Any(copy => copy.Value > before.Restarts.GetValueOrDefault(copy.Key))
            ? now : before?.RestartedUtc;
        var (requests, counted) = !seen.Uncounted ? (seen.Requests, now) : now - before?.CountedUtc < Remembered ? (before!.Requests, before.CountedUtc) : (null, (DateTime?)null);
        var (state, reason) = (failure, seen.Ready < copies, requests, seen.Detour, now - restarted < Remembered) switch
        {
            // One failed check can be a hiccup. The next one tells.
            (not null, _, _, _, _) => (before is { Failed: true } ? HealthState.Down : HealthState.Degraded, failure),
            (_, true, _, _, _) => (HealthState.Degraded, $"{seen.Ready} of {copies} copies {(seen.Ready == 1 ? "is" : "are")} ready. {seen.Reason}".Trim()),
            (_, _, { TooMany: true }, _, _) => (HealthState.Degraded, $"{requests!.Failed} of {requests.Total} requests failed in {RequestCount.Window.TotalMinutes:0} minutes."),
            (_, _, _, { } detour, _) => (HealthState.Degraded, detour),
            (_, _, _, _, true) => (HealthState.Degraded, "Azure restarted it in the last 15 minutes."),
            _ => (HealthState.Ready, (string?)null)
        };
        return new(seen.Service, state, reason, failure is not null, restarted, seen.Restarts, requests, counted, seen.Uncounted);
    }
}
