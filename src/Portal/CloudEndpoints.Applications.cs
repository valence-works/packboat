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
            AzureDeployments deployments, CancellationToken ct) => ChangeApplicationAsync(org, environment, definition, AzureApplicationAction.Rollback, expected, http, deployments, ct));
        changes.MapPost("/{environment:guid}/{definition:guid}/remove", (Guid org, Guid environment, Guid definition, ExpectedRelease expected, HttpContext http,
            AzureDeployments deployments, CancellationToken ct) => ChangeApplicationAsync(org, environment, definition, AzureApplicationAction.Remove, expected, http, deployments, ct));
    }

    private sealed record ExpectedRelease(Guid Release, bool Replace = false);
    private sealed record ApplicationReview(DefinitionReference Version, Guid EnvironmentId, string? Site = null, bool Private = false, bool Replace = false);
    private sealed record DeployApplication(string Ticket, ApplicationSecret[]? Secrets = null);

    private static async Task<IResult> ReadApplicationsAsync(Guid org, HttpContext http, AzureDeployments deployments, CancellationToken ct)
    {
        var places = await deployments.PlacesAsync(org, ct);
        var deployed = await deployments.ReadAsync(org, ct);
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

    // SQLite forgets that a time is UTC.
    private static DateTime? Utc(DateTime? time) => time is { } known ? DateTime.SpecifyKind(known, DateTimeKind.Utc) : null;

    /// <summary>What the canvas shows of one application. Everybody in the workspace may see this, so it has no settings, not even their names.</summary>
    private static async Task<IResult> ReadApplicationAsync(Guid org, Guid environment, Guid definition, PortalDb db, AzureDeployments deployments, HttpContext http, TimeProvider clock, CancellationToken ct)
    {
        var target = AzureApplication.Target(org, environment, definition);
        var state = await deployments.StateAsync(org, environment, definition, ct);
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

    private static async Task<IResult> ReviewApplicationAsync(Guid org, ApplicationReview request, HttpContext http, PortalDb db, AzureDeployments deployments,
        IDataProtectionProvider protection, CancellationToken ct)
    {
        if (request.Version is not { } version || await OciRuntimeEndpoints.LoadDefinition(org, version.Id, version.Version, db, ct) is not { } saved ||
            await deployments.PlaceAsync(org, request.EnvironmentId, ct) is not { } place) return Results.NotFound();
        var (plan, refusal) = await deployments.PlanAsync(org, saved, place, request.Site, request.Private, request.Replace, ct);
        if (plan is null) return refusal!.AsError();
        var (state, release) = (plan.State, plan.Reviewed.Input.Release!);
        return Results.Ok(new
        {
            Ticket = ApplicationTickets(org, http, protection).Protect(PortalJson.Encode(plan.Reviewed), TimeSpan.FromMinutes(30)),
            Environment = place.Name, release.Name, version.Version, From = state.Current?.Version.Version, plan.Site, plan.Sites, plan.Address,
            plan.Reviewed.Secrets, plan.Values,
            Services = release.Services.Select(service => new
            {
                service.Name, service.Image, service.Public, service.Copies, service.Cpu, service.Memory,
                Folder = service.Folder?.Path, Database = service.Database?.Name, Changes = plan.Differences(service)
            }),
            plan.Stops, Changed = plan.ChangedOutside is { Length: > 0 } changed ? changed : null
        });
    }

    private static async Task<IResult> DeployApplicationAsync(Guid org, DeployApplication request, HttpContext http, AzureDeployments deployments,
        IDataProtectionProvider protection, CancellationToken ct)
    {
        ReviewedApplication review;
        try { review = PortalJson.Decode<ReviewedApplication>(ApplicationTickets(org, http, protection).Unprotect(request.Ticket ?? "")); }
        catch (CryptographicException) { return Conflict("This review expired. Review again."); }
        if (await deployments.PlaceAsync(org, review.Input.EnvironmentId, ct) is not { } place) return Results.NotFound();
        return Queued(await deployments.DeployAsync(org, place, review, request.Secrets ?? [], Actor(http), ct));
    }

    private static async Task<IResult> ChangeApplicationAsync(Guid org, Guid environment, Guid definition, AzureApplicationAction action, ExpectedRelease expected,
        HttpContext http, AzureDeployments deployments, CancellationToken ct)
    {
        if (await deployments.PlaceAsync(org, environment, ct) is not { } place) return Results.NotFound();
        var state = await deployments.StateAsync(org, environment, definition, ct);
        if (AzureDeployments.Shown(state, action) is not { } shown) return Results.NotFound();
        return Queued(await deployments.ChangeAsync(org, place, definition, action, state, shown.Id == expected.Release, expected.Replace, Actor(http), ct));
    }

    private static ITimeLimitedDataProtector ApplicationTickets(Guid org, HttpContext http, IDataProtectionProvider protection) =>
        OciRuntimeEndpoints.Tickets(org, http, protection).CreateProtector("azure-application.v1").ToTimeLimitedDataProtector();
}
