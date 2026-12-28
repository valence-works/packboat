using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

public interface IRunnerClient
{
    Task<RunnerReply> CreateOrGetAsync(OperationInput input, CancellationToken ct);
    Task<RunnerReply> GetAsync(Operation operation, CancellationToken ct);
}

internal sealed class MonitoringRunnerClient(HttpClient client)
{
    public async Task<RelayConnectionObservation> ConnectionAsync(MonitoringPlan plan, bool apply, CancellationToken ct)
    {
        var path = $"berths/{plan.Organization}/{plan.Endpoint.Slot}/monitoring/connections/relay/{(apply ? "advance" : "inspect")}";
        using var response = await client.PostAsJsonAsync(path, plan, PortalJson.Options, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RelayConnectionObservation>(PortalJson.Options, ct)
            ?? throw new InvalidDataException("The runner returned no connection observation.");
    }

    public async Task<ActionObservation> MonitoringAsync(MonitoringPlan plan, string action, bool apply, CancellationToken ct, string? recordReceipt = null)
    {
        var route = $"berths/{plan.Organization}/{plan.Endpoint.Slot}/monitoring/{action}/{(apply ? "apply" : "inspect")}";
        if (recordReceipt != null) route += "?recordReceipt=" + Uri.EscapeDataString(recordReceipt);
        using var response = await client.PostAsJsonAsync(route, plan, PortalJson.Options, ct);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ActionObservation>(PortalJson.Options, ct)
            ?? throw new InvalidDataException("The runner returned no action observation.");
    }

}

public sealed class RunnerClient(HttpClient client, PlanFeedGrants grants) : IRunnerClient
{
    private static string Job(Guid org, Guid project, Guid op) => $"jobs/{org}/{project}/{op}";

    public async Task<RunnerReply> CreateOrGetAsync(OperationInput input, CancellationToken ct)
    {
        using var response = await client.PutAsJsonAsync(
            Job(input.OrganizationId, input.ProjectId, input.OperationId), grants.Attach(input), PortalJson.Options, ct);
        response.EnsureSuccessStatusCode();
        return await ReadAsync(response, ct);
    }

    public async Task<RunnerReply> GetAsync(Operation op, CancellationToken ct)
    {
        using var response = await client.GetAsync(Job(op.OrganizationId, op.ProjectId, op.Id), ct);
        response.EnsureSuccessStatusCode();
        return await ReadAsync(response, ct);
    }

    private static async Task<RunnerReply> ReadAsync(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadFromJsonAsync<RunnerReply>(PortalJson.Options, ct)
        ?? throw new InvalidDataException("The runner returned no result.");
}

public sealed class DispatchFailpoint(string? marker)
{
    public async Task AfterAcceptanceAsync(OperationKind kind, RunnerReply reply, CancellationToken ct)
    {
        if (marker is null || kind != OperationKind.Build) return;
        await File.WriteAllTextAsync(marker, reply.ExecutionId, ct);
        await Task.Delay(Timeout.Infinite, ct);
    }
}

public static class DispatchOperationHandler
{
    // An old operation shouldn't suddenly publish something when the worker or the runner comes back. RunnerReconciliation ends it.
    internal static readonly TimeSpan Patience = TimeSpan.FromHours(2);

    public static async Task Handle(DispatchOperation request, PortalDb db, IRunnerClient runner, DispatchFailpoint failpoint,
        CancellationToken ct)
    {
        var op = await db.Operations.AsNoTracking().SingleOrDefaultAsync(x => x.OrganizationId == request.OrganizationId &&
            x.ProjectId == request.ProjectId && x.Id == request.OperationId, ct);
        if (op?.Status != OperationStatus.Queued || DateTime.UtcNow - op.CreatedUtc > Patience) return;

        var input = PortalJson.Decode<OperationInput>(op.InputJson);
        if (input.OrganizationId != op.OrganizationId || input.ProjectId != op.ProjectId || input.OperationId != op.Id)
            throw new InvalidDataException("Operation inputs do not match their tenant scope.");

        var result = await runner.CreateOrGetAsync(input, ct);
        await failpoint.AfterAcceptanceAsync(op.Kind, result, ct);
        await db.Operations
            .Where(x => x.OrganizationId == op.OrganizationId && x.ProjectId == op.ProjectId &&
                x.Id == op.Id && x.Status == OperationStatus.Queued)
            .ExecuteUpdateAsync(set => set
                .SetProperty(x => x.ExternalExecutionId, result.ExecutionId)
                .SetProperty(x => x.Status, OperationStatus.Submitted), ct);
    }
}
