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

    public async Task<TargetInfo?> DiscoverAsync(Guid org, CancellationToken ct) =>
        runner.Enabled && await Placement(org, ct) is { } target
            ? Info with { Name = $"Kubernetes · {target.Namespace}" } : null;

    private ITimeLimitedDataProtector Reviews(Guid org, HttpContext http) =>
        Tickets(org, http, protection).CreateProtector("container-app.kubernetes.v1").ToTimeLimitedDataProtector();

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

    public async Task<IResult> ReviewDefinitionAsync(Guid org, SavedDefinition saved, DeploymentInputs input, HttpContext http, CancellationToken ct)
    {
        if (await Placement(org, ct) is not { } target) return Results.NotFound();
        if (saved.Definition.Resources.Length != 0 || saved.Definition.Services.Any(s => s.Mount is not null))
            return Results.BadRequest(new { error = "This Kubernetes pilot supports stateless services. Database assignments and storage require a compatible target." });
        var sources = await SourcesAsync(org, runner, db, config, ct);
        if (DefinitionInputs.Bind(saved.Definition, input, sources, out var error) is not { } draft)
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
            if (source.RegistryId is not null)
                return Results.BadRequest(new { error = "This pilot requires a public or preloaded image. Private pull credentials stay with the registry." });
            var artifact = await registries.ReviewAsync(org, source, image.Repository, image.Reference, target.Platform, ct);
            if (artifact is null || artifact.SourceDigest != image.Reference) return Changed();
            var container = image.Container!;
            var values = (container.Variables ?? []).Concat(draft.Connections.Where(e => e.Consumer == next.Service)
                .Select(e => new ContainerVariable(e.Variable, KubernetesPlan.Address(appId, e)))).ToArray();
            var settings = new ContainerSettings(container.Restart, container.User, ContainerSettings.Names(values, false),
                ContainerSettings.Names(values, true), null, next.Service);
            var launch = new BerthLaunch(image.Id, null, image.ContainerPort, image.AppPath, artifact with { Container = settings }, next.Service);
            members.Add(new(launch, true, true, next.ReadinessPath) { NetworkName = KubernetesPlan.NetworkName(appId, next.Service) });
            starts.Add(new(launch, artifact.Image + "@" + artifact.Digest, Variables: values));
        }
        var app = new ContainerApplication(appId, draft.Name, members.ToArray(), Connections: draft.Connections,
            Revision: Guid.NewGuid()) { Definition = saved.Reference };
        var plan = new KubernetesPlan(target, new(app, starts.ToArray()));
        if (!plan.Valid(sources)) return Results.BadRequest(new { error = "Check numeric user IDs, service connections and settings." });
        var ticket = Reviews(org, http).Protect(PortalJson.Encode(plan), TimeSpan.FromMinutes(15));
        if (ticket.Length > 512000) return Results.BadRequest(new { error = "The application exceeds the local review size limit." });
        return Results.Ok(new { application = app, ticket, target = $"Kubernetes · {target.Namespace}" });
    }

    public async Task<IResult> ApplyAsync(Guid org, ApplyApplication input, HttpContext http, CancellationToken ct)
    {
        if (input.Ticket is not { Length: > 0 and <= 512000 }) return Results.BadRequest();
        KubernetesPlan plan;
        try { plan = PortalJson.Decode<KubernetesPlan>(Reviews(org, http).Unprotect(input.Ticket)); }
        catch (CryptographicException) { return Changed(); }
        if (await Placement(org, ct) != plan.Target || !plan.Valid(await SourcesAsync(org, runner, db, config, ct)))
            return Changed();
        return await runner.ForwardAsync<ApplicationReceipt>(org, Guid.Empty, HttpMethod.Post, Route + "applications", plan,
            receipt => Results.Accepted(value: receipt), ct, Offline);
    }
}
