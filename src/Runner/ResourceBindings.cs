using System.Security.Cryptography;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalBerths
{
    private async Task ConfigureResourceAsync(Guid org, ContainerApplication app, string service, ResourceBinding? binding,
        string? password, CancellationToken ct)
    {
        var member = app.Members.Single(m => m.Service == service);
        var adapter = providers.SingleOrDefault(p => p.Kind == member.ResourceKind);
        var run = await ReadAsync(org, Guid.Empty, ct, serviceName: service);
        if (adapter is null || run is not { Status: "Running" } || run.Launch != member.Launch)
            throw new InvalidOperationException($"Restore the original {service} resource and try again.");
        await adapter.ConfigureAsync(run, binding, password, ct);
    }

    // No settings or passwords are journaled. The receipt revision is the commit point.
    private sealed record PendingBinding(BerthRun Previous, BerthRun Candidate, ApplicationConnection Before,
        ApplicationConnection After, Guid Revision);
    private string PendingFile(Guid org, Guid id) => ReceiptFile(org, id) + ".binding";

    public async Task<ApplicationReceipt?> ChangeBindingAsync(Guid org, BindingChange change, CancellationToken ct)
    {
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var apps = Groups(org).ToArray();
            if (applicationJobs.ContainsKey(org) || !ResourceBinding.ValidScope(change.Scope) ||
                apps.SingleOrDefault(g => g.Application.Id == change.AppId) is not { Phase: "Active", Application: var app } ||
                app.Revision != change.Revision || change.NextLaunch == Guid.Empty || change.NextRevision == Guid.Empty ||
                change.Credential == Guid.Empty || change.NextRevision == app.Revision ||
                app.Connections?.SingleOrDefault(e => e.Consumer == change.Consumer && e.Binding is not null) is not { Binding: { } binding } edge)
                return null;
            var member = app.Members.Single(m => m.Service == change.Consumer);
            var resource = app.Members.Single(m => m.Service == edge.Provider);
            var berth = Get(org, Guid.Empty, member.Service);
            if (binding.GrantId is not null || !member.Owned || member.ReadinessPath is null || member.Launch.Source!.Container!.Volume is not null ||
                BindingChange.Fingerprint(apps.Select(a => a.Application), resource.Launch.Id) != change.Impact ||
                apps.Any(g => g.Application.Id != app.Id && g.Application.Members.Any(m => m.Launch == member.Launch)) ||
                (await ServicesAsync(org, ct)).Any(s => s.Occupied && s.Dependencies?.Contains(member.Service) == true) ||
                !await AvailableAsync(org, member.Launch.Source.Container.Dependency, ct) || berth.Active ||
                await ReadAsync(org, Guid.Empty, ct, serviceName: member.Service) is not { Status: "Running", ContainerId: not null } run ||
                run.Launch != member.Launch || berth.FindLaunch(change.NextLaunch) is not null) return null;
            var next = member.Launch with { Id = change.NextLaunch };
            var candidate = new BerthRun(next, run.Image, "Creating", ContainerName: berth.Name(next));
            if (binding.Resolve(resource) is not { } current) return null;
            var after = edge with { Binding = current.Rebind(change.Scope, change.Credential) };
            var pending = new PendingBinding(run, candidate, edge, after, change.NextRevision);
            var file = PendingFile(org, app.Id);
            File.WriteAllText(file + ".tmp", PortalJson.Encode(pending));
            File.Move(file + ".tmp", file, true);
            return BeginBinding(org, app, pending, false);
        }
        finally { gate.Release(); }
    }

    public async Task<ApplicationReceipt?> RecoverBindingAsync(Guid org, Guid id, CancellationToken ct)
    {
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (applicationJobs.ContainsKey(org) || !File.Exists(PendingFile(org, id)) ||
                Groups(org).SingleOrDefault(g => g.Application.Id == id) is not { Phase: "Changing" or "Recovery", Application: var app })
                return null;
            var pending = PortalJson.Decode<PendingBinding>(File.ReadAllText(PendingFile(org, id)));
            return BeginBinding(org, app, pending, true);
        }
        finally { gate.Release(); }
    }

    private ApplicationReceipt BeginBinding(Guid org, ContainerApplication app, PendingBinding pending, bool recover)
    {
        applicationJobs[org] = app;
        try
        {
            var receipt = SaveGroup(org, app, "Changing");
            _ = ExecuteBindingAsync(org, app, pending, recover);
            return receipt;
        }
        catch { applicationJobs.TryRemove(org, out _); throw; }
    }

    private async Task ExecuteBindingAsync(Guid org, ContainerApplication app, PendingBinding pending, bool recover)
    {
        var berth = Get(org, Guid.Empty, pending.Before.Consumer);
        try
        {
            if (!recover)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                try
                {
                    var candidate = await ReplaceConsumerAsync(org, berth, app, pending, timeout.Token);
                    var next = app with { Revision = pending.Revision,
                        Members = app.Members.Select(m => m.Service == pending.Before.Consumer
                            ? m with { Launch = candidate.Launch, Create = true } : m with { Create = false }).ToArray(),
                        Connections = app.Connections!.Select(e => e == pending.Before ? pending.After : e).ToArray() };
                    if (!next.IsOrdered()) throw new InvalidOperationException();
                    SaveGroup(org, next, "Changing");
                    app = next;
                }
                catch (Exception ex)
                {
                    logger.LogWarning("Restoring application {Id} after a binding change failed ({Error})", app.Id, ex.GetType().Name);
                }
            }

            // This cleanup is idempotent on either side of the commit, including after a runner restart.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            var ct = cleanup.Token;
            var committed = app.Revision == pending.Revision;
            var keep = committed ? pending.Candidate : pending.Previous;
            var discard = committed ? pending.Previous : pending.Candidate;
            var revoke = committed ? pending.Before : pending.After;
            if (await InspectAsync(berth, discard, ct) is { ContainerId: { } unused })
                await DockerCli.RequireAsync(["container", "rm", "--force", "--volumes", unused], "Could not retire the previous container.", ct);
            var retained = await InspectAsync(berth, keep, ct) ?? throw new InvalidOperationException();
            if (retained.Status != "Running")
                await DockerCli.RequireAsync(["container", "start", retained.ContainerId!], "Could not restart the consumer.", ct);
            var restored = await InspectAsync(berth, retained, ct) ?? throw new InvalidOperationException();
            await berth.Gate.WaitAsync(ct);
            try
            {
                if (committed) berth.Archive(pending.Previous with { Status = "Removed", ContainerId = null, HostPort = null });
                berth.Save(restored);
            }
            finally { berth.Gate.Release(); }
            await ConfigureResourceAsync(org, app, revoke.Provider, revoke.Binding, null, ct);
            SaveGroup(org, app, "Active", committed ? null : "The change did not complete. The previous container and binding were restored.");
            File.Delete(PendingFile(org, app.Id));
        }
        catch (Exception ex)
        {
            logger.LogWarning("Application {Id} requires binding recovery ({Error})", app.Id, ex.GetType().Name);
            SaveGroup(org, app, "Recovery", "Check the database and local Docker, then retry recovery to finish cleaning up the change.");
        }
        finally { applicationJobs.TryRemove(org, out _); }
    }

    private async Task<BerthRun> ReplaceConsumerAsync(Guid org, Berth berth, ContainerApplication app, PendingBinding pending, CancellationToken ct)
    {
        var edge = pending.After;
        var member = app.Members.Single(m => m.Service == edge.Consumer);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var values = edge.Binding!.Variables(edge.Provider, password).ToDictionary(v => v.Name, v => v.Value);
        return await ReplaceSettingsAsync(org, berth, member, pending.Previous, pending.Candidate, values, ct,
            () => ConfigureResourceAsync(org, app, edge.Provider, edge.Binding, password, ct));
    }

    private async Task<BerthRun> ReplaceSettingsAsync(Guid org, Berth berth, ApplicationMember member,
        BerthRun previous, BerthRun next, Dictionary<string, string> values, CancellationToken ct, Func<Task>? prepare = null,
        int? reviewedRevision = null, bool replaceStopped = false, Func<Task>? authorize = null)
    {
        var settings = next.Launch.Source!.Container!;
        // Reuse only explicitly reviewed settings from this exact consumer, on the same immutable
        // image. Keep unrelated image defaults and the old database credentials out of the copy.
        var keys = (settings.Variables + ", " + settings.Secrets).Split(", ", StringSplitOptions.RemoveEmptyEntries);
        var before = await InspectAsync(berth, previous, ct, reuseSettings: config =>
        {
            foreach (var item in config.GetProperty("Env").EnumerateArray())
            {
                var pair = item.GetString()!.Split('=', 2);
                if (pair.Length == 2 && keys.Contains(pair[0])) values.TryAdd(pair[0], pair[1]);
            }
        });
        if (before is null || before.Status != "Running" && !(replaceStopped && before.Status is "Stopped" or "Exited") ||
            values.Count != keys.Length || keys.Any(k => !values.ContainsKey(k)))
            throw new InvalidOperationException();
        if (prepare is not null) await prepare();
        var network = await ServiceNetworkAsync(org, ct);
        List<string> create = ["container", "create", "--pull", "never", "--name", next.ContainerName!,
            "--label", $"io.packboat.launch={next.Launch.Id:D}", "--cap-drop", "ALL", "--security-opt", "no-new-privileges",
            "--publish", $"127.0.0.1::{next.Launch.ContainerPort}", "--network", network, "--network-alias", member.Service,
            "--restart", settings.Restart];
        if (environmentId is { } id) create.AddRange(["--label", $"io.packboat.environment={id:D}"]);
        if (settings.User is not null) create.AddRange(["--user", settings.User]);
        using (reviewedRevision.HasValue ? await DeliveryAsync(org, ct) : null)
        {
            if (reviewedRevision.HasValue && Store(org).Catalog.Revision != reviewedRevision) throw new InvalidOperationException();
            if (authorize is not null) await authorize();
            var created = await DockerCli.CreateWithEnvironmentAsync(create, next.Image, null, values.Select(v => $"{v.Key}={v.Value}"), ct);
            next = next with { ContainerId = created.Out.Trim() };
            if (before.Status == "Running")
                await DockerCli.RequireAsync(["container", "stop", before.ContainerId!], "Could not stop the consumer.", ct);
            await DockerCli.RequireAsync(["container", "start", next.ContainerId], "Could not start the replacement.", ct);
        }
        for (var attempt = 0; attempt < 30; attempt++)
        {
            var observed = await InspectAsync(berth, next, ct);
            if (observed?.Status != "Running") break;
            if (await ObserveHttpAsync(member, observed.HostPort, ct) == "Passed") return observed;
            await Task.Delay(500, ct);
        }
        throw new InvalidOperationException("The replacement failed its readiness check.");
    }
}
