using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>What somebody agreed to deploy. The portal keeps it in a ticket between the review and the yes.</summary>
/// <param name="Last">The last change that the review knew about.</param>
internal sealed record ReviewedApplication(AzureApplicationInput Input, AzureSecretSlot[] Secrets, Guid? Last);
internal sealed record ApplicationSecret(string Service, string Name, string Value);

/// <summary>What a deployment would do.</summary>
/// <param name="Site">The service with the public address.</param>
/// <param name="Sites">The services that could have it.</param>
internal sealed record DeploymentPlan(ReviewedApplication Reviewed, AzureApplicationState State, ResolvedSetting[] Values, string? Site, string[] Sites, string Domain)
{
    private AzureService[] After => Reviewed.Input.Release!.Services;
    public string? Address => After.FirstOrDefault(service => service.Public) is { } open ? AzureApplication.PublicAddress(open.App, Domain) + "/" : null;
    /// <summary>The services that run now and won't afterwards.</summary>
    public IEnumerable<string> Stops => State.Current?.Services.Where(old => After.All(service => service.Name != old.Name)).Select(old => old.Name) ?? [];
    /// <summary>The last attempt found that somebody changed these services in Azure. Deploying needs an explicit yes to replace that.</summary>
    public string[] ChangedOutside => State.Last is { Status: CloudOperationStatus.Failed } failed ? AzureApplicationState.Progress(failed)?.Changed ?? [] : [];
    /// <summary>Is the same for as long as a new plan would do the same. So a program can say what it saw, and nobody has to keep that.</summary>
    public string Fingerprint => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
        // Every plan has a new ID, and that means nothing.
        PortalJson.Encode(Reviewed with { Input = Reviewed.Input with { Release = Reviewed.Input.Release! with { Id = Guid.Empty } } }))));
    /// <returns>Null for a service that doesn't run yet.</returns>
    public string[]? Differences(AzureService service) => State.Current?.Services.FirstOrDefault(old => old.Name == service.Name) is { } before ? AzureReleasePlan.Differences(before, service) : null;
}

/// <summary>An environment in Azure that is ready for applications.</summary>
internal sealed record Place(Guid Id, string Name, AzureEnvironment Azure, CloudConnection Connection);

/// <param name="Input">What the last change asked for.</param>
/// <param name="Check">Null when nothing should run, or while a change is going on. A change says itself how far it is.</param>
internal sealed record DeployedApplication(AzureApplicationInput Input, AzureApplicationState State, DeploymentCheck? Check)
{
    /// <summary>Somebody removed it, and that worked. Its files, databases and secrets are still in Azure.</summary>
    public bool Removed => State is { Current: null, Last.Status: CloudOperationStatus.Succeeded };
}

internal sealed record DeploymentCheck(HealthReading State, DateTime? CheckedUtc, ServiceHealth[] Services);

/// <summary>Plans and starts changes of applications in Azure, for the portal and for the API. The worker carries them out.</summary>
internal sealed class AzureDeployments(PortalDb db, CloudConnections connections, OciRegistry registries, LocalBerthClient runner, IAzureApplicationAccess azure,
    IConfiguration config, TimeProvider clock)
{
    public const string Busy = "busy", NoPublicService = "invalid-public-service", NoDatabaseServer = "no-database-server";
    public static readonly Refusal Outdated = Refusal.Conflict("changed", "Something changed since you looked at this. Check it again before you deploy.");
    public static readonly Refusal StillBusy = Refusal.Conflict(Busy, "A change to this application is still running. Wait until it is done.");

    /// <summary>Environments that Pulumi finished and whose cloud connection is still the approved one.</summary>
    public async Task<List<Place>> PlacesAsync(Guid org, CancellationToken ct)
    {
        var rows = await db.ServiceEnvironments.AsNoTracking().Where(row => row.OrganizationId == org && row.ExecutionTargetId != null).OrderBy(row => row.NameKey).ToListAsync(ct);
        var created = (await CloudEndpoints.Operations(db, org, CloudOperationKind.Environment).Where(row => row.Status == CloudOperationStatus.Succeeded).ToListAsync(ct))
            .GroupBy(row => row.Target).ToDictionary(group => group.Key, group => group.First());
        var allowed = (await connections.ForOrganizationAsync(db, org, ct)).ToDictionary(row => row.Id);
        return [.. rows.Where(row => row.ExecutionTargetId == AzureEnvironment.TargetId(row.Id)).Select(row =>
            created.GetValueOrDefault(CloudRequests.Target(org, row.Id)) is { Result: { } result } job && allowed.GetValueOrDefault(job.ConnectionId) is { } connection &&
            connection.ScopeHash == job.ScopeHash ? new Place(row.Id, row.Name, PortalJson.Decode<AzureEnvironment>(result), connection) : null).OfType<Place>()];
    }

    public async Task<Place?> PlaceAsync(Guid org, Guid environment, CancellationToken ct) => (await PlacesAsync(org, ct)).Find(place => place.Id == environment);

    public async Task<AzureApplicationState> StateAsync(Guid org, Guid environment, Guid definition, CancellationToken ct)
    {
        var target = AzureApplication.Target(org, environment, definition);
        return AzureApplicationState.From(await AzureApplicationState.Telling(db, org).Where(row => row.Target == target).ToListAsync(ct));
    }

    /// <summary>Every application in every environment of this organization. One that was removed is gone, unless its removal still needs attention.</summary>
    /// <param name="targets">Only these applications in these environments, if given.</param>
    public async Task<List<DeployedApplication>> ReadAsync(Guid org, CancellationToken ct, string[]? targets = null) => [.. (await ReadAllAsync(org, ct, targets)).Where(row => !row.Removed)];

    /// <summary>The same, with the ones that were removed.</summary>
    public async Task<List<DeployedApplication>> ReadAllAsync(Guid org, CancellationToken ct, string[]? targets = null)
    {
        var (telling, health) = (AzureApplicationState.Telling(db, org), db.ApplicationHealth.AsNoTracking().Where(row => row.OrganizationId == org));
        if (targets is not null) (telling, health) = (telling.Where(row => targets.Contains(row.Target)), health.Where(row => targets.Contains(row.Target)));
        var operations = (await telling.ToListAsync(ct)).ToLookup(row => row.Target);
        var checks = await health.ToDictionaryAsync(row => row.Target, ct);
        return [.. operations.Select(group => (Input: PortalJson.Decode<AzureApplicationInput>(group.First().Input), State: AzureApplicationState.From(group)))
            .Select(row => new DeployedApplication(row.Input, row.State, Check(row.State)))];

        DeploymentCheck? Check(AzureApplicationState state)
        {
            if (state.Current is null || state.Busy) return null;
            var row = checks.GetValueOrDefault(state.Last!.Target);
            var (reading, report) = ApplicationHealth.Read(row, state.Current.Id, state.Last.CompletedUtc ?? state.Last.RequestedUtc, clock.GetUtcNow().UtcDateTime);
            return new(reading, row?.CheckedUtc, report?.Services ?? []);
        }
    }

    /// <summary>Checks everything that can be known before a deployment, and changes nothing.</summary>
    /// <param name="site">The service that gets the public address. Null keeps the current one, or takes the only one that fits.</param>
    public async Task<(DeploymentPlan? Plan, Refusal? Refusal)> PlanAsync(Guid org, SavedDefinition saved, Place place, string? site, bool isPrivate, bool replace, CancellationToken ct)
    {
        static (DeploymentPlan?, Refusal?) Invalid(string message, string code = "cannot-deploy") => (null, Refusal.Invalid(code, message));
        var version = saved.Reference;
        var state = await StateAsync(org, place.Id, version.Id, ct);
        if (state.Busy) return (null, StillBusy);
        if (AzureReleasePlan.Problem(saved.Definition) is { } problem) return Invalid(problem);
        if (CommandsOff(org, saved.Definition.Services.Select(service => service.Command))) return Invalid(StartCommand.Off);
        if (place.Azure.StorageAccount is null && saved.Definition.Services.FirstOrDefault(service => service.Mount is not null) is { } keeper)
            return Invalid($"{keeper.Name} keeps files, and {place.Name} was created before Packboat had file storage in Azure. Create a new environment.");
        if (place.Azure.Databases is null && saved.Definition.Resources.Length > 0)
            return Invalid(place.Azure.StorageAccount is null ? $"This version needs a PostgreSQL database, and {place.Name} was created before Packboat had databases in Azure. Create a new environment."
                : $"This version needs a PostgreSQL database, and {place.Name} has no server for it. A workspace owner can add one under Environments.", NoDatabaseServer);
        var settings = await OciRuntimeEndpoints.LoadSettings(org, version.Id, place.Id, null, db, ct);
        var resolved = (settings?.Settings ?? ApplicationSettings.Empty).Resolve(saved.Definition);
        if (resolved.Missing is { Length: > 0 } missing) return Invalid($"No value for {string.Join(", ", missing)}. Add it under Environment values for {place.Name}.", "missing-setting");
        if (KnownImages.MissingDatabase(resolved.Definition) is { } lost) return Invalid(lost);
        if (settings?.Settings.CopiesProblem(saved.Definition) is { } crowded) return Invalid(crowded);
        var sites = AzureReleasePlan.Sites(saved.Definition);
        if (site is { } chosen && !sites.Contains(chosen)) return Invalid("Only an HTTP service can have a public address.", NoPublicService);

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
                return (null, Refusal.Conflict("registry-denied", $"{image.Registry} doesn’t give Packboat access to the image of {service.Name}."));
            }
            catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.NotFound)
            {
                return Invalid($"The image of {service.Name} no longer exists.");
            }
            catch (UnsuitableImageException)
            {
                return Invalid($"Container Apps needs a Linux AMD64 build of {service.Name}, and Packboat could not find one.");
            }
        }

        var open = isPrivate ? null : site ?? AzureReleasePlan.Site(saved.Definition, state.Current);
        var release = AzureReleasePlan.Build(saved with { Definition = resolved.Definition }, settings?.Version, open, state.Known, place.Id, place.Azure.Domain, images, place.Azure.Databases?.Host, state.Current, settings?.Settings.Scales);
        if (release.Services.FirstOrDefault(service => service.Database is { LacksUrl: true }) is { } older)
            return Invalid($"The database of {older.Name} is from before Packboat offered a url, and nobody can read its password back. Use host, name, user and password instead.");
        var secrets = AzureReleasePlan.Secrets(saved.Definition, release);
        var input = new AzureApplicationInput(version.Id, place.Id, release.Name, AzureApplicationAction.Deploy, release, state.Current, replace, state.Failed);
        // Only the release knows the address, because a service keeps the one that it had.
        ResolvedSetting[] values = [.. resolved.Values.Select(value => value.Value == "" && release.Services.Single(service => service.Name == value.Service)
            .Variables.First(variable => variable.Name == value.Name).Value is { Length: > 0 } address ? new(value.Service, value.Name, address, FromEnvironment: false, PublicAddress: true) : value)];
        return (new(new(input, secrets, state.Last?.Id), state, values, open, sites, place.Azure.Domain), null);
    }

    /// <summary>What is wrong with these values. One that is still missing is not, because a check may leave them out.</summary>
    public static Refusal? Problem(AzureSecretSlot[] slots, ApplicationSecret[] supplied)
    {
        if (supplied.FirstOrDefault(secret => secret is not null && slots.All(slot => (slot.Service, slot.Name) != (secret.Service, secret.Name))) is { } unknown)
            return Refusal.Invalid("unknown-secret", $"This version has no secret {unknown.Name} in {unknown.Service}.");
        return supplied.Any(secret => secret?.Value is not { Length: > 0 and <= 8192 }) || supplied.DistinctBy(secret => (secret.Service, secret.Name)).Count() != supplied.Length
            ? Refusal.Invalid("invalid-secret", "Check the secret values. Each needs 1 to 8,192 characters.") : null;
    }

    public async Task<(Guid? Operation, Refusal? Refusal)> DeployAsync(Guid org, Place place, ReviewedApplication review, ApplicationSecret[] supplied, string actor, CancellationToken ct)
    {
        var input = review.Input;
        if ((await StateAsync(org, input.EnvironmentId, input.DefinitionId, ct)).Last?.Id != review.Last)
            return Refused(Refusal.Conflict("changed", "This application changed in the meantime. Look at it again before you deploy."));
        if (Problem(review.Secrets, supplied) is { } problem) return Refused(problem);
        if (review.Secrets.FirstOrDefault(slot => !slot.Saved && supplied.All(secret => (secret.Service, secret.Name) != (slot.Service, slot.Name))) is { } empty)
            return Refused(Refusal.Invalid("missing-secret", $"Enter a value for {empty.Service} · {empty.Name}."));

        var release = input.Release!;
        // An operator can have taken a registry away since the review.
        var sources = await OciRuntimeEndpoints.GrantedSourcesAsync(org, runner.Enabled, db, config, ct);
        if (release.Services.FirstOrDefault(service => service.Image.Split('@')[0].Split('/', 2) is not [var registry, var repository] ||
            !sources.Any(source => source.Supplies(registry, repository))) is { } closed)
            return Refused(Refusal.Conflict("changed", $"This workspace may no longer use the image source of {closed.Name}. Look at the application again before you deploy."));
        if (CommandsOff(org, release.Services.Select(service => service.Command))) return Refused(Refusal.Conflict("changed", StartCommand.Off));
        Task<string> WriteAsync(string service, string name, string value) =>
            azure.WriteSecretAsync(place.Connection, place.Azure, AzureApplication.SecretName(input.DefinitionId, service, name), value, ct);
        try
        {
            foreach (var secret in supplied)
            {
                var id = await WriteAsync(secret.Service, secret.Name, secret.Value);
                Change(secret.Service, service => service with { Secrets = [.. service.Secrets.Where(known => known.Name != secret.Name), new(secret.Name, id)] });
            }
            foreach (var password in release.Services.SelectMany(service => service.Passwords ?? []).Select(use => use.Password).Distinct().Except((release.Passwords ?? []).Select(made => made.Name)).ToArray())
            {
                var id = await azure.WriteSecretAsync(place.Connection, place.Azure, AzureApplication.PasswordName(input.DefinitionId, password), RandomNumberGenerator.GetHexString(48, lowercase: true), ct);
                release = release with
                {
                    Passwords = [.. release.Passwords ?? [], new(password, id)],
                    Services = [.. release.Services.Select(service => service with { Secrets = [.. service.Secrets, .. (service.Passwords ?? []).Where(use => use.Password == password).Select(use => new AzureSecret(use.Setting, id))] })]
                };
            }
            // Nobody needs to know a database password, so nobody types one.
            foreach (var service in release.Services.Where(service => service.Database is { Password: null }))
            {
                var (name, password) = (service.Database!.Name, RandomNumberGenerator.GetHexString(48, lowercase: true));
                var saved = await WriteAsync(service.Name, "database-password", password);
                var connection = await WriteAsync(service.Name, "database-connection", ResourceBinding.PostgresConnection(place.Azure.Databases!.Host, name, name, password));
                var url = await WriteAsync(service.Name, "database-url", ResourceBinding.PostgresUrl(place.Azure.Databases!.Host, name, name, password, encrypted: true));
                Change(service.Name, planned => planned.SignsInWith(saved, connection, url));
            }
        }
        catch (HostedTargetException error)
        {
            return Refused(error.Temporary ? new(StatusCodes.Status503ServiceUnavailable, "unreachable", error.Message) : Refusal.Conflict("cannot-store-secret", error.Message));
        }
        return await QueueAsync(org, place, input with { Release = release }, actor, ct);

        void Change(string name, Func<AzureService, AzureService> change) =>
            release = release with { Services = [.. release.Services.Select(service => service.Name == name ? change(service) : service)] };
        static (Guid?, Refusal?) Refused(Refusal refusal) => (null, refusal);
    }

    /// <summary>What a rollback or a removal starts from. After a failed first deployment nothing runs, but its apps still exist and can be removed.</summary>
    public static AzureRelease? Shown(AzureApplicationState state, AzureApplicationAction action) =>
        state.Current ?? (action == AzureApplicationAction.Remove && state.Last is not { Status: CloudOperationStatus.Succeeded } ? state.Known : null);

    /// <summary>Goes back to the previous version, or removes the application.</summary>
    /// <param name="expected">Whether <paramref name="state"/> is what the sender wants to leave.</param>
    public async Task<(Guid? Operation, Refusal? Refusal)> ChangeAsync(Guid org, Place place, Guid definition, AzureApplicationAction action, AzureApplicationState state,
        bool expected, bool replace, string actor, CancellationToken ct)
    {
        var shown = Shown(state, action)!;
        if (state.Busy) return (null, StillBusy);
        if (!expected) return (null, Refusal.Conflict("changed", "This application changed in the meantime. Look at it again before you change it."));
        if (action == AzureApplicationAction.Rollback && state.Previous is null) return (null, Refusal.Conflict("no-previous-version", "There is no previous version to go back to."));
        if (action == AzureApplicationAction.Rollback && CommandsOff(org, state.Previous!.Services.Select(service => service.Command))) return (null, Refusal.Conflict("cannot-roll-back", StartCommand.Off));
        // A later deployment looks at this one, and must find the passwords that programs keep in their files.
        var made = AzureReleasePlan.Passwords(state.Known, state.Current, state.Previous);
        var next = action == AzureApplicationAction.Rollback ? state.Previous! with { Passwords = made } : null;
        return await QueueAsync(org, place, new(definition, place.Id, shown.Name, action, next, shown with { Passwords = made }, replace, state.Failed), actor, ct);
    }

    private bool CommandsOff(Guid org, IEnumerable<string[]?> commands) => commands.Any(command => command is not null) && !StartCommand.Allowed(org, config["Workspace:DevelopmentRegistry"], config);

    private Task<(Guid? Operation, Refusal? Refusal)> QueueAsync(Guid org, Place place, AzureApplicationInput input, string actor, CancellationToken ct) =>
        CloudEndpoints.QueueOperationAsync(db, place.Connection, CloudOperationKind.Application, CloudOperationStatus.DeployQueued,
            AzureApplication.Target(org, input.EnvironmentId, input.DefinitionId), input, actor, clock, ct);
}
