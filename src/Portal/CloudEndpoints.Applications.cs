using System.Net;
using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>Deploys saved versions to environments in Azure. The worker does the rollout; this reads and reviews.</summary>
internal static partial class CloudEndpoints
{
    public static void MapAzureApplications(this RouteGroupBuilder runtime)
    {
        var azure = runtime.MapGroup("/azure-applications");
        var changes = azure.MapGroup("").RequirePermission(Permission.ApplicationsDeploy);
        azure.MapGet("", ReadApplicationsAsync);
        azure.MapGet("/{environment:guid}/{definition:guid}", ReadApplicationAsync);
        changes.MapPost("/review", ReviewApplicationAsync);
        changes.MapPost("", DeployApplicationAsync);
        // An address is personal, and only somebody who can change it needs to see it.
        changes.MapGet("/{environment:guid}/{definition:guid}/mail", ReadMailAsync);
        changes.MapPost("/{environment:guid}/{definition:guid}/mail", ChangeMailAsync);
        changes.MapPost("/{environment:guid}/{definition:guid}/rollback", (Guid org, Guid environment, Guid definition, ExpectedRelease expected, HttpContext http,
            CloudConnections connections, PortalDb db, TimeProvider clock, CancellationToken ct) =>
            ChangeApplicationAsync(org, environment, definition, AzureApplicationAction.Rollback, expected, http, connections, db, clock, ct));
        changes.MapPost("/{environment:guid}/{definition:guid}/remove", (Guid org, Guid environment, Guid definition, ExpectedRelease expected, HttpContext http,
            CloudConnections connections, PortalDb db, TimeProvider clock, CancellationToken ct) =>
            ChangeApplicationAsync(org, environment, definition, AzureApplicationAction.Remove, expected, http, connections, db, clock, ct));
    }

    private sealed record ExpectedRelease(Guid Release, bool Replace = false);
    private sealed record ApplicationReview(DefinitionReference Version, Guid EnvironmentId, string? Site = null, bool Private = false, bool Replace = false);
    internal sealed record ApplicationSecret(string Service, string Name, string Value);
    internal sealed record DeployApplication(string Ticket, ApplicationSecret[]? Secrets = null);
    internal sealed record ReviewedApplication(AzureApplicationInput Input, AzureSecretSlot[] Secrets, Guid? Last);

    private static async Task<IResult> ReadApplicationsAsync(Guid org, PortalDb db, HttpContext http, CloudConnections connections, TimeProvider clock, CancellationToken ct)
    {
        var places = await PlacesAsync(org, db, connections, ct);
        var deployed = await DeployedAsync(db, org, clock, ct);
        return Results.Ok(new
        {
            CanManage = http.Can(Permission.ApplicationsDeploy),
            Environments = places.Select(place => new { place.Id, place.Name, place.Azure.Domain }),
            Applications = deployed.Select(row => new
            {
                row.Input.DefinitionId, row.Input.EnvironmentId, row.Input.Name,
                Environment = places.Find(place => place.Id == row.Input.EnvironmentId)?.Name,
                Release = (row.State.Current ?? row.State.Known)?.Id, Current = Summary(row.State.Current), Previous = Summary(row.State.Previous), row.State.Address, row.State.Busy,
                Operation = Describe(row.State.Last!), Health = Health(row.Check)
            }).OrderBy(row => row.Name).ThenBy(row => row.Environment)
        });

        static object? Health(DeploymentCheck? check) => check is null ? null : new
        {
            // The panel then already says what is wrong, and a missing number would only distract.
            State = check.State.ToString(), CheckedUtc = Utc(check.CheckedUtc),
            Services = check.Services.Select(service => new { service.Service, State = service.State.ToString(), service.Reason, Uncounted = service.Uncounted && !service.Failed, CountedUtc = Utc(service.CountedUtc) })
        };
        static object? Summary(AzureRelease? release) => release is null ? null : new
        {
            release.Id, release.Version, Settings = release.SettingsVersion,
            Services = release.Services.Select(service => new { service.Name, service.App, service.Public, service.Copies, Folder = service.Folder?.Path, Database = service.Database?.Name })
        };
        static object Describe(CloudOperation row)
        {
            var input = PortalJson.Decode<AzureApplicationInput>(row.Input);
            var progress = AzureApplicationState.Progress(row);
            return new
            {
                row.Id, Action = input.Action.ToString(), input.Release?.Version, row.Actor, RequestedUtc = Utc(row.RequestedUtc), CompletedUtc = Utc(row.CompletedUtc), row.Error,
                Status = row.Status switch { CloudOperationStatus.Succeeded => "Succeeded", CloudOperationStatus.Failed => "Failed", _ => "Running" },
                Services = (progress?.Services ?? []).Select(service => new { service.Service, State = service.State.ToString(), service.Detail }), progress?.Changed
            };
        }
    }

    /// <param name="Input">What the last change asked for.</param>
    /// <param name="Check">Null when nothing should run, or while a change is going on. A change says itself how far it is.</param>
    internal sealed record DeployedApplication(AzureApplicationInput Input, AzureApplicationState State, DeploymentCheck? Check);
    internal sealed record DeploymentCheck(HealthReading State, DateTime? CheckedUtc, ServiceHealth[] Services);

    /// <summary>Every application in every environment of this organization. One that was removed is gone, unless its removal still needs attention.</summary>
    /// <param name="targets">Only these applications in these environments, if given.</param>
    internal static async Task<List<DeployedApplication>> DeployedAsync(PortalDb db, Guid org, TimeProvider clock, CancellationToken ct, string[]? targets = null)
    {
        var (telling, health) = (AzureApplicationState.Telling(db, org), db.ApplicationHealth.AsNoTracking().Where(row => row.OrganizationId == org));
        if (targets is not null) (telling, health) = (telling.Where(row => targets.Contains(row.Target)), health.Where(row => targets.Contains(row.Target)));
        var operations = (await telling.ToListAsync(ct)).ToLookup(row => row.Target);
        var checks = await health.ToDictionaryAsync(row => row.Target, ct);
        return [.. operations.Select(group => (Input: PortalJson.Decode<AzureApplicationInput>(group.First().Input), State: AzureApplicationState.From(group)))
            .Where(row => row.State.Current is not null || row.State.Last is { Status: not CloudOperationStatus.Succeeded })
            .Select(row => new DeployedApplication(row.Input, row.State, Check(row.State)))];

        DeploymentCheck? Check(AzureApplicationState state)
        {
            if (state.Current is null || state.Busy) return null;
            var row = checks.GetValueOrDefault(state.Last!.Target);
            var (reading, report) = ApplicationHealth.Read(row, state.Current.Id, state.Last.CompletedUtc ?? state.Last.RequestedUtc, clock.GetUtcNow().UtcDateTime);
            return new(reading, row?.CheckedUtc, report?.Services ?? []);
        }
    }

    // SQLite forgets that a time is UTC.
    private static DateTime? Utc(DateTime? time) => time is { } known ? DateTime.SpecifyKind(known, DateTimeKind.Utc) : null;

    /// <summary>What the canvas shows of one application. Everybody in the workspace may see this, so it has no settings, not even their names.</summary>
    private static async Task<IResult> ReadApplicationAsync(Guid org, Guid environment, Guid definition, PortalDb db, HttpContext http, TimeProvider clock, CancellationToken ct)
    {
        var target = AzureApplication.Target(org, environment, definition);
        var state = await StateAsync(db, org, environment, definition, ct);
        // During a change, the canvas shows what is on its way.
        if ((state.Busy ? state.Known : state.Current ?? state.Known) is not { } release) return Results.NotFound();
        var saved = await OciRuntimeEndpoints.LoadDefinition(org, release.Version.Id, release.Version.Version, db, ct);
        var changes = await db.CloudOperations.AsNoTracking().Where(row => row.OrganizationId == org && row.Kind == CloudOperationKind.Application && row.Target == target &&
            row.Status == CloudOperationStatus.Succeeded).OrderByDescending(row => row.RequestedUtc).Take(2).ToListAsync(ct);
        var oldest = clock.GetUtcNow().UtcDateTime - ApplicationHealthPeriod.Kept;
        var periods = await db.ApplicationHealthPeriods.AsNoTracking().Where(row => row.Target == target && (row.UntilUtc == null || row.UntilUtc > oldest)).ToListAsync(ct);
        var check = await db.ApplicationHealth.AsNoTracking().SingleOrDefaultAsync(row => row.Target == target, ct);
        var past = AzureApplicationPast.From(changes, periods, check, clock.GetUtcNow().UtcDateTime);
        var manage = http.Can(Permission.ApplicationsEdit);
        return Results.Ok(new
        {
            Version = release.Version.Version,
            Services = release.Services.Select(service => new { service.Name, Image = service.Image.Split('@')[0], service.Http }),
            Resources = saved?.Definition.Resources ?? [],
            Connections = (saved?.Definition.Connections ?? []).Select(link => new { link.Consumer, link.Provider, Variable = manage ? link.Variable : null }).Distinct(),
            saved?.Layout, LiveUtc = Utc(past.LiveUtc), past.Deployed, past.Suspect, WatchedUtc = Utc(past.WatchedUtc), MissedMinutes = (int)past.Missed.TotalMinutes,
            Before = past.Before is { } before ? new { before.Version, SinceUtc = Utc(before.SinceUtc) } : null,
            Troubles = past.Troubles.Select(row => new { row.Service, SinceUtc = Utc(row.SinceUtc), row.Found, row.Already }),
            Problems = past.Problems.Select(row => new { row.Service, State = row.State.ToString(), row.Reason, row.Version, SinceUtc = Utc(row.SinceUtc), UntilUtc = Utc(row.UntilUtc) })
        });
    }

    internal sealed record Place(Guid Id, string Name, AzureEnvironment Azure, CloudConnection Connection);

    /// <summary>Environments that Pulumi finished and whose cloud connection is still the approved one.</summary>
    internal static async Task<List<Place>> PlacesAsync(Guid org, PortalDb db, CloudConnections connections, CancellationToken ct)
    {
        var rows = await db.ServiceEnvironments.AsNoTracking().Where(row => row.OrganizationId == org && row.ExecutionTargetId != null).OrderBy(row => row.NameKey).ToListAsync(ct);
        var created = (await Operations(db, org, CloudOperationKind.Environment).Where(row => row.Status == CloudOperationStatus.Succeeded).ToListAsync(ct))
            .GroupBy(row => row.Target).ToDictionary(group => group.Key, group => group.First());
        return [.. rows.Where(row => row.ExecutionTargetId == AzureEnvironment.TargetId(row.Id)).Select(row =>
            created.GetValueOrDefault(Target(org, row.Id)) is { Result: { } result } job && connections.Find(org, job.ConnectionId) is { } connection &&
            connection.ScopeHash == job.ScopeHash ? new Place(row.Id, row.Name, PortalJson.Decode<AzureEnvironment>(result), connection) : null).OfType<Place>()];
    }

    private static async Task<AzureApplicationState> StateAsync(PortalDb db, Guid org, Guid environment, Guid definition, CancellationToken ct)
    {
        var target = AzureApplication.Target(org, environment, definition);
        return AzureApplicationState.From(await AzureApplicationState.Telling(db, org).Where(row => row.Target == target).ToListAsync(ct));
    }

    private static async Task<IResult> ReviewApplicationAsync(Guid org, ApplicationReview request, HttpContext http, PortalDb db, CloudConnections connections,
        OciRegistry registries, LocalBerthClient runner, IAzureApplicationAccess azure, IConfiguration config, IDataProtectionProvider protection, CancellationToken ct)
    {
        if (request.Version is not { } version || await OciRuntimeEndpoints.LoadDefinition(org, version.Id, version.Version, db, ct) is not { } saved ||
            (await PlacesAsync(org, db, connections, ct)).Find(place => place.Id == request.EnvironmentId) is not { } place) return Results.NotFound();
        static IResult Invalid(string error) => Results.BadRequest(new { error });
        var state = await StateAsync(db, org, place.Id, version.Id, ct);
        if (state.Busy) return Conflict("A change to this application is still running. Wait until it is done.");
        if (AzureReleasePlan.Problem(saved.Definition) is { } problem) return Invalid(problem);
        if (place.Azure.StorageAccount is null && saved.Definition.Services.FirstOrDefault(service => service.Mount is not null) is { } keeper)
            return Invalid($"{keeper.Name} keeps files, and {place.Name} was created before Packboat had file storage in Azure. Create a new environment.");
        if (place.Azure.Databases is null && saved.Definition.Resources.Length > 0)
            return Invalid(place.Azure.StorageAccount is null ? $"This version needs a PostgreSQL database, and {place.Name} was created before Packboat had databases in Azure. Create a new environment."
                : $"This version needs a PostgreSQL database, and {place.Name} has no server for it. A workspace owner can add one under Environments.");
        var settings = await OciRuntimeEndpoints.LoadSettings(org, version.Id, place.Id, null, db, ct);
        var resolved = (settings?.Settings ?? ApplicationSettings.Empty).Resolve(saved.Definition);
        if (resolved.Missing is { Length: > 0 } missing) return Invalid($"No value for {string.Join(", ", missing)}. Add it under Environment values for {place.Name}.");
        if (settings?.Settings.CopiesProblem(saved.Definition) is { } crowded) return Invalid(crowded);
        var sites = AzureReleasePlan.Sites(saved.Definition);
        if (request.Site is { } chosen && !sites.Contains(chosen)) return Invalid("Only an HTTP service can have a public address.");

        var catalog = ComposerCatalog.Read(config, org);
        var sources = await OciRuntimeEndpoints.GrantedSourcesAsync(org, runner.Enabled, db, config, ct);
        var images = new Dictionary<string, string>();
        foreach (var service in resolved.Definition.Services)
        {
            var image = service.Image;
            foreach (var setting in service.Settings.Where(setting => !setting.Secret))
                if (catalog.CheckValue(image, setting.Name, setting.Value!) is { } wrong) return Invalid($"{service.Name} · {wrong}");
            var fitting = sources.Where(source => source.Supplies(image.Registry, image.Repository)).ToArray();
            if (fitting.Length == 0) return Invalid($"This workspace may no longer use the image source of {service.Name}.");
            if (!azure.CanPull(image.Registry, signIn: fitting.All(source => source.RegistryId is not null)))
                return Invalid($"Azure can’t reach the registry of {service.Name}. Use a public image or an Azure container registry.");
            try
            {
                if (await OciRegistry.FromFirstAsync(fitting, source => registries.ReviewAsync(org, source, image.Repository, image.Digest, "linux/amd64", ct)) is not { } artifact) return Invalid($"The image of {service.Name} no longer exists.");
                images[service.Name] = $"{artifact.Image}@{artifact.Digest}";
            }
            catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return Invalid($"{image.Registry} doesn’t give Packboat access to the image of {service.Name}.");
            }
            catch (Exception error) when (error is InvalidDataException or HttpRequestException)
            {
                return Invalid($"Container Apps needs a Linux AMD64 build of {service.Name}, and Packboat could not find one.");
            }
        }

        var site = request.Private ? null : request.Site ?? AzureReleasePlan.Site(saved.Definition, state.Current);
        var release = AzureReleasePlan.Build(saved with { Definition = resolved.Definition }, settings?.Version, site, state.Known, place.Id, place.Azure.Domain, images, place.Azure.Databases?.Host, state.Current, settings?.Settings.Scales);
        var secrets = AzureReleasePlan.Secrets(saved.Definition, release);
        var input = new AzureApplicationInput(version.Id, place.Id, release.Name, AzureApplicationAction.Deploy, release, state.Current, request.Replace, state.Failed);
        return Results.Ok(new
        {
            Ticket = ApplicationTickets(org, http, protection).Protect(PortalJson.Encode(new ReviewedApplication(input, secrets, state.Last?.Id)), TimeSpan.FromMinutes(30)),
            Environment = place.Name, release.Name, version.Version, From = state.Current?.Version.Version, Site = site, Sites = sites,
            Address = release.Services.FirstOrDefault(service => service.Public) is { } open ? $"https://{open.App}.{place.Azure.Domain}/" : null,
            Secrets = secrets, Values = resolved.Values,
            Services = release.Services.Select(service => new
            {
                service.Name, service.Image, service.Public, service.Copies, service.Cpu, service.Memory,
                Folder = service.Folder?.Path, Database = service.Database?.Name,
                Changes = state.Current?.Services.FirstOrDefault(old => old.Name == service.Name) is { } before ? AzureReleasePlan.Differences(before, service) : null
            }),
            Stops = state.Current?.Services.Where(old => release.Services.All(service => service.Name != old.Name)).Select(old => old.Name) ?? [],
            // The last attempt found that somebody changed these apps in Azure. Deploying needs an explicit yes to replace that.
            Changed = state.Last is { Status: CloudOperationStatus.Failed } failed ? AzureApplicationState.Progress(failed)?.Changed : null
        });
    }

    internal static async Task<IResult> DeployApplicationAsync(Guid org, DeployApplication request, HttpContext http, PortalDb db, CloudConnections connections,
        LocalBerthClient runner, IConfiguration config, IAzureApplicationAccess azure, IDataProtectionProvider protection, TimeProvider clock, CancellationToken ct)
    {
        ReviewedApplication review;
        try { review = PortalJson.Decode<ReviewedApplication>(ApplicationTickets(org, http, protection).Unprotect(request.Ticket ?? "")); }
        catch (CryptographicException) { return Conflict("This review expired. Review again."); }
        var input = review.Input;
        if ((await PlacesAsync(org, db, connections, ct)).Find(place => place.Id == input.EnvironmentId) is not { } place) return Results.NotFound();
        if ((await StateAsync(db, org, input.EnvironmentId, input.DefinitionId, ct)).Last?.Id != review.Last)
            return Conflict("This application changed after the review. Review again.");
        var supplied = request.Secrets ?? [];
        if (supplied.Any(secret => secret is null || secret.Value is not { Length: > 0 and <= 8192 } || review.Secrets.All(slot => (slot.Service, slot.Name) != (secret.Service, secret.Name))) ||
            supplied.DistinctBy(secret => (secret.Service, secret.Name)).Count() != supplied.Length)
            return Results.BadRequest(new { error = "Check the secret values." });
        if (review.Secrets.FirstOrDefault(slot => !slot.Saved && supplied.All(secret => (secret.Service, secret.Name) != (slot.Service, slot.Name))) is { } empty)
            return Results.BadRequest(new { error = $"Enter a value for {empty.Service} · {empty.Name}." });

        var release = input.Release!;
        // An operator can have taken a registry away since the review.
        var sources = await OciRuntimeEndpoints.GrantedSourcesAsync(org, runner.Enabled, db, config, ct);
        if (release.Services.FirstOrDefault(service => service.Image.Split('@')[0].Split('/', 2) is not [var registry, var repository] ||
            !sources.Any(source => source.Supplies(registry, repository))) is { } closed)
            return Conflict($"This workspace may no longer use the image source of {closed.Name}. Review again.");
        Task<string> WriteAsync(string service, string name, string value) =>
            azure.WriteSecretAsync(place.Connection, place.Azure, AzureApplication.SecretName(input.DefinitionId, service, name), value, ct);
        try
        {
            foreach (var secret in supplied)
            {
                var id = await WriteAsync(secret.Service, secret.Name, secret.Value);
                Change(secret.Service, service => service with { Secrets = [.. service.Secrets.Where(known => known.Name != secret.Name), new(secret.Name, id)] });
            }
            // Nobody needs to know a database password, so nobody types one.
            foreach (var service in release.Services.Where(service => service.Database is { Password: null }))
            {
                var (name, password) = (service.Database!.Name, RandomNumberGenerator.GetHexString(48, lowercase: true));
                var saved = await WriteAsync(service.Name, "database-password", password);
                var connection = await WriteAsync(service.Name, "database-connection", ResourceBinding.PostgresConnection(place.Azure.Databases!.Host, name, name, password));
                Change(service.Name, planned => planned.SignsInWith(saved, connection));
            }
        }
        catch (HostedTargetException error) { return Conflict(error.Message); }
        return await QueueApplicationAsync(db, place.Connection, org, input with { Release = release }, http, clock, ct);

        void Change(string name, Func<AzureService, AzureService> change) =>
            release = release with { Services = [.. release.Services.Select(service => service.Name == name ? change(service) : service)] };
    }

    private static async Task<IResult> ChangeApplicationAsync(Guid org, Guid environment, Guid definition, AzureApplicationAction action, ExpectedRelease expected,
        HttpContext http, CloudConnections connections, PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        if ((await PlacesAsync(org, db, connections, ct)).Find(place => place.Id == environment) is not { } place) return Results.NotFound();
        var state = await StateAsync(db, org, environment, definition, ct);
        // After a failed first deployment nothing runs, but its apps still exist and can be removed.
        var shown = state.Current ?? (action == AzureApplicationAction.Remove ? state.Known : null);
        if (shown is null) return Results.NotFound();
        if (shown.Id != expected.Release || state.Busy) return Conflict("This application changed. Refresh and try again.");
        if (action == AzureApplicationAction.Rollback && state.Previous is null) return Conflict("There is no previous version to go back to.");
        return await QueueApplicationAsync(db, place.Connection, org,
            new(definition, environment, shown.Name, action, action == AzureApplicationAction.Rollback ? state.Previous : null, shown, expected.Replace, state.Failed), http, clock, ct);
    }

    private static Task<IResult> QueueApplicationAsync(PortalDb db, CloudConnection connection, Guid org, AzureApplicationInput input,
        HttpContext http, TimeProvider clock, CancellationToken ct) =>
        QueueAsync(db, connection, CloudOperationKind.Application, CloudOperationStatus.DeployQueued,
            AzureApplication.Target(org, input.EnvironmentId, input.DefinitionId), input, http, clock, ct);

    internal static ITimeLimitedDataProtector ApplicationTickets(Guid org, HttpContext http, IDataProtectionProvider protection) =>
        OciRuntimeEndpoints.Tickets(org, http, protection).CreateProtector("azure-application.v1").ToTimeLimitedDataProtector();
}
