using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalMonitoring
{
    private static bool SameApplication(LocalApplication current, MonitoringPlan plan) =>
        current.Target == plan.Target && current.Run is { } run && run.ContainerId == plan.Endpoint.RuntimeRevision &&
        run.Launch.Id == plan.Endpoint.Launch && run.Image == plan.Endpoint.Digest && run.Launch.ContainerPort == plan.Endpoint.Port &&
        current.Endpoints.Contains(plan.Endpoint.Path);

    private async Task<IResult> RelayConnectionAsync(MonitoringPlan plan, bool apply, CancellationToken ct)
    {
        var marker = Marker(plan, "connect");
        if (!File.Exists(marker)) return Results.Ok(new RelayConnectionObservation("NeedsReview"));
        // Reading never acquires or creates a file. Competing writers must use the same local resource lock.
        using var guard = apply ? new FileStream(marker + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None) : null;
        var claim = PortalJson.Decode<Claim>(await File.ReadAllTextAsync(marker, ct));
        IResult Report(string state) => Results.Ok(new RelayConnectionObservation(state, claim.Receipt,
            claim.ReconnectedUtc != null && claim.Sandbox != null ? MonitoringContract.Fingerprint(claim.Sandbox) : null, claim.ReconnectedUtc));

        var app = await ApplicationAsync(plan.Organization, plan.Endpoint.Slot, ct);
        if (!SameApplication(app, plan)) return Report("NeedsReview");
        if (app.Run!.Status != "Running") return Report("ApplicationStopped");
        var sandbox = await SandboxAsync(plan.Endpoint.RuntimeRevision, ct);
        if (sandbox == null) return Report("Unknown");
        if (claim.Receipt == null || claim.Sandbox == null) return Report("NeedsReview");
        var relay = await InspectAsync(plan, "connect", claim, ct, reconnecting: claim.PendingSandbox != null);
        if (relay.State is not ("Succeeded" or "Stopped") || relay.ProviderId != claim.Receipt) return Report("NeedsReview");
        if (claim.PendingSandbox == null && sandbox == claim.Sandbox) return Report("Bound");
        if (!apply) return Report("ReconnectRequired");
        // The socket, monitor and history remain owned by this plan throughout the repair.
        foreach (var key in new[] { "binding", "history", "monitor" })
        {
            var path = Marker(plan, key);
            if (!File.Exists(path)) return Report("NeedsReview");
            var dependency = PortalJson.Decode<Claim>(await File.ReadAllTextAsync(path, ct));
            var state = await InspectAsync(plan, key, dependency, ct);
            if (state.State != "Succeeded" || state.ProviderId != dependency.Receipt) return Report("NeedsReview");
        }

        var started = await StartedAsync(claim.Receipt, ct);
        if (claim.PendingSandbox != sandbox)
        {
            claim = claim with { PendingSandbox = sandbox, PreviousStart = started };
            Save(marker, claim, true);
        }
        // A crash after stop can resume at start. A crash after start observes the new start time
        // and records the existing attachment without cycling the relay again.
        if (relay.State == "Succeeded" && started == claim.PreviousStart)
        {
            await DockerCli.RequireAsync(["container", "stop", "--time", "2", claim.Receipt], "Docker did not acknowledge stopping the owned relay.", ct);
            // Starting the relay is a separate dispatch with a fresh placement and owner check.
            return Report("RestartPending");
        }
        if (relay.State == "Stopped")
        {
            var current = await ApplicationAsync(plan.Organization, plan.Endpoint.Slot, ct);
            if (!SameApplication(current, plan)) return Report("NeedsReview");
            if (current.Run!.Status != "Running") return Report("ApplicationStopped");
            if (await SandboxAsync(plan.Endpoint.RuntimeRevision, ct) != sandbox) return Report("ReconnectRequired");
            await DockerCli.RequireAsync(["container", "start", claim.Receipt], "Docker did not acknowledge starting the owned relay.", ct);
            relay = await InspectAsync(plan, "connect", claim, ct);
        }
        if (relay.State != "Succeeded" || relay.ProviderId != claim.Receipt || await StartedAsync(claim.Receipt, ct) == claim.PreviousStart)
            return Report("Unknown");
        var latest = await ApplicationAsync(plan.Organization, plan.Endpoint.Slot, ct);
        if (!SameApplication(latest, plan)) return Report("NeedsReview");
        if (latest.Run!.Status != "Running") return Report("ApplicationStopped");
        if (await SandboxAsync(plan.Endpoint.RuntimeRevision, ct) != sandbox) return Report("ReconnectRequired");
        claim = claim with { Sandbox = sandbox, PendingSandbox = null, PreviousStart = null, ReconnectedUtc = DateTime.UtcNow };
        Save(marker, claim, true);
        return Report("Bound");
    }

    private static async Task<string> StartedAsync(string relay, CancellationToken ct) =>
        (await DockerCli.RequireAsync(["container", "inspect", "--format", "{{.State.StartedAt}}", relay],
            "Cannot verify the relay start time.", ct)).Out.Trim();
}
