using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalMonitoring
{
    private sealed record BindingSnapshot(string Relay, string Monitor, string Sandbox, Guid Generation);
    private const string ReadGeneration = "print(open('/run/packboat/generation', encoding='ascii').read())";
    private const string ReadSample = """
        import json, sqlite3
        with sqlite3.connect('file:/history/history.db?mode=ro', uri=True) as db:
            print(json.dumps(db.execute('SELECT observed,status,binding FROM samples ORDER BY id DESC LIMIT 1').fetchone()))
        """;

    private async Task<BoundEndpointObservation> BoundSampleAsync(MonitoringPlan plan, CancellationToken ct)
    {
        if (!MonitoringContract.HasBindingSamples(plan.Template)) return new("Unavailable");
        var application = await ApplicationAsync(plan.Organization, plan.Endpoint.Slot, ct);
        if (!SameApplication(application, plan)) return new("Unknown");
        if (application.Run!.Status == "Stopped") return new("ExpectedStop", DateTimeOffset.UtcNow);
        if (application.Run.Status != "Running") return new("Unknown");
        var before = await BindingAsync(plan, ct);
        if (before == null) return new("Unknown");

        var value = await DockerCli.RunAsync(["exec", before.Monitor, "python", "-IBc", ReadSample], ct);
        if (!value.Success) return new("Unavailable");
        using var sample = JsonDocument.Parse(value.Out);
        var row = sample.RootElement;
        if (row.ValueKind != JsonValueKind.Array || !row[0].TryGetDateTimeOffset(out var observed) ||
            !row[1].TryGetInt32(out var status) || status is < 100 or > 599 ||
            row[2].ValueKind != JsonValueKind.String || !Guid.TryParseExact(row[2].GetString(), "N", out var generation) ||
            generation != before.Generation)
            return new("Unknown");

        // A retained response can arrive after the next relay starts. Its generation travels
        // with the response, and both reads must still identify the same active binding.
        application = await ApplicationAsync(plan.Organization, plan.Endpoint.Slot, ct);
        if (!SameApplication(application, plan) || application.Run?.Status != "Running" || await BindingAsync(plan, ct) != before)
            return new("Unknown");
        var now = DateTimeOffset.UtcNow;
        if (observed > now) return new("Unknown");
        var state = observed < now - MonitoringContract.BindingSampleLifetime ? "Stale" : status is >= 200 and < 300 ? "Responding" : "Degraded";
        return new(state, observed, status, before.Monitor, before.Relay);
    }

    private async Task<BindingSnapshot?> BindingAsync(MonitoringPlan plan, CancellationToken ct)
    {
        var relay = await ClaimAsync(plan, "connect", ct);
        if (relay is not { Receipt: { } relayId, Sandbox: { } sandbox, PendingSandbox: null } ||
            await InspectAsync(plan, "connect", relay, ct) is not { State: "Succeeded" })
            return null;
        var monitor = await ClaimAsync(plan, "monitor", ct);
        if (monitor is not { Receipt: { } monitorId } || await InspectAsync(plan, "monitor", monitor, ct) is not { State: "Succeeded" })
            return null;
        var generation = await DockerCli.RunAsync(["exec", relayId, "python", "-IBc", ReadGeneration], ct);
        return generation.Success && Guid.TryParseExact(generation.Out.Trim(), "N", out var id) &&
            await SandboxAsync(plan.Endpoint.RuntimeRevision, ct) == sandbox
            ? new(relayId, monitorId, sandbox, id) : null;
    }
}
