using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Nuplane.Portal.Persistence;
using static Nuplane.Portal.OciRuntimeEndpoints;

namespace Nuplane.Portal;

internal sealed class KubernetesTarget(LocalBerthClient runner, OciRegistry registries, PortalDb db,
    IConfiguration config, IDataProtectionProvider protection) : IApplicationTarget
{
    private const string Route = "kubernetes/";
    private const string Offline = "Check access to the configured Kubernetes namespace and refresh the deployment status.";
    public TargetInfo Info => new("kubernetes", "Kubernetes", runner.Enabled);
    private Task<KubernetesPlacement?> Placement(Guid org, CancellationToken ct) =>
        runner.ReadAsync<KubernetesPlacement>(org, Guid.Empty, Route + "target", ct);

    public async Task<TargetInfo?> DiscoverAsync(Guid org, CancellationToken ct)
    {
        // An unavailable namespace must not prevent use of other deployment targets.
        // It stays listed as disabled, so its applications aren't mistaken for removed ones.
        try
        {
            return runner.Enabled && await Placement(org, ct) is { } target
                ? Info with { Name = $"Kubernetes · {target.Namespace}", Managed = target.Managed is not null } : null;
        }
        catch (HttpRequestException) { return Info with { Enabled = false }; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Info with { Enabled = false }; }
    }

    private ITimeLimitedDataProtector Reviews(Guid org, HttpContext http, string catalogRevision) =>
        Tickets(org, http, protection).CreateProtector("container-app.kubernetes.v2." + catalogRevision).ToTimeLimitedDataProtector();

    public Task<IResult> ListAsync(Guid org, CancellationToken ct) =>
        runner.ForwardAsync<ApplicationObservation[]>(org, Guid.Empty, HttpMethod.Get, Route + "applications", null, Results.Ok, ct, Offline);

    private static Task<IResult> SavedOnly() => Task.FromResult(Results.BadRequest(new { error = "Choose a saved version for this target." }));
    public Task<IResult> InspectAsync(Guid org, SelectImage image, HttpContext http, CancellationToken ct) => SavedOnly();
    public Task<IResult> ReviewAsync(Guid org, ApplicationDraft draft, HttpContext http, CancellationToken ct) => SavedOnly();
    public Task<IResult> ReviewBindingAsync(Guid org, Guid id, ReviewBinding input, HttpContext http, CancellationToken ct) => SavedOnly();
    public Task<IResult> ApplyBindingAsync(Guid org, Guid id, ApplyApplication input, HttpContext http, CancellationToken ct) => SavedOnly();
    public Task<IResult> RecoverBindingAsync(Guid org, Guid id, CancellationToken ct) => SavedOnly();

    public Task<IResult> RemoveAsync(Guid org, Guid id, bool keepServices, CancellationToken ct) =>
        keepServices ? SavedOnly() : runner.ForwardAsync<ApplicationReceipt>(org, Guid.Empty, HttpMethod.Post,
            Route + $"applications/{id:D}/remove", null, Results.Ok, ct, Offline);

    private static IResult Changed() => Results.Conflict(new { error = "This review is no longer valid for this deployment. Review again." });

    internal async Task<KubernetesGrant[]> GrantsAsync(Guid org, SavedDefinition saved, CancellationToken ct)
    {
        var reference = saved.Reference;
        var grants = await runner.ReadAsync<KubernetesGrant[]>(org, Guid.Empty, Route + $"grants/{reference.Id:D}/{reference.Version}", ct);
        var catalog = ComposerCatalog.Read(config, org);
        return grants?.Where(g => g.Matches(saved) && catalog.Allows(g)).ToArray() ?? [];
    }

    private async Task<KubernetesPreflight?> CheckAsync(Guid org, CancellationToken ct)
    {
        try { return await runner.ReadAsync<KubernetesPreflight>(org, Guid.Empty, Route + "preflight", ct); }
        catch (HttpRequestException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }

    public async Task<IResult> ReviewDefinitionAsync(Guid org, DeployableDefinition version, DeploymentInputs input, HttpContext http, CancellationToken ct)
    {
        var saved = version.Saved;
        if (await CheckAsync(org, ct) is not { } check)
            return Results.BadRequest(new { error = Offline });
        if (check.Blocker is { } reason) return Results.Conflict(new { error = reason });
        var target = check.Target;
        var definition = saved.Definition;
        if (target.Managed is not null && !input.KeepRunning && definition.Services.Any(s => s.Restart != "always"))
            return Results.BadRequest(new { error = "Confirm continuous operation for this deployment. Saved restart settings stay unchanged." });
        if (definition.Validate() is not null || definition.Services.Any(s => s.Mount is not null))
            return Results.BadRequest(new { error = "Choose a saved version without storage mounts for Kubernetes." });
        if (definition.Connections.FirstOrDefault(e => e.Binding is { Into: not null }) is { } renamed)
            return Results.BadRequest(new { error = $"{renamed.Consumer} gives its database settings names of its own. Kubernetes only offers names with a prefix." });
        if (definition.Services.FirstOrDefault(service => service.Command is not null) is { } started)
            return Results.BadRequest(new { error = $"{started.Name} has its own start command. Kubernetes only starts what the image says." });
        if (definition.Services.FirstOrDefault(service => service.Settings.Any(setting => setting.Password is not null)) is { } made)
            return Results.BadRequest(new { error = $"{made.Name} needs a password that Packboat makes. That isn’t possible on Kubernetes yet." });
        if (input.Resources is null || input.Resources.Length != definition.Resources.Length) return Changed();
        var available = definition.Resources.Length == 0 ? [] : await GrantsAsync(org, saved, ct);
        var selected = new Dictionary<string, KubernetesGrant>();
        foreach (var slot in definition.Resources)
        {
            if (input.Resources.Where(r => r?.Requirement == slot.Name).ToArray() is not [{ ExistingId: { } grantId,
                    Password: null, ReadOnly: null } choice] || choice.Service != slot.Name ||
                available.SingleOrDefault(g => g.Id == grantId && g.Requirement == slot.Name) is not { } grant ||
                !selected.TryAdd(grant.Consumer, grant)) return Changed();
        }
        // External resources stay outside the set of objects that this deployment creates and removes.
        var workloads = definition with { Resources = [], Connections = definition.Connections.Where(e => e.Binding is null).ToArray() };
        if (target.Managed is not null && workloads.Connections.Any(e => e.Port is null))
            return Results.BadRequest(new { error = "Choose a port for each connection before creating private network rules." });
        var sources = await SourcesAsync(org, runner, db, config, ct);
        if (DefinitionInputs.Bind(workloads, input with { Resources = [] }, sources, out var error) is not { } draft)
            return Results.BadRequest(new { error });
        var appId = Guid.NewGuid();
        var pending = draft.Services.ToDictionary(s => s.Service);
        var members = new List<ApplicationMember>();
        var starts = new List<BerthRequest>();
        while (pending.Count > 0)
        {
            var next = pending.Values.First(s => !draft.Connections.Any(e => e.Consumer == s.Service && pending.ContainsKey(e.Provider)));
            pending.Remove(next.Service);
            var image = next.Image!;
            var source = sources.Single(s => s.Id == image.SourceId);
            if (!(target.Managed?.Permits(source) ?? source.RegistryId is null))
                return Results.BadRequest(new { error = $"{next.Service} needs a cluster-accessible registry. Ask the operator to authorize its image source." });
            OciArtifact? artifact;
            try { artifact = await registries.ReviewAsync(org, source, image.Repository, image.Reference, target.Platform, ct); }
            catch (Exception ex) when (ex is UnsuitableImageException or InvalidDataException or HttpRequestException)
            {
                return Results.BadRequest(new { error = $"Cannot verify {next.Service} for {target.Platform}. Check source access and the image platform." });
            }
            if (artifact is null || artifact.SourceDigest != image.Reference) return Changed();
            var container = image.Container!;
            var values = (container.Variables ?? []).Concat(draft.Connections.Where(e => e.Consumer == next.Service)
                .Select(e => new ContainerVariable(e.Variable, KubernetesPlan.Address(appId, e)))).ToArray();
            var settings = new ContainerSettings(target.Managed is null ? container.Restart : "unless-stopped", container.User, ContainerSettings.Names(values, false),
                ContainerSettings.Names(values, true), null, next.Service);
            var launch = new BerthLaunch(image.Id, null, image.ContainerPort, image.AppPath, artifact with { Container = settings }, next.Service);
            members.Add(new(launch, true, true, next.ReadinessPath) { NetworkName = KubernetesPlan.NetworkName(appId, next.Service),
                DatabaseGrant = selected.GetValueOrDefault(next.Service) });
            starts.Add(new(launch, artifact.Image + "@" + artifact.Digest, Variables: values));
        }
        var app = new ContainerApplication(appId, draft.Name, members.ToArray(), Connections: draft.Connections,
            Revision: Guid.NewGuid()) { Definition = saved.Reference };
        var catalog = ComposerCatalog.Read(config, org);
        app = catalog.Stamp(app);
        var plan = new KubernetesPlan(target, new(app, starts.ToArray()));
        if (!plan.Valid(sources)) return Results.BadRequest(new { error = "Check numeric user IDs, service connections and settings." });
        if (catalog.Check(app, starts) is { } problem) return Results.BadRequest(new { error = problem });
        var ticket = Reviews(org, http, catalog.Revision).Protect(PortalJson.Encode(plan), TimeSpan.FromMinutes(15));
        if (ticket.Length > 512000) return Results.BadRequest(new { error = "The application exceeds the local review size limit." });
        var readiness = target.Managed is { } profile ? new {
            target.Platform, KubernetesProfile.CpuRequest, KubernetesProfile.CpuLimit,
            KubernetesProfile.MemoryRequest, KubernetesProfile.MemoryLimit,
            images = app.Members.Select(m => new {
                m.Service, image = profile.Image(m.Launch.Source!),
                access = m.Launch.Source!.SourceId != profile.PullSource ? "Public" :
                    profile.PullSecret is null ? "Cluster identity" : "Namespace pull Secret"
            })
        } : null;
        return Results.Ok(new { application = app, ticket, settings = version.Values, target = $"Kubernetes · {target.Namespace}", readiness });
    }

    public async Task<IResult> ApplyAsync(Guid org, ApplyApplication input, HttpContext http, CancellationToken ct)
    {
        if (input.Ticket is not { Length: > 0 and <= 512000 }) return Results.BadRequest();
        KubernetesPlan plan;
        try { plan = PortalJson.Decode<KubernetesPlan>(Reviews(org, http, ComposerCatalog.Read(config, org).Revision).Unprotect(input.Ticket)); }
        catch (CryptographicException) { return Changed(); }
        if (await CheckAsync(org, ct) is not { Blocker: null } check || check.Target != plan.Target || !plan.Valid(await SourcesAsync(org, runner, db, config, ct)))
            return Changed();
        return await runner.ForwardAsync<ApplicationReceipt>(org, Guid.Empty, HttpMethod.Post, Route + "applications", plan,
            receipt => Results.Accepted(value: receipt), ct, Offline);
    }
}
