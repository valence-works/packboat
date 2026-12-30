using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Nuplane.Portal.Persistence;
using static Nuplane.Portal.OciRuntimeEndpoints;

namespace Nuplane.Portal;

internal sealed partial class LocalDockerTarget(LocalBerthClient runner, OciRegistry registries, PortalDb db,
    IConfiguration config, IDataProtectionProvider protection) : IApplicationTarget
{
    private static readonly Guid Slot = Guid.Empty;
    public TargetInfo Info => new("local-docker", "Local Docker", runner.Enabled);
    private ITimeLimitedDataProtector Reviews(Guid org, HttpContext http, string revision) =>
        Tickets(org, http, protection).CreateProtector("container-app.v2." + Info.Id + revision).ToTimeLimitedDataProtector();

    public Task<IResult> ListAsync(Guid org, CancellationToken ct) =>
        runner.ForwardAsync<ApplicationObservation[]>(org, Slot, HttpMethod.Get, Prefix + "applications", null, Results.Ok, ct);

    public Task<IResult> RemoveAsync(Guid org, Guid id, bool keepServices, CancellationToken ct) =>
        runner.ForwardAsync<ApplicationReceipt>(org, Slot, HttpMethod.Post,
            Prefix + $"applications/{id:D}/{(keepServices ? "ungroup" : "remove")}", null, Results.Ok, ct);

    public Task<IResult> InspectAsync(Guid org, SelectImage image, HttpContext http, CancellationToken ct)
    {
        var facts = ImageFacts.None;
        return ResolveImageAsync(org, image with { Id = Guid.NewGuid(), Name = "Inspect", Container = null,
            ContainerPort = null, AppPath = null }, http, runner, registries, db, config, ct, null,
            launch => Results.Ok(new { launch.Source, facts.Variables, facts.Ports, facts.Volumes }),
            metadata => facts = ImageFacts.Read(metadata));
    }

    private static IResult Changed() => Results.Conflict(new { error = "An image, service or review changed. Refresh and review the application again." });
    private static IResult Invalid(string error) => Results.BadRequest(new { error });

    public Task<IResult> ReviewAsync(Guid org, ApplicationDraft draft, HttpContext http, CancellationToken ct) =>
        placement is not null && !draft.ResourceOnly ? Task.FromResult(Invalid("Select a saved application version in this environment.")) :
            ReviewCoreAsync(org, draft, http, ct, null);

    private async Task<IResult> ReviewCoreAsync(Guid org, ApplicationDraft draft, HttpContext http, CancellationToken ct,
        DeployableDefinition? version, Dictionary<string, DatabaseGrant>? grants = null, SecretLink[]? links = null)
    {
        var definition = version?.Saved.Reference;
        if (draft.Name is not { Length: > 0 and <= 80 } || draft.Name.Trim() != draft.Name || draft.Name.Any(char.IsControl))
            return Invalid("Enter an application name of up to 80 characters.");
        if (draft.Services is not { Length: > 0 and <= ContainerApplication.MaxMembers } ||
            draft.Services.Any(s => s is null || !ContainerSettings.ValidService(s.Service) || (s.Image is null ? 0 : 1) + (s.LaunchId is null ? 0 : 1) + (s.Resource is null ? 0 : 1) != 1) ||
            draft.Services.DistinctBy(s => s.Service).Count() != draft.Services.Length)
            return Invalid("Use 1–32 different service names with lowercase letters, digits and hyphens.");
        if (version is null && draft.Services.Any(s => Asks(s.Image))) return Invalid(MadeForVersions);
        var services = draft.Services.ToDictionary(s => s.Service);
        if (draft.ResourceOnly && (draft.Services.Length != 1 || draft.Services[0].Resource is null || draft.ApplicationId is not null))
            return Invalid("Create a shared database server on its own.");
        if (draft.Services.Any(s => s.Resource is { } r && (DatabaseProviders.Find(r.Kind) is null || s.Service.Length > 43 ||
            r.Password is not { Length: >= 12 and <= 128 } || r.Password.Any(char.IsControl) || r.Password != r.Password.Trim())))
            return Invalid("Choose a supported resource, a service name up to 43 characters and a password of 12–128 characters.");
        if (draft.Connections is not { Length: <= 256 } || draft.Connections.Any(e => e is null || !e.IsValid() ||
            !services.TryGetValue(e.Consumer, out var consumer) || consumer.Image is null || !services.ContainsKey(e.Provider)) ||
            draft.Connections.DistinctBy(e => (e.Consumer, e.Variable)).Count() != draft.Connections.Length ||
            draft.Connections.Any(e => e.Binding is { } b && (!b.ValidInput() || e.Variable != b.Names.First || e.Format != "host")) ||
            draft.Connections.Where(e => e.Binding is not null).GroupBy(e => e.Consumer).Any(g => g.Count() > 1))
            return Invalid("Connect a new service to another member. Use a unique variable name and a valid internal port.");
        var existing = await runner.ReadAsync<ApplicationObservation[]>(org, Slot, Prefix + "applications", ct);
        if (existing is null) return Changed();
        var original = existing.SingleOrDefault(x => x.Receipt.Application.Id == draft.ApplicationId)?.Receipt;
        if (original?.Application.Revision != draft.Revision || original?.Application.Id != draft.ApplicationId ||
            original is not null && (original.Phase != "Active" || original.Application.Name != draft.Name ||
                original.Application.Members.Length >= services.Count ||
                original.Application.Members.Any(m => !services.TryGetValue(m.Service, out var s) || s.LaunchId != m.Launch.Id)))
            return Changed();
        if (existing.Any(x => x.Receipt.Application.Id != draft.ApplicationId &&
            x.Receipt.Application.Name.Equals(draft.Name, StringComparison.OrdinalIgnoreCase)))
            return Results.Conflict(new { error = "An application with this name already exists." });

        if (original?.Application.ResourceOnly == true) return Changed();
        var connections = draft.Connections.ToArray();
        var members = new List<ApplicationMember>();
        var starts = new List<BerthRequest>();
        foreach (var member in original?.Application.Members ?? [])
        {
            members.Add(member with { Create = false });
            services.Remove(member.Service);
        }
        foreach (var current in services.Values.Where(s => s.LaunchId.HasValue).ToArray())
        {
            var state = await runner.ReadAsync<BerthState>(org, Slot, Prefix + $"services/{current.Service}/", ct);
            if (state?.Run is not { Status: "Running" } run || run.Launch.Id != current.LaunchId ||
                run.Launch.Source?.Container?.ServiceName != current.Service) return Changed();
            if (current.Owned && existing.Any(x => x.Receipt.Application.Members.Any(m => m.Owned && m.Launch.Id == run.Launch.Id)))
                return Invalid("Another application owns this service. Select shared access instead.");
            var resource = existing.SingleOrDefault(x => x.Receipt.Application.Members.Any(m =>
                m.Owned && m.Launch.Id == run.Launch.Id && m.ResourceKind is not null))?.Receipt;
            if (current.RequiredKind is not null && resource?.Application.Members[0].ResourceKind != current.RequiredKind)
                return Invalid("The selected resource does not meet the saved requirement.");
            if (resource is not null && (!resource.Application.ResourceOnly || resource.Phase != "Active"))
                return Invalid("Use a running shared database server. A dedicated server belongs to its application.");
            members.Add(new(run.Launch, current.Owned, false, current.ReadinessPath, resource?.Application.Members[0].ResourceKind));
            services.Remove(current.Service);
        }
        while (services.Count > 0)
        {
            var next = services.Values.FirstOrDefault(s => !draft.Connections.Any(e => e.Consumer == s.Service && services.ContainsKey(e.Provider)));
            if (next is null) return Invalid("The connections form a cycle. Remove a dependency before deploying.");
            services.Remove(next.Service);
            var image = next.Image!;
            if (next.Resource is { } resource)
            {
                var provider = DatabaseProviders.Find(resource.Kind)!;
                image = new("docker-hub", provider.Repository, provider.Digest, Guid.NewGuid(), next.Service, null, null,
                    new("unless-stopped", provider.RunAs, next.Service + "-data", provider.Mount,
                        [new(provider.AdminKey, "administrator"), new(provider.PasswordKey, resource.Password, true)]));
            }
            if (image.Container is not { } settings || settings.Dependency is not null)
                return Invalid("Supply service settings and declare dependencies through connections.");
            for (var i = 0; i < connections.Length; i++)
            {
                var edge = connections[i];
                if (edge.Consumer != next.Service) continue;
                var provider = members.Single(m => m.Service == edge.Provider);
                if (edge.Binding is not null && (edge.Port is null || DatabaseProviders.Find(provider.ResourceKind)?.Port != edge.Port) ||
                    edge.Binding is null && provider.ResourceKind is not null)
                    return Invalid("Use a scoped binding with a managed database.");
                if (edge.Binding is { } binding)
                {
                    if (binding.Allocation is not null || binding.Id != Guid.Empty || binding.Credential != Guid.Empty ||
                        binding.GrantId is not null || binding.Requirement is not null)
                        return Invalid("Choose a private allocation for this connection.");
                    if ((binding.ConnectionString ?? binding.Names.Url) is not null && provider.ResourceKind != DatabaseProviders.Postgres.Id)
                        return Invalid("Only PostgreSQL offers a complete connection string or url.");
                    var grant = grants?.GetValueOrDefault(edge.Consumer);
                    if (grant is not null && !grant.Permits(org, definition, edge.Consumer, grant.Recipient.Requirement, provider, placement?.Id))
                        return Changed();
                    connections[i] = edge with { Binding = (grant?.Bind() ?? ResourceBinding.CreatePrivate(binding.Scope, binding.Prefix, provider)) with
                        { ConnectionString = binding.ConnectionString, Into = binding.Into } };
                }
            }
            var edges = connections.Where(e => e.Consumer == next.Service).ToArray();
            ContainerDependency? dependencies = null;
            foreach (var provider in edges.Select(e => e.Provider).Distinct().Reverse())
                dependencies = new(provider, members.Single(m => m.Service == provider).Launch.Id, dependencies);
            var values = (settings.Variables ?? []).Concat(edges.SelectMany(e => e.Binding is { } b
                ? b.Variables(e.Provider, Convert.ToHexString(RandomNumberGenerator.GetBytes(32)))
                : new[] { new ContainerVariable(e.Variable, e.Address()) })).ToArray();
            image = image with { Id = Guid.NewGuid(), Name = next.Service, Container = settings with
                { ServiceName = next.Service, Dependency = dependencies, Variables = values } };
            var result = await ResolveImageAsync(org, image, http, runner, registries, db, config, ct, dependencies, launch =>
            {
                var artifact = launch.Source!;
                if (next.InspectedDigest is not null && next.InspectedDigest != artifact.Digest) return Changed();
                if (next.Resource is not null && artifact.Container?.Volume?.State != "New")
                    return Invalid("This volume is retained. Choose a new name to avoid reusing existing data.");
                foreach (var edge in edges.Where(e => e.Binding is not null))
                    if (KnownImages.Problem(next.Service, artifact.Registry, artifact.Repository,
                        members.Single(m => m.Service == edge.Provider).ResourceKind) is { } problem) return Invalid(problem);
                if (KnownImages.MissingDatabase(next.Service, artifact.Registry, artifact.Repository, (settings.Variables ?? []).Select(typed => (typed.Name, typed.Secret ? null : typed.Value)),
                    edges.FirstOrDefault(edge => edge.Binding is not null) is { } database ? (database.Provider, database.Binding!.ConnectionString) : null) is { } lost) return Invalid(lost);
                members.Add(new(launch, true, true, next.ReadinessPath, next.Resource?.Kind));
                starts.Add(new(launch, artifact.Image + "@" + artifact.Digest, Variables: values));
                return Results.Ok();
            }, servicePrefix:Prefix);
            if (result is not IStatusCodeHttpResult { StatusCode: 200 }) return result;
        }

        var app = new ContainerApplication(draft.ApplicationId ?? Guid.NewGuid(), draft.Name, members.ToArray(),
            Connections: [.. original?.Application.Connections ?? [], .. connections], Revision: Guid.NewGuid(), ResourceOnly: draft.ResourceOnly) { Definition = definition ?? original?.Application.Definition,
                SettingsVersion = version?.SettingsVersion ?? original?.Application.SettingsVersion, Environment = placement, SecretLinks = links };
        if (!app.ResourceOnly && app.Members.Any(m => m.ResourceKind is not null &&
            !app.Connections!.Any(e => e.Provider == m.Service && e.Binding is not null)))
            return Invalid("Connect each resource to a consumer or remove it from this application.");
        if (!app.IsOrdered()) return Invalid("Check service names, unique storage volumes, readiness paths and dependency order.");
        var catalog = ComposerCatalog.Read(config, org);
        app = catalog.Stamp(app);
        if (catalog.Check(app, starts) is { } error) return Invalid(error);
        var ticket = Reviews(org, http, catalog.Revision).Protect(PortalJson.Encode(new ApplicationRequest(app, starts.ToArray(), draft.Revision)), TimeSpan.FromMinutes(15));
        if (ticket.Length > 512000) return Invalid("This application exceeds the local review size limit.");
        return Results.Ok(new { application = app, ticket, settings = version?.Values, target = placement is null ? null : $"Local Docker · {placement.Name}" });
    }

    public async Task<IResult> ApplyAsync(Guid org, ApplyApplication input, HttpContext http, CancellationToken ct)
    {
        if (input.Ticket is not { Length: > 0 and <= 512000 }) return Results.BadRequest();
        ApplicationRequest request;
        try { request = PortalJson.Decode<ApplicationRequest>(Reviews(org, http, ComposerCatalog.Read(config, org).Revision).Unprotect(input.Ticket)); }
        catch (CryptographicException) { return Changed(); }
        if (request.Application.Environment != placement) return Changed();
        if (request.Application.Connections?.Any(c => c.Binding?.GrantId is not null) == true)
        {
            var grants = await runner.ReadAsync<DatabaseGrant[]>(org, Slot, Prefix + "applications/grants", ct) ?? [];
            if (request.Application.Connections.Where(c => c.Binding?.GrantId is not null)
                .Any(edge => !grants.Any(grant => grant.Matches(org, request.Application, edge))))
                return Results.Conflict(new { error = "Read-only access has changed. Check Resources and review the deployment again." });
        }
        if (request.Starts.Any(start => start.Launch.Source?.Container?.Command is not null) && !StartCommand.Allowed(org, config["Workspace:DevelopmentRegistry"], config))
            return Results.Conflict(new { error = StartCommand.Off });
        var sources = await SourcesAsync(org, runner, db, config, ct);
        for (var i = 0; i < request.Starts.Length; i++)
        {
            var start = request.Starts[i];
            var artifact = start.Launch.Source!;
            if (sources.FirstOrDefault(artifact.Matches) is not { } source) return Changed();
            var access = await registries.OpenAsync(org, source, artifact.Repository, artifact.Digest, ct);
            request.Starts[i] = start with { PullToken = access.PullToken };
        }
        return await AdmitAsync(org, http, () => runner.ForwardAsync<ApplicationReceipt>(org, Slot, HttpMethod.Post,
            Prefix + "applications", request, receipt => Results.Accepted(value: receipt), ct), ct);
    }
}
