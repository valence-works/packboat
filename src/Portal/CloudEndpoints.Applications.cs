using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>Deploys saved versions to environments in Azure. The worker does the rollout, the public API plans it, and this reads.</summary>
internal static partial class CloudEndpoints
{
    public static void MapAzureApplications(this RouteGroupBuilder runtime)
    {
        var azure = runtime.MapGroup("/azure-applications");
        var changes = azure.MapGroup("").RequirePermission(Permission.ApplicationsDeploy);
        azure.MapGet("", ReadApplicationsAsync);
        azure.MapGet("/{environment:guid}/{definition:guid}", ReadApplicationAsync);
        // A program can print a secret, so only somebody who could also read it from a new version sees its output.
        changes.MapGet("/{environment:guid}/{definition:guid}/output", ReadOutputAsync);
        // An address is personal, and only somebody who can change it needs to see it.
        changes.MapGet("/{environment:guid}/{definition:guid}/mail", ReadMailAsync);
        changes.MapPost("/{environment:guid}/{definition:guid}/mail", ChangeMailAsync);
    }

    private static async Task<IResult> ReadApplicationsAsync(Guid org, HttpContext http, PortalDb db, AzureDeployments deployments, TimeProvider clock, CancellationToken ct)
    {
        var places = await deployments.PlacesAsync(org, ct);
        // Without its cloud connection an environment takes no deployments, but it still holds what an application left there.
        var existing = await db.ServiceEnvironments.AsNoTracking().Where(row => row.OrganizationId == org).Select(row => new { row.Id, row.Name, row.ExecutionTargetId }).ToListAsync(ct);
        var created = await Operations(db, org, CloudOperationKind.Environment).Where(row => row.Status == CloudOperationStatus.Succeeded).Select(row => row.Target).Distinct().ToListAsync(ct);
        var deployed = (await deployments.ReadAllAsync(org, ct)).ToLookup(row => row.Removed);
        var applications = await Names.ReadPlannedAsync(db, org, NamedKind.Application, ct);
        var environments = await Names.ReadPlannedAsync(db, org, NamedKind.Environment, ct);
        return Results.Ok(new
        {
            CanManage = http.Can(Permission.ApplicationsDeploy),
            // The clock of a browser can be wrong, and the time that a step takes must not be.
            NowUtc = clock.GetUtcNow().UtcDateTime,
            Environments = places.Select(place => new { place.Id, place.Name, ShortName = environments[place.Id], place.Azure.Domain, Databases = place.Azure.Databases?.Host, CanAddDatabases = place.Azure.StorageAccount is not null }),
            Unreachable = existing.Where(row => row.ExecutionTargetId == AzureEnvironment.TargetId(row.Id) && created.Contains(CloudRequests.Target(org, row.Id)) && !places.Exists(place => place.Id == row.Id))
                .OrderBy(row => row.Name).Select(row => new { row.Id, row.Name }),
            Applications = deployed[false].Select(row => new
            {
                row.Input.DefinitionId, row.Input.EnvironmentId, row.Input.Name,
                Environment = places.Find(place => place.Id == row.Input.EnvironmentId)?.Name,
                // What the public API calls them. The environment has none when it is gone.
                ShortName = applications.GetValueOrDefault(row.Input.DefinitionId), EnvironmentShortName = environments.GetValueOrDefault(row.Input.EnvironmentId),
                BroughtBy = row.State.BroughtBy ?? row.State.Last!.Id, TookSeconds = (int?)row.State.Took?.TotalSeconds,
                Release = (row.State.Current ?? row.State.Known)?.Id, Current = Summary(row.State.Current), Previous = Summary(row.State.Previous), row.State.Address, row.State.FirstPage, row.State.Busy,
                Operation = Describe(row.State.Last!), Health = Health(row.Check)
            }).OrderBy(row => row.Name).ThenBy(row => row.Environment),
            // An environment that is still there keeps their files, databases and secrets.
            Removed = from row in deployed[true]
                join place in existing on row.Input.EnvironmentId equals place.Id
                orderby place.Name
                select new { row.Input.DefinitionId, row.Input.EnvironmentId, Environment = place.Name }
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
                Services = (progress?.Services ?? []).Select(service => new { service.Service, State = service.State.ToString(), service.Detail, SinceUtc = Utc(service.SinceUtc) }), progress?.Changed
            };
        }
    }

    /// <summary>The last lines about every service during the last deployment.</summary>
    private static async Task<IResult> ReadOutputAsync(Guid org, Guid environment, Guid definition, HttpContext http, PortalDb db, CancellationToken ct)
    {
        var target = AzureApplication.Target(org, environment, definition);
        var last = await db.CloudOperations.AsNoTracking().Where(row => row.OrganizationId == org && row.Kind == CloudOperationKind.Application && row.Target == target)
            .OrderByDescending(row => row.RequestedUtc).Select(row => (Guid?)row.Id).FirstOrDefaultAsync(ct);
        if (last is null) return Results.NotFound();
        var rows = await db.ApplicationOutputs.AsNoTracking().Where(row => row.OperationId == last).OrderBy(row => row.Service).ToListAsync(ct);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new
        {
            Operation = last,
            Services = rows.Select(row => new { row.Service, Lines = PortalJson.Decode<OutputLine[]>(row.Lines)
                .Select(line => new { AtUtc = Utc(line.AtUtc), Source = line.Source.ToString(), line.Text, line.Problem, line.Copy }) })
        });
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
        var now = clock.GetUtcNow().UtcDateTime;
        var past = AzureApplicationPast.From(changes, periods, check, now);
        var manage = http.Can(Permission.ApplicationsEdit);
        return Results.Ok(new
        {
            NowUtc = now, Version = release.Version.Version,
            Services = release.Services.Select(service => new { service.Name, Image = service.Image.Split('@')[0], service.Http }),
            Resources = saved?.Definition.Resources ?? [],
            Connections = (saved?.Definition.Connections ?? []).Select(link => new { link.Consumer, link.Provider, Variable = manage ? link.Variable : null }).Distinct(),
            saved?.Layout, LiveUtc = Utc(past.LiveUtc), past.Deployed, past.Suspect, WatchedUtc = Utc(past.WatchedUtc), Unwatched = past.Unwatched.Select(blank => new { SinceUtc = Utc(blank.SinceUtc), UntilUtc = Utc(blank.UntilUtc) }),
            Before = past.Before is { } before ? new { before.Version, SinceUtc = Utc(before.SinceUtc) } : null,
            Troubles = past.Troubles.Select(row => new { row.Service, SinceUtc = Utc(row.SinceUtc), row.Found, row.Already }),
            Problems = past.Problems.Select(row => new { row.Service, State = row.State.ToString(), row.Reason, row.Version, SinceUtc = Utc(row.SinceUtc), UntilUtc = Utc(row.UntilUtc) })
        });
    }
}
