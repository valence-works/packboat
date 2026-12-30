using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal.Api;

/// <summary>Deploys, rolls back and removes applications. That takes minutes, so the answer is a change that the sender can follow.</summary>
internal static class Deploying
{
    // Enough to see what happened lately, and never a slow answer after years of deployments.
    private const int History = 100;

    public static void MapDeploying(this IEndpointRouteBuilder api)
    {
        var deployment = api.MapGroup("/applications/{application}/environments/{environment}").WithTags("Deployments");
        var reading = deployment.MapGroup("").RequirePermission(Permission.ApplicationsRead).Refuses(StatusCodes.Status404NotFound);
        reading.MapGet("", ReadAsync).WithSummary("Shows what runs of an application in an environment").Produces<Deployment>();
        reading.MapGet("/changes", ChangesAsync).WithSummary($"Lists the last {History} deployments, rollbacks and removals, newest first").Produces<DeploymentChange[]>();
        reading.MapGet("/changes/{change:guid}", ProgressAsync).WithSummary("Shows how far a change is").Produces<DeploymentChange>();

        var changing = deployment.MapGroup("").RequirePermission(Permission.ApplicationsDeploy)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
        changing.MapPost("/check", CheckAsync).WithSummary("Shows what a deployment would do, and changes nothing").Produces<PlannedDeployment>().ExplainsTrouble();
        changing.MapPost("/deploy", DeployAsync).WithSummary("Brings a version to an environment").Produces<DeploymentChange>(StatusCodes.Status202Accepted).ExplainsTrouble();
        changing.MapPost("/rollback", (string application, string environment, RollBackApplication? input, HttpContext http, PortalDb db, AzureDeployments deployments, CancellationToken ct) =>
                ChangeAsync(AzureApplicationAction.Rollback, input?.From, input?.Replace ?? false, http, db, deployments, ct))
            .WithSummary("Goes back to the deployment before").Produces<DeploymentChange>(StatusCodes.Status202Accepted);
        changing.MapPost("/remove", (string application, string environment, RemoveApplication? input, HttpContext http, PortalDb db, AzureDeployments deployments, CancellationToken ct) =>
                ChangeAsync(AzureApplicationAction.Remove, input?.From, input?.Replace ?? false, http, db, deployments, ct))
            .WithSummary("Takes an application away from an environment").Produces<DeploymentChange>(StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> ReadAsync(string application, string environment, HttpContext http, AzureDeployments deployments, CancellationToken ct) =>
        (await deployments.ReadAsync(http.Caller().OrganizationId, ct, [Target(http)])) is [var deployed] ? Results.Ok(Describe(deployed, environment)) : NotDeployed(http, StatusCodes.Status404NotFound).AsResult();

    private static async Task<IResult> ChangesAsync(string application, string environment, HttpContext http, PortalDb db, CancellationToken ct) =>
        Results.Ok((await Changes(http, db).OrderByDescending(row => row.RequestedUtc).Take(History).ToListAsync(ct)).Select(Describe));

    private static async Task<IResult> ProgressAsync(string application, string environment, Guid change, HttpContext http, PortalDb db, CancellationToken ct) =>
        await Changes(http, db).SingleOrDefaultAsync(row => row.Id == change, ct) is { } row ? Results.Ok(Describe(row))
            : new Refusal(StatusCodes.Status404NotFound, "unknown-change", $"There is no change {change} of {application} in {environment}.").AsResult();

    private static async Task<IResult> CheckAsync(string application, string environment, DeployApplication? input, HttpContext http, PortalDb db, AzureDeployments deployments, CancellationToken ct)
    {
        input ??= new();
        var (_, plan, refusal, origin) = await PlanAsync(input, http, db, deployments, ct);
        if (plan is null) return refusal!.AsResult();
        if (AzureDeployments.Problem(plan.Reviewed.Secrets, Secrets(input)) is { } wrong) return wrong.AsResult();
        var release = plan.Reviewed.Input.Release!;
        // Everywhere else, the values in the file of a version and those of an environment take these permissions.
        bool Sees(bool fromEnvironment) => http.Caller().Permissions.Contains(fromEnvironment ? Permission.SettingsEdit : Permission.ApplicationsEdit);
        return Results.Ok(new PlannedDeployment(release.Version.Version, plan.State.Current?.Version.Version, plan.Site, plan.Sites, plan.Address,
            [.. release.Services.Select(service => (Service: service, Changes: plan.Differences(service)))
                .Select(row => new PlannedService(row.Service.Name, row.Service.Image, row.Service.Copies, row.Changes is null, row.Changes ?? [], row.Service.Cpu, row.Service.Memory,
                    row.Service.Folder?.Path, row.Service.Database?.Name))],
            [.. plan.Stops], [.. plan.Reviewed.Secrets.Select(secret => new NeededSecret(secret.Service, secret.Name, secret.Saved, origin?.Ask.About(secret.Service, secret.Name)))], plan.ChangedOutside,
            [.. plan.Values.Select(value => new PlannedSetting(value.Service, value.Name, value.PublicAddress || Sees(value.FromEnvironment) ? value.Value : null, value.FromEnvironment, value.PublicAddress))], plan.Fingerprint));
    }

    private static async Task<IResult> DeployAsync(string application, string environment, DeployApplication? input, HttpContext http, PortalDb db, AzureDeployments deployments, CancellationToken ct)
    {
        input ??= new();
        var (place, plan, refusal, _) = await PlanAsync(input, http, db, deployments, ct);
        if (plan is null) return refusal!.AsResult();
        if (input.BasedOn is { } seen && seen != plan.Fingerprint) return AzureDeployments.Outdated.AsResult();
        return await FollowAsync(await deployments.DeployAsync(http.Caller().OrganizationId, place!, plan.Reviewed, Secrets(input), http.Caller().Name, ct), http, db, ct);
    }

    // A service without secrets can be null here, because JSON can say that.
    private static ApplicationSecret[] Secrets(DeployApplication input) =>
        [.. (input.Secrets ?? []).SelectMany(service => (service.Value ?? []).Select(secret => new ApplicationSecret(service.Key, secret.Key, secret.Value)))];

    private static async Task<IResult> ChangeAsync(AzureApplicationAction action, Guid? from, bool replace, HttpContext http, PortalDb db, AzureDeployments deployments, CancellationToken ct)
    {
        var (organization, id) = (http.Caller().OrganizationId, http.Named(NamedKind.Application).Id);
        var (place, refusal) = await PlaceAsync(http, deployments, ct);
        if (place is null) return refusal!.AsResult();
        var state = await deployments.StateAsync(organization, place.Id, id, ct);
        if (AzureDeployments.Shown(state, action) is null) return (state.Busy ? AzureDeployments.StillBusy : NotDeployed(http, StatusCodes.Status409Conflict)).AsResult();
        return await FollowAsync(await deployments.ChangeAsync(organization, place, id, action, state, from is null || from == (state.BroughtBy ?? state.Last?.Id), replace, http.Caller().Name, ct), http, db, ct);
    }

    private static async Task<(Place? Place, DeploymentPlan? Plan, Refusal? Refusal, TemplateOrigin? Origin)> PlanAsync(DeployApplication input, HttpContext http, PortalDb db, AzureDeployments deployments, CancellationToken ct)
    {
        var (organization, application) = (http.Caller().OrganizationId, http.Named(NamedKind.Application));
        if (input is { Private: true, PublicService: not null }) return (null, null, Refusal.Invalid(AzureDeployments.NoPublicService, "Choose a public service or make the application private, not both."), null);
        var (place, refusal) = await PlaceAsync(http, deployments, ct);
        if (place is null) return (null, null, refusal, null);
        var saved = input.Version is { } version ? await OciRuntimeEndpoints.LoadDefinition(organization, application.Id, version, db, ct) : await OciRuntimeEndpoints.LatestDefinition(organization, application.Id, db, ct);
        if (saved is null) return (null, null, Reading.UnknownVersion(application.Name, input.Version!.Value), null);
        var (plan, reason) = await deployments.PlanAsync(organization, saved, place, input.PublicService, input.Private, input.Replace, ct);
        return (place, plan, reason, saved.Origin);
    }

    private static async Task<(Place? Place, Refusal? Refusal)> PlaceAsync(HttpContext http, AzureDeployments deployments, CancellationToken ct)
    {
        var environment = http.Named(NamedKind.Environment);
        return await deployments.PlaceAsync(http.Caller().OrganizationId, environment.Id, ct) is { } place ? (place, null)
            : (null, Refusal.Conflict("not-connected", $"Packboat can't change {environment.Name} now. Its connection to Azure was changed or removed, or it isn't finished."));
    }

    private static async Task<IResult> FollowAsync((Guid? Operation, Refusal? Refusal) queued, HttpContext http, PortalDb db, CancellationToken ct)
    {
        if (queued.Refusal is { } refusal) return refusal.AsResult();
        var change = Describe(await Changes(http, db).SingleAsync(row => row.Id == queued.Operation, ct));
        return Results.Accepted($"{PublicApi.Path}/applications/{http.Named(NamedKind.Application).Name}/environments/{http.Named(NamedKind.Environment).Name}/changes/{change.Id}", change);
    }

    private static Refusal NotDeployed(HttpContext http, int status) =>
        new(status, "not-deployed", $"{http.Named(NamedKind.Application).Name} isn't deployed to {http.Named(NamedKind.Environment).Name}.");

    private static string Target(HttpContext http) => AzureApplication.Target(http.Caller().OrganizationId, http.Named(NamedKind.Environment).Id, http.Named(NamedKind.Application).Id);

    private static IQueryable<CloudOperation> Changes(HttpContext http, PortalDb db)
    {
        var (organization, target) = (http.Caller().OrganizationId, Target(http));
        return db.CloudOperations.AsNoTracking().Where(row => row.OrganizationId == organization && row.Kind == CloudOperationKind.Application && row.Target == target);
    }

    internal static Deployment Describe(DeployedApplication row, string environment)
    {
        var (state, last) = (row.State, row.State.Last!);
        var health = row.Check?.Services.ToDictionary(service => service.Service);
        return new(environment, state.Current?.Version.Version, state.BroughtBy, state.Previous?.Version.Version, state.Address, state.FirstPage, Read(row.Check?.State),
            Describe(last),
            [.. (state.Current?.Services ?? []).Select(service =>
            {
                var check = health?.GetValueOrDefault(service.Name);
                return new DeployedService(service.Name, service.Image, service.Copies, Read((HealthReading?)check?.State), check?.Reason);
            })]);
    }

    private static Health? Read(HealthReading? reading) => reading switch
    {
        null => null,
        HealthReading.Ready => Health.Ready,
        HealthReading.Degraded => Health.Degraded,
        HealthReading.Down => Health.Down,
        HealthReading.Checking => Health.Checking,
        _ => Health.Unknown
    };

    private static DeploymentChange Describe(CloudOperation row)
    {
        var (input, progress) = (PortalJson.Decode<AzureApplicationInput>(row.Input), AzureApplicationState.Progress(row));
        return new(row.Id, input.Action switch
            {
                AzureApplicationAction.Deploy => ChangeKind.Deploy,
                AzureApplicationAction.Rollback => ChangeKind.Rollback,
                _ => ChangeKind.Remove
            }, input.Release?.Version.Version, row.Status switch
            {
                CloudOperationStatus.Succeeded => ChangeStatus.Succeeded,
                CloudOperationStatus.Failed => ChangeStatus.Failed,
                _ => ChangeStatus.Running
            }, row.Actor, Reading.Utc(row.RequestedUtc), row.CompletedUtc is { } completed ? Reading.Utc(completed) : null, row.Error, progress?.Changed ?? [],
            [.. (progress?.Services ?? []).Select(service => new ServiceProgress(service.Service, service.State switch
            {
                AzureServiceState.Waiting => ServiceState.Waiting,
                AzureServiceState.Starting => ServiceState.Starting,
                AzureServiceState.Healthy => ServiceState.Healthy,
                AzureServiceState.Serving => ServiceState.Serving,
                AzureServiceState.Stopped => ServiceState.Stopped,
                AzureServiceState.Failed => ServiceState.Failed,
                _ => ServiceState.Unknown
            }, service.Detail))]);
    }
}
