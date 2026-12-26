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
    private readonly Dictionary<string, ICloudProvider> implementations = providers.ToDictionary(provider => provider.Name);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Look);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try { await SettleAsync(stoppingToken); }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning("The e-mail rules are waiting to retry ({ErrorType}).", error.GetType().Name);
            }
        }
    }

    internal async Task SettleAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        var rows = await db.ApplicationMails.AsNoTracking().ToListAsync(ct);
        if (rows.Count == 0) return;
        var targets = rows.Select(row => row.Target).ToArray();
        var operations = (await AzureApplicationState.Telling(db).Where(row => targets.Contains(row.Target)).ToListAsync(ct)).ToLookup(row => row.Target);
        foreach (var row in rows)
        {
            if (row.StartedUtc > clock.GetUtcNow().UtcDateTime - Retry) continue;
            var state = AzureApplicationState.From(operations[row.Target]);
            if (state.Last is not { } last || state.Busy) continue;
            // A private application has no address to test. The choice stays for when it gets one.
            var wanted = row.Email is { } email && state is { Current: { } release, Address: { } address } ? new MailRule(email, address, release.Name, release.Id) : null;
            var done = row.Email is null || state.Current is null;
            if (!done && row.StartedUtc is null && row.Rule == wanted) continue;
            await ChangeAsync(db, row, last, wanted, done, ct);
        }
    }

    private async Task ChangeAsync(PortalDb db, ApplicationMail row, CloudOperation last, MailRule? wanted, bool done, CancellationToken ct)
    {
        var started = clock.GetUtcNow().UtcDateTime;
        if (await db.ApplicationMails.Where(saved => saved.Target == row.Target && saved.StartedUtc == row.StartedUtc)
            .ExecuteUpdateAsync(set => set.SetProperty(saved => saved.StartedUtc, started).SetProperty(saved => saved.Applied, (string?)null), ct) == 0) return;
        var mine = db.ApplicationMails.Where(saved => saved.Target == row.Target && saved.StartedUtc == started);
        try
        {
            var input = PortalJson.Decode<AzureApplicationInput>(last.Input);
            var connection = connections.Find(last.OrganizationId, last.ConnectionId);
            if (connection?.ScopeHash != last.ScopeHash || !implementations.TryGetValue(connection.Provider, out var provider) ||
                await AzurePlace.FindAsync(db, connection, input.EnvironmentId, ct) is not { } place)
                throw new CloudOperationException("The approved cloud connection changed or is unavailable.");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            await provider.MailAsync(connection, place, input.EnvironmentId, row.Name, wanted, limit.Token);
        }
        catch (Exception error) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning("Could not change the e-mail rule of {Target} ({ErrorType}). {Reason}", row.Target, error.GetType().Name, (error as CloudOperationException)?.Message);
            var reason = (error as CloudOperationException)?.Message ?? "Azure did not finish the change.";
            await mine.ExecuteUpdateAsync(set => set.SetProperty(saved => saved.Error, reason), ct);
            return;
        }
        // Somebody may have switched it on again meanwhile.
        if (done && await mine.Where(saved => saved.ChangedUtc == row.ChangedUtc).ExecuteDeleteAsync(ct) > 0) return;
        var applied = wanted is null ? null : PortalJson.Encode(wanted);
        await mine.ExecuteUpdateAsync(set => set.SetProperty(saved => saved.Applied, applied).SetProperty(saved => saved.Error, (string?)null)
            .SetProperty(saved => saved.StartedUtc, (DateTime?)null), ct);
    }
}
