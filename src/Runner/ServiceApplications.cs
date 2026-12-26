using System.Collections.Concurrent;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalBerths
{
    // The local runner already owns service journals. A group references exact launches, never just DNS labels.
    private readonly ConcurrentDictionary<Guid, ContainerApplication> applicationJobs = new();
    private string ApplicationDir(Guid org) => Path.Combine(RuntimeDirectory(org), "service-applications");
    private string ReceiptFile(Guid org, Guid id) => Path.Combine(ApplicationDir(org), $"{id:N}.json");

    private static ApplicationReceipt Receipt(string file)
    {
        using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
        var receipt = PortalJson.Decode<ApplicationReceipt>(reader.ReadToEnd());
        if (receipt.Phase == "Removed") return receipt;
        return receipt.Application.ResolveAllocations() is { } app ? receipt with { Application = app } :
            receipt with { Phase = "Needs review", Error = "Database ownership is unclear. Check the original launch and volume before making changes." };
    }

    private IEnumerable<ApplicationReceipt> Groups(Guid org)
    {
        var dir = ApplicationDir(org);
        if (!Directory.Exists(dir)) yield break;
        var receipts = Directory.EnumerateFiles(dir, "*.json").Select(Receipt).Where(r => r.Phase != "Removed").ToArray();
        var owners = receipts.SelectMany(r => r.Application.Members.Where(m => m.Owned && m.ResourceKind is not null)
            .Select(m => (Server: m, Owner: r.Application))).ToLookup(entry => entry.Server.Launch.Id);
        foreach (var receipt in receipts)
        {
            var app = receipt.Application;
            var ambiguous = (app.Connections ?? []).Where(e => e.Binding is not null).Any(edge =>
                app.Members.Where(m => m.Service == edge.Provider).ToArray() is not [var server] ||
                owners[server.Launch.Id].ToArray() is not [var entry] ||
                entry.Server.Launch != server.Launch || entry.Server.ResourceKind != server.ResourceKind ||
                (server.Owned ? entry.Owner.Id != app.Id : !entry.Owner.ResourceOnly));
            yield return ambiguous ? receipt with { Phase = "Needs review",
                Error = "Check which application owns this database server before making changes." } : receipt;
        }
    }

    internal ApplicationReceipt SaveGroup(Guid org, ContainerApplication app, string phase, string? error = null)
    {
        Directory.CreateDirectory(ApplicationDir(org));
        var file = ReceiptFile(org, app.Id);
        var receipt = new ApplicationReceipt(app, phase, error);
        File.WriteAllText(file + ".tmp", PortalJson.Encode(receipt));
        File.Move(file + ".tmp", file, true);
        return receipt;
    }

    public async Task<List<ApplicationObservation>> ObserveGroupsAsync(Guid org, CancellationToken ct)
    {
        var result = new List<ApplicationObservation>();
        var grants = Grants(org);
        var connections = environmentId.HasValue ? Store(org).Catalog.Connections : null;
        foreach (var saved in Groups(org).OrderBy(item => item.Application.Name))
        {
            var app = saved.Application;
            var receipt = saved;
            if (saved.Phase is "Deploying" or "Removing" && applicationJobs.GetValueOrDefault(org)?.Id != app.Id)
            {
                // A job can finish while we inspect another application. It saves the final
                // receipt before releasing its reservation, so check the journal again.
                receipt = Receipt(ReceiptFile(org, app.Id));
                if (receipt.Phase == "Removed") continue;
                if (receipt.Phase is "Deploying" or "Removing" && applicationJobs.GetValueOrDefault(org)?.Id != app.Id)
                    receipt = receipt with { Phase = "Failed", Error = "The runner stopped during this operation. Inspect the services before removing or ungrouping." };
            }
            if (receipt.Phase == "Changing" && !applicationJobs.ContainsKey(org))
                receipt = Receipt(ReceiptFile(org, app.Id));
            if (receipt.Phase == "Changing" && !applicationJobs.ContainsKey(org))
                receipt = receipt with { Phase = "Recovery", Error = "A binding change was interrupted. Recover it before making other changes." };
            app = receipt.Application;
            var states = new List<string>();
            var ports = new List<int?>();
            var probes = new List<Task<string?>>();
            foreach (var member in app.Members)
            {
                var run = await ReadAsync(org, Guid.Empty, ct, serviceName: member.Service);
                var matches = run?.Launch.Id == member.Launch.Id;
                states.Add(matches ? run!.Status : run?.ContainerId != null ? "Replaced" : "Missing");
                var port = matches && run!.Status == "Running" ? run.HostPort : null;
                ports.Add(port);
                probes.Add(ObserveHttpAsync(member, port, ct));
            }
            var checks = await Task.WhenAll(probes);
            var status = receipt.Phase;
            if (status == "Active")
                status = !states.All(s => s == "Running") || checks.Contains("Failed") ? "Degraded" :
                    checks.Contains("Passed") ? "Ready" : "Running";
            if (receipt.Phase == "Active" && !AllowsGrants(org, app, grants))
            {
                status = "Degraded";
                receipt = receipt with { Error = "Read-only access has ended or is being revoked. Check Resources before redeploying." };
            }
            if (receipt.Phase == "Active" && app.SecretLinks is { Length: >0 } links)
            {
                var store = Store(org);
                var affected = links.Where(l => Invalidated(store, l)).Select(l => l.Service).Distinct().ToArray();
                if (affected.Length != 0)
                {
                    status = "Degraded";
                    receipt = receipt with { Error = $"Credential revoked at issuer for {string.Join(", ", affected)}. Review a replacement in Shared secrets." };
                }
            }
            var hosts = connections?.Values.SelectMany(s => s.Choices.Where(c => c.Slot.Application == app.Id)
                .Select(c => (c.Slot.Service, Host:s.Resolve(c)))).ToDictionary(x => x.Service, x => x.Host);
            result.Add(new(receipt, status, states.ToArray(), ports.LastOrDefault(), ports.ToArray(), checks, hosts));
        }
        return result;
    }

    public async Task<ApplicationReceipt?> StartGroupAsync(Guid org, ApplicationRequest request, CancellationToken ct)
    {
        var app = request.Application;
        if (app is null || app.Environment?.Id != environmentId || app.Environment?.Engine != environmentEngine ||
            environmentId.HasValue && ((!app.ResourceOnly && app.Definition is null) ||
                app.Members.Any(m => !m.Create && (m.ResourceKind is null || m.Owned))) ||
            !app.IsOrdered() || request.Starts is null ||
            !request.Starts.Select(r => r.Launch).SequenceEqual(app.Members.Where(m => m.Create).Select(m => m.Launch)) ||
            request.Starts.Any(r => !Accepts(org, Guid.Empty, r))) return null;

        var id = app.Id;
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (SettingsPending(org)) return null;
            var active = Groups(org).ToArray();
            if (!AllowsGrants(org, app, Grants(org))) return null;
            var previous = active.SingleOrDefault(g => g.Application.Id == id);
            if (previous is null && File.Exists(ReceiptFile(org, id))) return null;
            if (previous?.Phase == "Needs review") return null;
            if (previous is not null && previous.Application.Revision == app.Revision) return previous;
            if (previous?.Application.Revision != request.PreviousRevision) return null;
            if (previous is not null)
            {
                var original = previous.Application;
                if (original.ResourceOnly || previous.Phase != "Active" || original.Name != app.Name || original.Members.Length >= app.Members.Length ||
                    !original.Members.Select(m => m with { Create = false }).SequenceEqual(app.Members.Take(original.Members.Length)) ||
                    !(original.Connections ?? []).SequenceEqual((app.Connections ?? []).Where(e => original.Members.Any(m => m.Service == e.Consumer))))
                    return null;
            }
            var groups = active.Where(g => g.Application.Id != id).ToArray();
            if (environmentId.HasValue)
            {
                var known = groups.Select(g => g.Application).ToArray();
                var aliases = known.Where(a => a.ResourceOnly).Select(a => a.Members.Single())
                    .Select(m => ConnectionEndpoint.Alias(m.Service, m.Launch.Id)).ToHashSet();
                if (app.Members.Any(m => m.Create && aliases.Contains(m.Service))) return null;
                if (app.ResourceOnly)
                {
                    var alias = ConnectionEndpoint.Alias(app.Members[0].Service, app.Members[0].Launch.Id);
                    if (aliases.Contains(alias) || known.Any(a => a.Members.Any(m => m.Service == alias))) return null;
                }
            }
            if (applicationJobs.ContainsKey(org) || groups.Any(g => g.Application.Name.Equals(app.Name, StringComparison.OrdinalIgnoreCase))) return null;
            foreach (var member in app.Members)
            {
                var run = await ReadAsync(org, Guid.Empty, ct, serviceName: member.Service);
                if (!member.Create)
                {
                    if (run?.Status != "Running" || run.Launch != member.Launch) return null;
                    if (member.ResourceKind is not null &&
                        !groups.Any(g => g.Phase == "Active" && g.Application.ResourceOnly &&
                            g.Application.Members[0].Launch == member.Launch && !member.Owned) &&
                        previous?.Application.Members.Any(m => m.Launch == member.Launch) != true) return null;
                    if (member.Owned && groups.SelectMany(g => g.Application.Members).Any(m => m.Owned && m.Launch == member.Launch)) return null;
                    continue;
                }
                if (!member.Owned || run?.ContainerId is not null || run?.Launch.Id == member.Launch.Id ||
                    Get(org, Guid.Empty, member.Service).Active) return null;
                if (member.Launch.Source!.Container!.Volume is { } volume)
                {
                    if (InUse(org, volume.Name, member.Service)) return null;
                    var storage = await ClaimedVolume.ForContainer(paths, volume.Name, environmentId).ObserveAsync(org, ct);
                    if (storage.State != volume.State || storage.VolumeId is { } previousId && previousId != volume.Id) return null;
                }
            }
            if (!ResolveProtectedInputs(org, request)) return null;
            if (request.Starts.Length == 0) return SaveGroup(org, app, "Active");
            return BeginGroup(org, app, "Deploying", async deadline =>
            {
                foreach (var start in request.Starts)
                {
                    var settings = start.Launch.Source!.Container!;
                    foreach (var edge in (app.Connections ?? []).Where(e => e.Consumer == settings.ServiceName && e.Binding is not null))
                    {
                        var password = start.Variables!.Single(v => v.Name == edge.Binding!.Prefix + "PASSWORD").Value;
                        await ConfigureResourceAsync(org, app, edge.Provider, edge.Binding, password, deadline);
                    }
                    if (!await AvailableAsync(org, settings.Dependency, deadline) ||
                        await AdmitAsync(org, Guid.Empty, start, settings.ServiceName, deadline, app) is null)
                        throw new InvalidOperationException("The selected service or storage changed. Review the application again.");
                    var member = app.Members.Single(m => m.Launch == start.Launch);
                    await WaitForServiceAsync(org, member, "Running", deadline);
                    if (member.ResourceKind is not null)
                        await ConfigureResourceAsync(org, app, member.Service, null, null, deadline);
                }
            });
        }
        finally { gate.Release(); }
    }

    public async Task<ApplicationReceipt?> RemoveGroupAsync(Guid org, Guid id, bool keep, CancellationToken ct)
    {
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (SettingsPending(org) || !File.Exists(ReceiptFile(org, id)) || applicationJobs.ContainsKey(org)) return null;
            var saved = Receipt(ReceiptFile(org, id));
            var app = saved.Application;
            if (saved.Phase == "Removed") return saved;
            if (HoldsWebsite(org, id)) return null;
            if (app.ResourceOnly && Grants(org).Any(g => g.Allocation.ServerLaunch == app.Members[0].Launch.Id)) return null;
            if (Groups(org).Any(r => r.Application.Id == id && r.Phase == "Needs review")) return null;
            if (saved.Phase is "Changing" or "Recovery" or "Needs review" || keep && app.Members.Any(m => m.ResourceKind is not null)) return null;
            if (keep || app.Members.All(m => !m.Owned)) return SaveGroup(org, app, "Removed");
            var owned = app.Members.Where(m => m.Owned).Reverse().ToArray();
            var others = Groups(org).Where(g => g.Application.Id != id).SelectMany(g => g.Application.Members);
            if (others.Any(m => owned.Any(o => o.Launch == m.Launch))) return null;
            var services = await ServicesAsync(org, ct);
            if (services.Any(s => s.Occupied && owned.Any(m => s.Dependencies?.Contains(m.Service) == true) &&
                !owned.Any(m => m.Service == s.ServiceName && m.Launch.Id == s.LaunchId))) return null;
            return BeginGroup(org, app, "Removing", async deadline =>
            {
                foreach (var member in owned)
                {
                    var run = await ReadAsync(org, Guid.Empty, deadline, serviceName: member.Service);
                    foreach (var edge in (app.Connections ?? []).Where(e => e.Consumer == member.Service && e.Binding is not null))
                    {
                        var provider = app.Members.Single(m => m.Service == edge.Provider);
                        var resource = await ReadAsync(org, Guid.Empty, deadline, serviceName: provider.Service);
                        if (provider.Owned && (resource?.Launch.Id != provider.Launch.Id || resource.ContainerId is null)) continue;
                        await ConfigureResourceAsync(org, app, edge.Provider, edge.Binding, null, deadline);
                    }
                    if (run?.Launch.Id != member.Launch.Id || run.ContainerId is null) continue;
                    if (run.Status is "Running" or "Restarting")
                    {
                        if (await ChangeAsync(org, Guid.Empty, run.Launch.Id, "stop", deadline, member.Service, true) is null)
                            throw new InvalidOperationException("A service could not be stopped.");
                        await WaitForServiceAsync(org, member, "Stopped", deadline);
                    }
                    if (await ChangeAsync(org, Guid.Empty, run.Launch.Id, "remove", deadline, member.Service, true) is null)
                        throw new InvalidOperationException("A service changed. Inspect it before retrying removal.");
                    await WaitForServiceAsync(org, member, "Removed", deadline);
                }
            });
        }
        finally { gate.Release(); }
    }

    private ApplicationReceipt BeginGroup(Guid org, ContainerApplication app, string phase, Func<CancellationToken, Task> work) =>
        BeginJob(org, app, phase, async () =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
            timeout.CancelAfter(TimeSpan.FromMinutes(7));
            await work(timeout.Token);
        }, () => SaveGroup(org, app, phase == "Removing" ? "Removed" : "Active"), ex =>
        {
            logger.LogWarning("Application {Id} could not finish {Phase} ({Error})", app.Id, phase, ex.GetType().Name);
            SaveGroup(org, app, "Failed", ex is InvalidOperationException ? ex.Message : "Operation interrupted. Inspect the services and retained storage.");
        });

    // One mutating group operation per workspace. Unrelated running services remain accessible.
    // The caller holds the admission gate.
    internal ApplicationReceipt BeginJob(Guid org, ContainerApplication app, string phase, Func<Task> work, Action complete, Action<Exception> fail)
    {
        applicationJobs[org] = app;
        try
        {
            var saved = SaveGroup(org, app, phase);
            _ = ExecuteJobAsync(org, work, complete, fail);
            return saved;
        }
        catch { applicationJobs.TryRemove(org, out _); throw; }
    }

    // Save the outcome and release the reservation under the admission gate. Whoever sees the outcome
    // can start the next operation at once: it waits for the gate instead of being refused.
    private async Task ExecuteJobAsync(Guid org, Func<Task> work, Action complete, Action<Exception> fail)
    {
        Exception? error = null;
        try { await work(); }
        catch (Exception ex) { error = ex; }
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync();
        try
        {
            if (error is null)
            {
                try { complete(); }
                catch (Exception ex) { error = ex; }
            }
            if (error is not null) fail(error);
        }
        finally
        {
            applicationJobs.TryRemove(org, out _);
            gate.Release();
        }
    }

    private async Task<BerthRun> WaitForServiceAsync(Guid org, ApplicationMember member, string expected, CancellationToken ct)
    {
        while (true)
        {
            var run = await ReadAsync(org, Guid.Empty, ct, serviceName: member.Service);
            if (run?.Launch.Id != member.Launch.Id || run.Status is "Failed" or "Dead" or "Exited" || run.Error != null)
                throw new InvalidOperationException($"Check the {member.Service} deployment. Its transition to {expected} failed.");
            if (run.Status == expected) return run;
            await Task.Delay(400, ct);
        }
    }

    private static readonly HttpClient Readiness = new(new HttpClientHandler
        { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(4) };

    private static async Task<string?> ObserveHttpAsync(ApplicationMember member, int? port, CancellationToken ct)
    {
        if (member.ReadinessPath is null || port is null || !member.ValidReadiness()) return null;
        try
        {
            using var response = await Readiness.GetAsync($"http://127.0.0.1:{port}{member.ReadinessPath}",
                HttpCompletionOption.ResponseHeadersRead, ct);
            return response.IsSuccessStatusCode ? "Passed" : "Failed";
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        { return "Failed"; }
    }
}
