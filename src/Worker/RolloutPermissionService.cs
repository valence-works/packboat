using System.Net;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

// Only registered for the local development runner. The runner has no access to the portal database.
internal sealed class RolloutPermissionService(IHttpClientFactory clients, IServiceScopeFactory scopes,
    ILogger<RolloutPermissionService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var client = clients.CreateClient(nameof(RolloutPermissionService));
                using var response = await client.GetAsync("rollout-permissions", ct);
                if (response.StatusCode == HttpStatusCode.NoContent) continue;
                response.EnsureSuccessStatusCode();
                var check = await response.Content.ReadFromJsonAsync<RolloutCheck>(cancellationToken:ct)
                    ?? throw new InvalidDataException();
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
                var actor = check.Approval;
                var target = actor.Destination;
                var allowed = !target.FirstUse && await db.Memberships.AsNoTracking().Allowed(Permission.InfrastructureManage).AnyAsync(m =>
                    m.OrganizationId == check.Organization && m.Id == actor.Membership &&
                    m.Revision == actor.Revision && m.OwnerGeneration == actor.Generation &&
                    db.ServiceEnvironments.Any(e => e.OrganizationId == check.Organization && e.Id == target.Id &&
                        e.Revision == target.Revision && e.Name == target.Name && e.ExecutionTargetId == target.Engine), ct);
                using var reply = await client.PostAsJsonAsync("rollout-permissions", new RolloutAnswer(check, allowed), ct);
                if (reply.StatusCode != HttpStatusCode.Conflict) reply.EnsureSuccessStatusCode();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogDebug("Local rollout approval unavailable ({Reason}).", ex.GetType().Name);
                await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            }
        }
    }
}
