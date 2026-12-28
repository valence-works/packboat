using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <param name="Every">The time between two checks of one application.</param>
/// <param name="Look">How often the worker looks for a check to do. A new version doesn't wait for the next minute.</param>
/// <param name="Limit">How long a check may take. It must end before its answer is too old to show.</param>
internal sealed record HealthPace(TimeSpan Every, TimeSpan Look, TimeSpan Limit)
{
    public static readonly HealthPace Default = new(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(45));
}

/// <summary>Checks what runs in the cloud, because an application can break long after its deployment succeeded.</summary>
internal sealed class ApplicationHealthService(IServiceScopeFactory scopes, IEnumerable<ICloudProvider> providers, CloudConnections connections,
    HealthPace pace, TimeProvider clock, ILogger<ApplicationHealthService> logger) : BackgroundService
{
    private readonly Dictionary<string, ICloudProvider> implementations = providers.ToDictionary(provider => provider.Name);
    internal const int Turns = 8;
    // One cloud account that doesn't answer must not take the turns of the others.
    private readonly Dictionary<Guid, SemaphoreSlim> turns = new();
    private readonly Dictionary<string, Task> running = [];
    private readonly HashSet<string> unreadable = [];
    private DateTime swept;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(pace.Look);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await StartDueAsync(stoppingToken); }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("The health checks are waiting to retry ({ErrorType}).", error.GetType().Name);
                }
            }
        }
        finally { await Task.WhenAll(running.Values).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); }
    }

    /// <summary>Starts every check that is due now, without waiting for the slow ones.</summary>
    internal async Task<Task[]> StartDueAsync(CancellationToken ct)
    {
        foreach (var (target, check) in running.ToArray())
            if (check.IsCompleted) running.Remove(target);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var rows = await db.ApplicationHealth.AsNoTracking().ToDictionaryAsync(row => row.Target, ct);
        var operations = (await AzureApplicationState.Telling(db).ToListAsync(ct)).ToLookup(row => row.Target);
        var (now, started) = (clock.GetUtcNow().UtcDateTime, new List<Task>());
        if (now - swept > TimeSpan.FromHours(1))
        {
            var old = now - ApplicationHealthPeriod.Kept;
            await db.ApplicationHealthPeriods.Where(period => period.UntilUtc < old).ExecuteDeleteAsync(ct);
            swept = now;
        }
        // The one that waited longest goes first, because there may be more than there are turns.
        foreach (var application in operations.OrderBy(group => rows.GetValueOrDefault(group.Key)?.StartedUtc))
        {
            if (Read(application) is not { } state) continue;
            var row = rows.GetValueOrDefault(application.Key);
            if (state.Current is null)
            {
                if (row is not null) await ForgetAsync(db, row.Target, ct);
                continue;
            }
            if (state.Busy || running.ContainsKey(application.Key) || row?.StartedUtc > now - pace.Every && row.StartedUtc >= Ended(state.Last!)) continue;
            if (!turns.TryGetValue(state.Last!.ConnectionId, out var turn)) turns[state.Last.ConnectionId] = turn = new(Turns);
            if (turn.Wait(0, ct)) started.Add(running[application.Key] = RunAsync(state, row, turn, ct));
        }
        return [.. started];
    }

    /// <summary>Something that can't be read must not stop the checks of every other application.</summary>
    private AzureApplicationState? Read(IGrouping<string, CloudOperation> application)
    {
        try { return AzureApplicationState.From(application); }
        catch (Exception error)
        {
            if (unreadable.Add(application.Key)) logger.LogError("The operations of {Target} can't be read, so it isn't checked ({ErrorType}).", application.Key, error.GetType().Name);
            return null;
        }
    }

    private async Task RunAsync(AzureApplicationState state, ApplicationHealth? row, SemaphoreSlim turn, CancellationToken ct)
    {
        try { await CheckAsync(state, row, ct); }
        // The answer stays behind, so the page says that the state is unknown.
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Could not check {Target} ({ErrorType}). {Reason}", state.Last!.Target, error.GetType().Name, (error as CloudOperationException)?.Message);
        }
        finally { turn.Release(); }
    }

    private static DateTime Ended(CloudOperation last) => last.CompletedUtc ?? last.RequestedUtc;

    private async Task CheckAsync(AzureApplicationState state, ApplicationHealth? row, CancellationToken ct)
    {
        var (release, last) = (state.Current!, state.Last!);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var started = clock.GetUtcNow().UtcDateTime;
        if (!await ClaimAsync(db, last, row, started, ct)) return;
        var (provider, connection, place) = await AzurePlace.OfAsync(db, last, connections, implementations, ct);

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(pace.Limit);
        var seen = await provider.ObserveAsync(connection, place, release, limit.Token);
        // After a gap, or a change that failed, two failed checks aren't in a row.
        var before = ApplicationHealth.Read(row, release.Id, Ended(last), started).Report;
        var report = ApplicationHealthReport.Next(before, release, seen, started);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (await db.ApplicationHealth.Where(saved => saved.Target == last.Target && saved.StartedUtc == started).ExecuteUpdateAsync(set => set
            .SetProperty(saved => saved.CheckedUtc, started).SetProperty(saved => saved.Report, PortalJson.Encode(report)), ct) == 0) return;
        var open = await db.ApplicationHealthPeriods.Where(period => period.Target == last.Target && period.UntilUtc == null).ToListAsync(ct);
        db.AddRange(ApplicationHealthPeriod.Follow(open, last, release, report, before is not null, row?.CheckedUtc, started));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>The row goes first. A check that is still running then finds none, or saved its periods before they are deleted.</summary>
    private static async Task ForgetAsync(PortalDb db, string target, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.ApplicationHealth.Where(saved => saved.Target == target).ExecuteDeleteAsync(ct);
        await db.ApplicationHealthPeriods.Where(period => period.Target == target).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task<bool> ClaimAsync(PortalDb db, CloudOperation last, ApplicationHealth? row, DateTime started, CancellationToken ct)
    {
        if (row is not null)
            return await db.ApplicationHealth.Where(saved => saved.Target == last.Target && saved.StartedUtc == row.StartedUtc)
                .ExecuteUpdateAsync(set => set.SetProperty(saved => saved.StartedUtc, started), ct) > 0;
        db.ApplicationHealth.Add(new() { OrganizationId = last.OrganizationId, Target = last.Target, StartedUtc = started });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) when (!ct.IsCancellationRequested)
        {
            db.ChangeTracker.Clear();
            // Another worker was first.
            if (await db.ApplicationHealth.AnyAsync(saved => saved.Target == last.Target, ct)) return false;
            throw;
        }
        return true;
    }
}

internal static class AzurePlace
{
    /// <summary>Where an application runs, as approved for its last change.</summary>
    public static async Task<(ICloudProvider Provider, CloudConnection Connection, AzureEnvironment Place)> OfAsync(PortalDb db, CloudOperation last,
        CloudConnections connections, IReadOnlyDictionary<string, ICloudProvider> implementations, CancellationToken ct)
    {
        var connection = await connections.FindAsync(db, last.OrganizationId, last.ConnectionId, ct);
        if (connection?.ScopeHash != last.ScopeHash || !implementations.TryGetValue(connection.Provider, out var provider) ||
            await FindAsync(db, connection, PortalJson.Decode<AzureApplicationInput>(last.Input).EnvironmentId, ct) is not { } place)
            throw new CloudOperationException("The approved cloud connection changed or is unavailable.");
        return (provider, connection, place);
    }

    /// <summary>The environment, unless it was made through another cloud connection than the approved one.</summary>
    public static async Task<AzureEnvironment?> FindAsync(PortalDb db, CloudConnection connection, Guid environment, CancellationToken ct)
    {
        var target = $"{connection.OrganizationId:N}/{AzureEnvironment.TargetId(environment)}";
        var place = await db.CloudOperations.AsNoTracking().Where(row => row.OrganizationId == connection.OrganizationId && row.Kind == CloudOperationKind.Environment &&
            row.Target == target && row.Status == CloudOperationStatus.Succeeded).OrderByDescending(row => row.RequestedUtc).FirstOrDefaultAsync(ct);
        return place?.Result is null || place.ConnectionId != connection.Id || place.ScopeHash != connection.ScopeHash ? null : PortalJson.Decode<AzureEnvironment>(place.Result);
    }
}
