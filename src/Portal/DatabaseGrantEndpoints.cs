using Microsoft.EntityFrameworkCore;
using System.Text.Json.Serialization;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class OciRuntimeEndpoints
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed record GrantSelection(Guid Writer, Guid Revision, Guid Allocation, DefinitionReference Version,
        string Consumer, string Requirement);

    private static void MapDatabaseGrants(RouteGroupBuilder operations)
    {
        var access = operations.MapGroup("/grants").AddEndpointFilter((context, next) =>
        {
            var http = context.HttpContext;
            if (http.Items[typeof(IApplicationTarget)] is not LocalDockerTarget)
                return ValueTask.FromResult<object?>(Results.NotFound());
            if (!BerthEndpoints.CanManage(http) || (!HttpMethods.IsGet(http.Request.Method) &&
                http.Items[typeof(Membership)] is not Membership { Role:MembershipRole.Owner }))
                return ValueTask.FromResult<object?>(Results.StatusCode(403));
            return next(context);
        });
        access.MapGet("/", async (Guid org, PortalDb db, HttpContext http, LocalBerthClient runner, CancellationToken ct) =>
        {
            var owner = http.Items[typeof(Membership)] is Membership { Role:MembershipRole.Owner };
            var grants = await runner.ReadAsync<DatabaseGrant[]>(org, Slot, "applications/grants", ct);
            if (grants is null) return Results.NotFound();
            var recipients = new List<GrantRecipient>();
            if (owner)
            {
                var versions = await db.ApplicationVersions.AsNoTracking().Where(v => v.OrganizationId == org)
                    .OrderBy(v => v.Name).ThenByDescending(v => v.Version).ToArrayAsync(ct);
                foreach (var v in versions)
                    recipients.AddRange(GrantRecipient.From(new(new(v.DefinitionId, v.Version), PortalJson.Decode<ApplicationDefinition>(v.Document))));
            }
            return Results.Ok(new { owner, grants, recipients });
        });
        access.MapPost("/", async (Guid org, GrantSelection input, PortalDb db, LocalBerthClient runner, CancellationToken ct) =>
        {
            if (input.Version is not { } version || await LoadDefinition(org, version.Id, version.Version, db, ct) is not { } saved)
                return Results.NotFound();
            var recipient = GrantRecipient.From(saved).SingleOrDefault(r => r.Consumer == input.Consumer && r.Requirement == input.Requirement);
            if (recipient is null) return Results.BadRequest();
            return await runner.ForwardAsync<DatabaseGrant>(org, Slot, HttpMethod.Post, "applications/grants",
                new IssueDatabaseGrant(input.Writer, input.Revision, input.Allocation, recipient), Results.Ok, ct);
        });
        access.MapPost("/revoke", (Guid org, RevokeDatabaseGrant input, LocalBerthClient runner, CancellationToken ct) =>
            runner.ForwardAsync<DatabaseGrant>(org, Slot, HttpMethod.Post, "applications/grants/revoke", input, Results.Ok, ct));
    }
}
