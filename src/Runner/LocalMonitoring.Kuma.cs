using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalMonitoring
{
    private sealed record KumaRow(int Id, string Name, string? Description, string Type, string Url, string Method,
        int Interval, int Maxretries, int Maxredirects, string Codes, int Active, string? Auth, int HasHeaders,
        int HasBody, int UpsideDown, int? ProxyId, int? Parent, int Notifications, string? State, DateTimeOffset? ObservedAt);
    private sealed record KumaDatabase(KumaRow[]? Rows, bool Uninitialized);

    private async Task<Claim?> ClaimAsync(MonitoringPlan plan, string key, CancellationToken ct)
    {
        var path = Marker(plan, key);
        return File.Exists(path) ? PortalJson.Decode<Claim>(await File.ReadAllTextAsync(path, ct)) : null;
    }

    private static string ResourceImage(MonitoringPlan plan, string key) =>
        plan.DashboardCheck != null && key is ("bridge" or "connect")
            ? MonitoringContract.Release(plan.Target.Platform, MonitoringContract.HistoryId, "1.0.0")!.Image : plan.Template.Image;

    private static bool HasMount(JsonElement container, string name, string destination, bool writable) =>
        container.GetProperty("Mounts").EnumerateArray().Any(mount => mount.GetProperty("Type").GetString() == "volume" &&
            mount.GetProperty("Name").GetString() == name && mount.GetProperty("Destination").GetString() == destination &&
            mount.GetProperty("RW").GetBoolean() == writable);

    /// <summary>
    /// Kuma keeps its database locked while it sets itself up. On a slow disk that takes longer than one question waits, so ask again
    /// for as long as Kuma started less than 30 seconds ago. The worker gives up after 75 seconds.
    /// </summary>
    internal static async Task<DockerOutput> AskNewKumaAsync(string container, TimeSpan pause, CancellationToken ct)
    {
        while (true)
        {
            var answer = await AskKumaAsync(container, ct);
            if (answer.Success) return answer;
            var started = await DockerCli.RunAsync(["container", "inspect", "--format", "{{.State.StartedAt}}", container], ct);
            if (!DateTimeOffset.TryParse(started.Out.Trim(), System.Globalization.CultureInfo.InvariantCulture, out var since) ||
                DateTimeOffset.UtcNow - since > TimeSpan.FromSeconds(30)) return answer;
            await Task.Delay(pause, ct);
        }
    }

    private static Task<DockerOutput> AskKumaAsync(string container, CancellationToken ct) =>
        DockerCli.RunAsync(["exec", container, "node", "-e", MonitoringContract.KumaObservation], ct);

    private async Task<(string State, string? ProviderId, KumaRow? Row)> ReadKumaAsync(MonitoringPlan plan, bool mayStart, CancellationToken ct)
    {
        var monitor = await ClaimAsync(plan, "monitor", ct);
        if (monitor == null) return ("Absent", null, null);
        foreach (var key in new[] { "history", "monitor", "bridge" })
        {
            var claim = key == "monitor" ? monitor : await ClaimAsync(plan, key, ct);
            if (claim == null || claim.Receipt == null ||
                (await InspectAsync(plan, key, claim, ct)).State != "Succeeded")
                return ("Conflict", null, null);
        }

        var query = mayStart ? await AskNewKumaAsync(monitor.Receipt!, TimeSpan.FromSeconds(1), ct) : await AskKumaAsync(monitor.Receipt!, ct);
        if (!query.Success) return ("Unknown", null, null);
        var database = PortalJson.Decode<KumaDatabase>(query.Out.Trim());
        if (database.Uninitialized || database.Rows == null || database.Rows.Length == 0) return ("AwaitingSetup", null, null);
        var expected = plan.DashboardCheck!;
        if (database.Rows is not [var row] || row.Id <= 0 ||
            row.Name != expected.Name || row.Description != expected.Description || row.Type != "http" ||
            row.Url != expected.Url || row.Method != expected.Method || row.Interval != expected.IntervalSeconds ||
            row.Maxretries != expected.Retries || row.Maxredirects != expected.Redirects ||
            row.Codes != PortalJson.Encode(new[] { expected.StatusCodes }) || row.Active != 1 ||
            row.Auth is not (null or "" or "none") || row.ProxyId is not (null or 0) ||
            row.HasHeaders != 0 || row.HasBody != 0 || row.UpsideDown != 0 || row.Parent != null || row.Notifications != 0)
            return ("Conflict", null, null);
        return ("Succeeded", monitor.Receipt + ":" + row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), row);
    }

    private async Task<ActionObservation> InspectKumaCheckAsync(MonitoringPlan plan, CancellationToken ct)
    {
        var (state, providerId, _) = await ReadKumaAsync(plan, mayStart: true, ct);
        return state switch
        {
            "AwaitingSetup" => new(state, Detail: "Save the reviewed HTTP check in the Kuma dashboard, then verify it here."),
            "Conflict" => new(state, Detail: "The Kuma instance, storage or check differs from the review. Inspect the existing configuration."),
            _ => new(state, providerId)
        };
    }
}
