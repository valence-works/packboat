using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <param name="Every">The time between two checks of one application.</param>
/// <param name="Look">How often the worker looks for a check to do. A new version doesn't wait for the next minute.</param>
internal sealed record HealthPace(TimeSpan Every, TimeSpan Look)
{
    public static readonly HealthPace Default = new(TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(5));
}

/// <summary>Checks what runs in the cloud, because an application can break long after its deployment succeeded.</summary>
internal sealed class ApplicationHealthService(IServiceScopeFactory scopes, IEnumerable<ICloudProvider> providers, CloudConnections connections,
    HealthPace pace, TimeProvider clock, ILogger<ApplicationHealthService> logger) : BackgroundService
{
    // A check must end before its answer is too old to show.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(45);
    private readonly Dictionary<string, ICloudProvider> implementations = providers.ToDictionary(provider => provider.Name);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(pace.Look);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await CheckAsync(stoppingToken); }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("The health checks are waiting to retry ({ErrorType}).", error.GetType().Name);
            }
        }
    }

    /// <summary>Does every check that is due now.</summary>
    internal async Task CheckAsync(CancellationToken ct)
    {
        List<(AzureApplicationState State, ApplicationHealth? Row)> due;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
            var rows = await db.ApplicationHealth.AsNoTracking().ToDictionaryAsync(row => row.Target, ct);
            var states = (await AzureApplicationState.Telling(db).ToListAsync(ct)).GroupBy(row => row.Target).Select(AzureApplicationState.From).ToList();
            var removed = rows.Keys.Except(states.Where(state => state.Current is not null).Select(state => state.Last!.Target)).ToArray();
            if (removed.Length > 0) await db.ApplicationHealth.Where(row => removed.Contains(row.Target)).ExecuteDeleteAsync(ct);
            var now = clock.GetUtcNow().UtcDateTime;
            due = [.. states.Where(state => state.Current is not null && !state.Busy).Select(state => (state, rows.GetValueOrDefault(state.Last!.Target)))
                .Where(item => item.Item2 is not { } row || row.StartedUtc <= now - pace.Every || row.StartedUtc < item.state.Last!.CompletedUtc)];
        }
        await Parallel.ForEachAsync(due, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (item, _) =>
        {
            try { await CheckAsync(item.State, item.Row, ct); }
            // The answer stays behind, so the page says that the state is unknown.
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Could not check {Target} ({ErrorType}). {Reason}", item.State.Last!.Target, error.GetType().Name, (error as CloudOperationException)?.Message);
            }
        });
    }

    private async Task CheckAsync(AzureApplicationState state, ApplicationHealth? row, CancellationToken ct)
    {
        var (release, last) = (state.Current!, state.Last!);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var started = clock.GetUtcNow().UtcDateTime;
        if (!await ClaimAsync(db, last, row, started, ct)) return;
        var connection = connections.Find(last.OrganizationId, last.ConnectionId);
        if (connection?.ScopeHash != last.ScopeHash || !implementations.TryGetValue(connection.Provider, out var provider) ||
            await AzurePlace.FindAsync(db, connection, PortalJson.Decode<AzureApplicationInput>(last.Input).EnvironmentId, ct) is not { } place)
            throw new CloudOperationException("The approved cloud connection changed or is unavailable.");

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        var seen = await provider.ObserveAsync(connection, place, release, limit.Token);
        var report = PortalJson.Encode(ApplicationHealthReport.Next(row?.Report is { } before ? PortalJson.Decode<ApplicationHealthReport>(before) : null, release, seen, started));
        await db.ApplicationHealth.Where(saved => saved.Target == last.Target && saved.StartedUtc == started).ExecuteUpdateAsync(set => set
            .SetProperty(saved => saved.CheckedUtc, started).SetProperty(saved => saved.Report, report), ct);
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
    /// <summary>The environment, unless it was made through another cloud connection than the approved one.</summary>
    public static async Task<AzureEnvironment?> FindAsync(PortalDb db, CloudConnection connection, Guid environment, CancellationToken ct)
    {
        var target = $"{connection.OrganizationId:N}/{AzureEnvironment.TargetId(environment)}";
        var place = await db.CloudOperations.AsNoTracking().Where(row => row.OrganizationId == connection.OrganizationId && row.Kind == CloudOperationKind.Environment &&
            row.Target == target && row.Status == CloudOperationStatus.Succeeded).OrderByDescending(row => row.RequestedUtc).FirstOrDefaultAsync(ct);
        return place?.Result is null || place.ConnectionId != connection.Id || place.ScopeHash != connection.ScopeHash ? null : PortalJson.Decode<AzureEnvironment>(place.Result);
    }
}
