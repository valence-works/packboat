using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>Makes the e-mail rules in the cloud follow what people chose, and where each application runs now.</summary>
internal sealed class ApplicationMailService(IServiceScopeFactory scopes, IEnumerable<ICloudProvider> providers, CloudConnections connections,
    TimeProvider clock, ILogger<ApplicationMailService> logger) : BackgroundService
{
    private static readonly TimeSpan Look = TimeSpan.FromSeconds(5), Limit = TimeSpan.FromSeconds(50);
    /// <summary>Longer than one try, so no other worker starts while one is busy.</summary>
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(1);
    /// <summary>When Azure doesn't say whether an address is confirmed, the worker asks less often.</summary>
    private static readonly TimeSpan Unsure = TimeSpan.FromMinutes(10);
    private readonly Dictionary<string, ICloudProvider> implementations = providers.ToDictionary(provider => provider.Name);
    /// <summary>The work for each cloud connection. One that hangs doesn't hold up the others.</summary>
    private readonly Dictionary<Guid, Task> running = [];
    /// <summary>When this worker last asked whether somebody confirmed an address.</summary>
    private readonly ConcurrentDictionary<string, DateTime> asked = [];
    private readonly HashSet<string> unreadable = [];

    private sealed record Change(ApplicationMail Row, CloudOperation Last, MailRule? Wanted, bool Done);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Look);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try { await SettleAsync(stoppingToken); }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("The e-mail rules are waiting to retry ({ErrorType}).", error.GetType().Name);
                }
            }
        }
        finally { await Task.WhenAll(running.Values).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing); }
    }

    /// <summary>Starts every change that is due now, without waiting for the slow ones.</summary>
    internal async Task<Task[]> SettleAsync(CancellationToken ct)
    {
        foreach (var (connection, work) in running.ToArray())
            if (work.IsCompleted) running.Remove(connection);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var rows = await db.ApplicationMails.AsNoTracking().ToListAsync(ct);
        if (rows.Count == 0) return [];
        var targets = rows.Select(row => row.Target).ToArray();
        var operations = (await AzureApplicationState.Telling(db).Where(row => targets.Contains(row.Target)).ToListAsync(ct)).ToLookup(row => row.Target);
        var names = await db.ServiceEnvironments.AsNoTracking().ToDictionaryAsync(row => row.Id, row => row.Name, ct);
        var started = new List<Task>();
        foreach (var changes in rows.Select(row => Due(row, operations[row.Target], names)).OfType<Change>().GroupBy(change => change.Last.ConnectionId))
            if (!running.ContainsKey(changes.Key)) started.Add(running[changes.Key] = ChangeAsync([.. changes], ct));
        return [.. started];
    }

    private Change? Due(ApplicationMail row, IEnumerable<CloudOperation> operations, Dictionary<Guid, string> names)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (row.StartedUtc > now - Retry) return null;
        try
        {
            var state = AzureApplicationState.From(operations);
            // Switching it off doesn't have to wait for a deployment.
            if (state.Last is not { } last || state.Busy && row.Email is not null) return null;
            if (row.Email is null || state.Current is not { } release) return new(row, last, null, Done: true);
            // A private application has no address to test. The choice stays for when it gets one.
            var place = names.GetValueOrDefault(PortalJson.Decode<AzureApplicationInput>(last.Input).EnvironmentId);
            var wanted = state.Address is { } address
                ? new MailRule(row.Email, row.ChangedUtc, address, place is null ? release.Name : $"{release.Name} in {place}", release.Id) : null;
            var waits = wanted is not null && row.Confirmed != true && now - asked.GetValueOrDefault(row.Target) >= (row.Confirmed == false ? Retry : Unsure);
            return row.StartedUtc is null && row.Rule == wanted && !waits ? null : new(row, last, wanted, Done: false);
        }
        // Something that can't be read must not stop every other rule.
        catch (Exception error)
        {
            if (unreadable.Add(row.Target)) logger.LogError("The operations of {Target} can't be read, so its e-mail rule stays as it is ({ErrorType}).", row.Target, error.GetType().Name);
            return null;
        }
    }

    private async Task ChangeAsync(Change[] changes, CancellationToken ct)
    {
        foreach (var change in changes)
        {
            try { await ChangeAsync(change, ct); }
            catch (Exception error) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning("Could not save the e-mail rule of {Target} ({ErrorType}).", change.Row.Target, error.GetType().Name);
            }
        }
    }

    private async Task ChangeAsync(Change change, CancellationToken ct)
    {
        var (row, last, wanted, done) = change;
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var started = clock.GetUtcNow().UtcDateTime;
        // While Azure may have something else than the row says, the row says nothing.
        var before = row.Rule == wanted ? row.Applied : null;
        if (await db.ApplicationMails.Where(saved => saved.Target == row.Target && saved.StartedUtc == row.StartedUtc && saved.ChangedUtc == row.ChangedUtc)
            .ExecuteUpdateAsync(set => set.SetProperty(saved => saved.StartedUtc, started).SetProperty(saved => saved.Applied, before), ct) == 0) return;
        var mine = db.ApplicationMails.Where(saved => saved.Target == row.Target && saved.StartedUtc == started);
        bool? confirmed;
        try
        {
            var environment = PortalJson.Decode<AzureApplicationInput>(last.Input).EnvironmentId;
            var connection = connections.Find(last.OrganizationId, last.ConnectionId);
            if (connection?.ScopeHash != last.ScopeHash || !implementations.TryGetValue(connection.Provider, out var provider) ||
                await AzurePlace.FindAsync(db, connection, environment, ct) is not { } place)
                throw new CloudOperationException("The approved cloud connection changed or is unavailable.");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            confirmed = await provider.MailAsync(connection, place, environment, row.Name, wanted, limit.Token);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Could not change the e-mail rule of {Target} ({ErrorType}). {Reason}", row.Target, error.GetType().Name, (error as CloudOperationException)?.Message);
            var reason = (error as CloudOperationException)?.Message ?? "Azure did not finish the change.";
            await mine.ExecuteUpdateAsync(set => set.SetProperty(saved => saved.Error, reason), ct);
            return;
        }
        // One question without an answer doesn't change what is known about the same address.
        if (before is not null) confirmed ??= row.Confirmed;
        asked[row.Target] = started;
        // Somebody may have switched it on again meanwhile.
        if (done && await mine.Where(saved => saved.ChangedUtc == row.ChangedUtc).ExecuteDeleteAsync(ct) > 0) return;
        var applied = wanted is null ? null : PortalJson.Encode(wanted);
        await mine.ExecuteUpdateAsync(set => set.SetProperty(saved => saved.Applied, applied).SetProperty(saved => saved.Confirmed, confirmed)
            .SetProperty(saved => saved.Error, (string?)null).SetProperty(saved => saved.StartedUtc, (DateTime?)null), ct);
    }
}
