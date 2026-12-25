using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Nuplane.Portal.Persistence;
using static Nuplane.Portal.OciRuntimeEndpoints;

namespace Nuplane.Portal;

internal sealed partial class LocalDockerTarget
{
    private sealed record SettingReview(DockerPlacement Destination, SettingEdit Edit, SettingStamp[] Deployments, Guid? LastOperation);

    internal static void MapSettings(RouteGroupBuilder operations)
    {
        static LocalDockerTarget Target(HttpContext http) => (LocalDockerTarget)http.Items[typeof(IApplicationTarget)]!;
        var group = operations.MapGroup("/settings").WithMetadata(new SupportsEnvironment()).AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Items[typeof(Membership)] is not Membership { Role:MembershipRole.Owner }) return Results.StatusCode(403);
            if (http.Items[typeof(IApplicationTarget)] is not LocalDockerTarget { placement.FirstUse:false })
                return Results.BadRequest(new { error = "Choose a named environment with a Docker deployment." });
            return await next(context);
        });
        group.MapGet("/", (Guid org, Guid? server, HttpContext http, CancellationToken ct) =>
            Target(http).SettingsAsync(org, http, null, null, ct, server));
        group.MapPost("/review", (Guid org, HttpContext http, SettingEdit edit, CancellationToken ct) =>
            Target(http).SettingsAsync(org, http, edit, null, ct));
        group.MapPost("/apply", (Guid org, HttpContext http, ApplyApplication input, CancellationToken ct) =>
            Target(http).SettingsAsync(org, http, null, input, ct));
        group.MapPost("/review-recovery", (Guid org, HttpContext http, CancellationToken ct) =>
            Target(http).RecoverAsync(org, http, null, ct));
        group.MapPost("/recover", (Guid org, HttpContext http, ApplyApplication input, CancellationToken ct) =>
            Target(http).RecoverAsync(org, http, input, ct));
    }

    private static IResult SettingsChanged() => Results.Conflict(new { error =
        "The environment, services or approved settings changed. Refresh and review again." });

    private static IResult StartingValuesLost(string application) => Results.Conflict(new { error =
        $"Packboat can’t find the values that {application} was deployed with. Remove it and deploy it again to use shared settings here." });

    private RolloutApproval Approval(HttpContext http)
    {
        var actor = (Membership)http.Items[typeof(Membership)]!;
        return new(actor.Id, actor.OwnerGeneration, actor.Revision, placement!);
    }

    private async Task<IResult> RecoverAsync(Guid org, HttpContext http, ApplyApplication? apply, CancellationToken ct)
    {
        var actor = Approval(http);
        var protector = Tickets(org, http, protection).CreateProtector(
            $"setting-recovery.v1.{actor.Membership:N}.{actor.Generation}.{actor.Revision}").ToTimeLimitedDataProtector();
        if (apply is null)
        {
            var review = await runner.ReadAsync<RecoveryReview>(org, Slot, Prefix + "settings/recovery", ct);
            if (review is null) return SettingsChanged();
            var ticket = protector.Protect(PortalJson.Encode(new SettingRecovery(review, actor)), TimeSpan.FromMinutes(10));
            return Results.Ok(new { ticket, review.Operation, review.Committed, review.Services, review.History });
        }
        if (apply.Ticket is not { Length: >0 and <=2000000 }) return Results.BadRequest();
        SettingRecovery recovery;
        try { recovery = PortalJson.Decode<SettingRecovery>(protector.Unprotect(apply.Ticket)); }
        catch (CryptographicException) { return SettingsChanged(); }
        if (recovery.Approval != actor) return SettingsChanged();
        return await SendSettingsAsync(org, http, "settings/recover", recovery, ct);
    }

    private Task<IResult> SendSettingsAsync(Guid org, HttpContext http, string path, object change, CancellationToken ct) =>
        AdmitAsync(org, http, () => runner.ForwardAsync<SettingOutcome>(org, Slot, HttpMethod.Post, Prefix + path,
            change is SettingChange plan ? plan with { Approval = Approval(http) } : change,
            outcome => Results.Accepted(value:outcome), ct), ct, requireOwner:true);

    private async Task<IResult> SettingsAsync(Guid org, HttpContext http, SettingEdit? edit, ApplyApplication? apply,
        CancellationToken ct, Guid? server = null)
    {
        SettingReview? review = null;
        var actor = (Membership)http.Items[typeof(Membership)]!;
        var descriptions = ComposerCatalog.Read(config, org);
        var protector = Tickets(org, http, protection).CreateProtector(
            $"environment-settings.v2.{actor.Id:N}.{actor.OwnerGeneration}.{actor.Revision}.{descriptions.Revision}").ToTimeLimitedDataProtector();
        if (apply is not null)
        {
            if (apply.Ticket is not { Length: >0 and <=512000 }) return Results.BadRequest();
            try { review = PortalJson.Decode<SettingReview>(protector.Unprotect(apply.Ticket)); }
            catch (CryptographicException) { return SettingsChanged(); }
            if (review.Destination != placement) return SettingsChanged();
            edit = review.Edit;
        }
        server ??= edit?.Server;
        var path = server is { } id ? $"connections/{id:D}" : "settings";
        var snapshot = await runner.ReadAsync<SettingSnapshot>(org, Slot, Prefix + path, ct);
        if (snapshot is null) return server is null ? SettingsChanged() : Results.Conflict(new { error =
            "Cannot verify the original server, volume and both private endpoints. Check the resource before trying again." });
        var stamps = SettingChanges.Stamps(snapshot.Deployments);
        if (review is not null && (!review.Deployments.SequenceEqual(stamps) ||
            review.LastOperation != snapshot.Outcome?.Operation)) return SettingsChanged();
        var connection = server is { } key ? ConnectionEndpoint.From(snapshot, key) : null;
        if (server.HasValue && connection is null) return SettingsChanged();
        var fields = new List<SettingField>();
        var declared = new Dictionary<SettingSlot, DeclaredSetting>();
        if (connection is not null) fields.AddRange(connection.Fields);
        else foreach (var receipt in snapshot.Deployments.OrderBy(a => a.Application.Name))
        {
            var app = receipt.Application;
            if (app.ResourceOnly) continue;
            if (app.Definition is not { } version || await LoadDefinition(org, version.Id, version.Version, db, ct) is not { } saved)
                return SettingsChanged();
            // Compare with what this deployment started with, not with values saved for the environment since.
            var values = ApplicationSettings.Empty;
            if (app.SettingsVersion is { } number)
            {
                if (app.Environment is not { } place || await LoadSettings(org, version.Id, place.Id, number, db, ct) is not { } used)
                    return StartingValuesLost(app.Name);
                values = used.Settings;
            }
            // A deployment always starts with every value. Without them the record of what it used is incomplete.
            if (values.Resolve(saved.Definition) is not { Missing.Length: 0 } resolved) return StartingValuesLost(app.Name);
            foreach (var service in resolved.Definition.Services)
            {
                var member = app.Members.SingleOrDefault(m => m.Service == service.Name);
                if (member?.Launch.Source?.Container is not { } container) return SettingsChanged();
                foreach (var input in service.Settings.Where(s => !s.Secret))
                {
                    if (!container.Variables.Split(", ").Contains(input.Name)) return SettingsChanged();
                    var slot = new SettingSlot(app.Id, service.Name, input.Name);
                    if (descriptions.Find(service.Image)?.Settings?.FirstOrDefault(s => s.Name == input.Name) is { } setting)
                    {
                        if (setting.Secret) return SettingsChanged();
                        declared.Add(slot, setting);
                    }
                    fields.Add(new(slot, app.Name, input.Value!, member.Launch.Id,
                        member.Launch.Source.Digest, receipt.Phase == "Active" && SettingChanges.Supports(app, member)));
                }
            }
        }
        var catalog = snapshot.Catalog;
        if (edit is null) return Results.Ok(new { catalog = connection?.Catalog ?? catalog with { Connections = null },
            fields, snapshot.Outcome, connection = connection is null ? null : new { connection.Name, connection.Server, connection.Aliases } });
        if (snapshot.Outcome?.Status is "Recovery" or "Applying" || edit.Revision != catalog.Revision) return SettingsChanged();
        var plan = connection is null ? SettingChanges.Plan(catalog, [..fields], edit) : connection.Review(catalog, edit);
        if (plan is null) return Invalid(connection is null
            ? "Check the setting name, non-empty value, selected service inputs, overrides and pinned revisions."
            : "Select verified endpoints and eligible bindings on this server.");
        foreach (var impact in plan.Impact)
            if (declared.TryGetValue(impact.Slot, out var setting) && !setting.Accepts(impact.After))
                return Invalid($"{impact.Slot.Service} needs a valid {setting.Type} for {setting.Title}.");
        if (apply is null)
        {
            var ticket = plan.Changed ? protector.Protect(PortalJson.Encode(
                new SettingReview(placement!, edit, stamps, snapshot.Outcome?.Operation)), TimeSpan.FromMinutes(15)) : null;
            if (ticket?.Length > 512000) return Invalid("Select fewer service inputs in one review.");
            return Results.Ok(new { ticket, plan.Impact, plan.Catalog.Revision, version =
                server is { } launch ? plan.Catalog.Connections![launch].Values.Length :
                    plan.Catalog.Sources.Single(s => s.Name == edit.Name).Values.Length, plan.Catalog.Suggested });
        }
        if (!plan.Changed) return SettingsChanged();
        var sources = await SourcesAsync(org, runner, db, config, ct);
        var selected = plan.Impact.Select(i => i.Slot.Application).ToHashSet();
        if (snapshot.Deployments.Where(r => selected.Contains(r.Application.Id))
            .SelectMany(r => r.Application.Members).Any(m => !sources.Any(m.Launch.Source!.Matches))) return SettingsChanged();
        return await SendSettingsAsync(org, http, "settings", new SettingChange(placement!.Id, placement.Engine, catalog.Revision,
            snapshot.Outcome?.Operation, plan.Catalog, stamps, plan.Updates, Connection:connection is null ? null : edit), ct);
    }
}
