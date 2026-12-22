using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using static Nuplane.Portal.OciRuntimeEndpoints;

namespace Nuplane.Portal;

internal sealed partial class LocalDockerTarget
{
    internal sealed record ReviewSecret(int Revision, Guid Source);
    private sealed record ProtectedRelease(DockerPlacement Destination, int Revision, SecretRelease Release,
        SettingStamp[] Deployments, Guid? LastOperation);

    internal static void MapSecrets(RouteGroupBuilder operations)
    {
        static LocalDockerTarget Target(HttpContext http) => (LocalDockerTarget)http.Items[typeof(IApplicationTarget)]!;
        var group = operations.MapGroup("/secrets").WithMetadata(new SupportsEnvironment()).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (!BerthEndpoints.CanManage(http)) return Results.StatusCode(403);
            if (http.Items[typeof(IApplicationTarget)] is not LocalDockerTarget { placement.FirstUse:false })
                return Results.BadRequest(new { error = "Choose a connected Docker environment." });
            return await next(context);
        });
        group.MapGet("/available/{id:guid}/{version:int}", (Guid org, Guid id, int version, HttpContext http, CancellationToken ct) =>
            Target(http).AvailableSecretsAsync(org, new(id, version), ct));
        var manage = group.MapGroup("").AddEndpointFilter((context, next) =>
            context.HttpContext.Items[typeof(Membership)] is Membership { Role:MembershipRole.Owner } ?
                next(context) : ValueTask.FromResult<object?>(Results.StatusCode(403)));
        manage.MapGet("/", (Guid org, HttpContext http, CancellationToken ct) => Target(http).SecretLibraryAsync(org, ct));
        manage.MapPost("/", (Guid org, HttpContext http, SecretCommand command, CancellationToken ct) =>
            Target(http).ManageSecretAsync(org, http, command, ct));
        manage.MapPost("/review", (Guid org, HttpContext http, ReviewSecret review, CancellationToken ct) =>
            Target(http).ReleaseAsync(org, http, review, null, ct));
        manage.MapPost("/apply", (Guid org, HttpContext http, ApplyApplication input, CancellationToken ct) =>
            Target(http).ReleaseAsync(org, http, null, input, ct));
    }

    private async Task<IResult> AvailableSecretsAsync(Guid org, DefinitionReference version, CancellationToken ct)
    {
        if (await LoadDefinition(org, version.Id, version.Version, db, ct) is null) return Results.NotFound();
        var snapshot = await runner.ReadAsync<SecretSnapshot>(org, Slot, Prefix + "secrets", ct);
        if (snapshot is null) return SettingsChanged();
        return Results.Ok(from source in snapshot.Sources
            from grant in source.Grants
            where grant.Recipient.Definition == version && !grant.Revoked && source.Versions.Any(v => !v.Revoked && v.Number <= source.Current)
            select new { grant.Id, source.Name, grant.Recipient.Service, grant.Recipient.Variable, source.Current, following = source.Active(source.Current) is not null,
                versions = source.Versions.Where(v => !v.Revoked && v.Number <= source.Current).Select(v => v.Number) });
    }

    private async Task<IResult> SecretLibraryAsync(Guid org, CancellationToken ct)
    {
        var snapshot = await runner.ReadAsync<SecretSnapshot>(org, Slot, Prefix + "secrets", ct);
        if (snapshot is null) return SettingsChanged();
        var versions = await db.ApplicationVersions.AsNoTracking().Where(v => v.OrganizationId == org)
            .OrderBy(v => v.Name).ThenByDescending(v => v.Version).ToArrayAsync(ct);
        var recipients = from v in versions
            from service in PortalJson.Decode<ApplicationDefinition>(v.Document).Services
            from setting in service.Settings where setting.Secret
            select new { v.Name, recipient = new SecretRecipient(new(v.DefinitionId, v.Version), service.Name, setting.Name) };
        var uses = from entry in snapshot.Settings.Deployments
            from link in entry.Application.SecretLinks ?? []
            select new { entry.Application.Name, entry.Application.Definition, link };
        return Results.Ok(new { snapshot.Sources, recipients, uses, snapshot.Settings.Catalog.Revision, snapshot.Settings.Outcome });
    }

    private async Task<IResult> ManageSecretAsync(Guid org, HttpContext http, SecretCommand cmd, CancellationToken ct)
    {
        if ((cmd.Action is "Create" or "Stage") != (cmd.Value is not null) ||
            cmd.Action is not ("Create" or "Stage" or "Grant" or "Revoke" or "Retire" or "ReportRevocation") ||
            cmd.Value is not null && !SettingChanges.Valid(cmd.Value)) return Invalid("Check the operation and value.");
        if (cmd.Action == "Grant")
        {
            if (cmd.Recipient is not { Definition: { } version } recipient ||
                await LoadDefinition(org, version.Id, version.Version, db, ct) is not { } saved ||
                !saved.Definition.Services.Any(s => s.Name == recipient.Service && s.Settings.Any(v => v.Secret && v.Name == recipient.Variable)))
                return Invalid("Select an exact saved application version and declared secret input.");
        }
        return await AdmitAsync(org, http, () => runner.ForwardAsync<SharedSecret>(org, Slot, HttpMethod.Post,
            Prefix + "secrets", cmd, Results.Ok, ct), ct, requireOwner:true);
    }

    private async Task<IResult> ReleaseAsync(Guid org, HttpContext http, ReviewSecret? request, ApplyApplication? apply, CancellationToken ct)
    {
        var actor = (Membership)http.Items[typeof(Membership)]!;
        var protector = Tickets(org, http, protection).CreateProtector(
            $"secret-release.v1.{actor.Id:N}.{actor.OwnerGeneration}.{actor.Revision}").ToTimeLimitedDataProtector();
        var snapshot = await runner.ReadAsync<SecretSnapshot>(org, Slot, Prefix + "secrets", ct);
        if (snapshot is null || snapshot.Settings.Outcome?.Status is "Recovery" or "Applying") return SettingsChanged();
        var state = snapshot.Settings;
        var stamps = SettingChanges.Stamps(state.Deployments);
        ProtectedRelease? reviewed = null;
        if (apply is not null)
        {
            if (apply.Ticket is not { Length: >0 and <=512000 }) return Results.BadRequest();
            try { reviewed = PortalJson.Decode<ProtectedRelease>(protector.Unprotect(apply.Ticket)); }
            catch (CryptographicException) { return SettingsChanged(); }
            if (reviewed.Destination != placement || !reviewed.Deployments.SequenceEqual(stamps) ||
                reviewed.LastOperation != state.Outcome?.Operation) return SettingsChanged();
            request = new(reviewed.Revision, reviewed.Release.Source);
        }
        if (request?.Revision != state.Catalog.Revision ||
            snapshot.Sources.SingleOrDefault(s => s.Id == request.Source) is not { } source ||
            SecretPlan.Review(source, state.Deployments) is not { } plan) return SettingsChanged();
        if (reviewed is null)
        {
            var ticket = plan.Blocked ? null : protector.Protect(PortalJson.Encode(new ProtectedRelease(placement!,
                request.Revision, plan.Release, stamps, state.Outcome?.Operation)), TimeSpan.FromMinutes(15));
            return Results.Ok(new { ticket, source.Name, plan.Impact, plan.Release.Version });
        }
        if (plan.Blocked || reviewed.Release != plan.Release) return SettingsChanged();
        var sources = await SourcesAsync(org, runner, db, config, ct);
        var affected = plan.Impact.Select(i => i.Launch).ToHashSet();
        if (state.Deployments.SelectMany(a => a.Application.Members)
            .Any(m => affected.Contains(m.Launch.Id) && !sources.Any(m.Launch.Source!.Matches))) return SettingsChanged();
        return await SendSettingsAsync(org, http, "settings", new SettingChange(placement!.Id, placement.Engine,
            state.Catalog.Revision, state.Outcome?.Operation, state.Catalog with { Revision = state.Catalog.Revision + 1 },
            stamps, plan.Updates(), plan.Release), ct);
    }
}
