using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>The page with members and invitations. It knows owners, and developers with two switches; programs can use every role.</summary>
internal static class OrganizationAccess
{
    internal const string OwnerName = "Owner", DeveloperName = "Developer";

    public static void MapOrganizationAccess(this RouteGroupBuilder api)
    {
        var access = api.MapOrganization("/access").RequirePermission(Permission.AccessManage).AddEndpointFilter(SerializeAsync);
        access.MapGet("", ReadAsync);
        access.MapPut("/members/{member:guid}", UpdateMemberAsync);
        access.MapDelete("/members/{member:guid}", async (Guid org, Guid member, int revision, HttpContext http, AccessControl control, CancellationToken ct) =>
            (await control.RemoveAsync(org, member, revision, Giver(http), ct))?.AsError() ?? Results.Ok(new { Id = member }));
        access.MapDelete("/invitations/{invitation:guid}", async (Guid org, Guid invitation, HttpContext http, AccessControl control, CancellationToken ct) =>
            (await control.RevokeInvitationAsync(org, invitation, Giver(http), ct))?.AsError() ?? Results.Ok(new { Id = invitation }));
        access.MapPost("/invitations/{invitation:guid}/resend", OnboardingEndpoints.ResendAsync);
    }

    /// <summary>Lets one change of access through at a time. The sender must still be allowed to make it when it is their turn.</summary>
    internal static async ValueTask<object?> SerializeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        if (HttpMethods.IsGet(http.Request.Method)) return await next(context);
        var db = http.RequestServices.GetRequiredService<PortalDb>();
        var org = Guid.Parse((string)http.Request.RouteValues["org"]!);
        var ct = http.RequestAborted;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Rights.LockAsync(db, org, ct);
        if (await OnboardingEndpoints.MembershipsFor(db, http.User).AsNoTracking().Where(row => row.OrganizationId == org).Allowed(Permission.AccessManage).SingleOrDefaultAsync(ct) is not { } sender)
            return Access.Forbidden();
        http.Items[typeof(AccessGiver)] = new AccessGiver(sender.Issuer, sender.Subject, sender.Permissions);
        var result = await next(context);
        if (result is IStatusCodeHttpResult { StatusCode: >= 200 and < 300 }) await tx.CommitAsync(ct);
        return result;
    }

    /// <summary>The sender of a change, with the rights that they have at this moment.</summary>
    internal static AccessGiver Giver(HttpContext http) => (AccessGiver)http.Items[typeof(AccessGiver)]!;

    /// <summary>The name from the provider. A name that ends like that of a key would make the history unclear, so it doesn't count.</summary>
    internal static string? DisplayName(ClaimsPrincipal user) => user.FindFirstValue("preferred_username") is { Length: > 0 and <= 160 } name &&
        !name.TrimEnd().EndsWith(PublicApi.KeyMark.Trim(), StringComparison.OrdinalIgnoreCase) ? name : null;

    /// <summary>What the pages call this member. Owners see and do more there, also when a group made them one.</summary>
    internal static string Role(Membership member) => BuiltInRole.All[BuiltInRole.Owner].All(member.Permissions.Contains) ? OwnerName : DeveloperName;

    /// <summary>These roles in words, for whoever gets them.</summary>
    internal static string Describe(string[] roles) => roles is [BuiltInRole.Owner] ? OwnerName : roles is [BuiltInRole.Developer] ? DeveloperName : string.Join(", ", roles);

    /// <summary>The role that the page asks for. Nothing when it doesn't exist.</summary>
    internal static string[]? Roles(string? name, bool build = true, bool publish = true) => name switch
    {
        OwnerName => [BuiltInRole.Owner],
        DeveloperName => [(build, publish) switch { (true, true) => BuiltInRole.Developer, (true, false) => BuiltInRole.Builder, (false, true) => BuiltInRole.Publisher, _ => BuiltInRole.Reader }],
        _ => null
    };

    private static async Task<IResult> ReadAsync(Guid org, HttpContext http, PortalDb db, AccessControl control, CancellationToken ct)
    {
        var members = await db.Memberships.AsNoTracking().Where(row => row.OrganizationId == org)
            .OrderBy(row => row.DisplayName ?? row.Email).ThenBy(row => row.Id).ToListAsync(ct);
        var invitations = await control.Pending(org).AsNoTracking().OrderByDescending(row => row.CreatedUtc).ToListAsync(ct);
        return Results.Ok(new
        {
            Self = http.Member().Id, Members = members.Select(PublicMember),
            EmailDeliveryEnabled = http.Features.Get<PortalHostServices>()!.Provider.GetRequiredService<InvitationEmail>().Enabled,
            Invitations = invitations.Select(row => new { row.Id, row.Email, Role = Describe(row.Roles), row.EmailSentUtc,
                ExpiresUtc = DateTime.SpecifyKind(row.ExpiresUtc, DateTimeKind.Utc) })
        });
    }

    private static async Task<IResult> UpdateMemberAsync(Guid org, Guid member, MemberChange request, HttpContext http, PortalDb db, AccessControl control, CancellationToken ct)
    {
        if (request is not { Revision: { } revision, CanBuild: { } build, CanPublish: { } publish } || Roles(request.Role, build, publish) is not { } roles)
            return Results.BadRequest(new { error = "Choose an organization role and permissions." });
        // This page would throw away what it doesn't show.
        if (await db.Memberships.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == org && row.Id == member, ct) is { } current && !IsShown(current))
            return Refusal.Conflict("other-roles", "This member has roles that only a program can change.").AsError();
        var (changed, refusal) = await control.SetRolesAsync(org, member, roles, revision, Giver(http), ct);
        return changed is null ? refusal!.AsError() : Results.Ok(PublicMember(changed));
    }

    // Whether the two switches say everything about this member.
    private static bool IsShown(Membership member) => member is { Groups.Length: 0, Roles: [BuiltInRole.Owner or BuiltInRole.Developer or BuiltInRole.Builder or BuiltInRole.Publisher or BuiltInRole.Reader] };

    private static object PublicMember(Membership row) => new
    {
        row.Id, row.DisplayName, row.Email, Role = Role(row), OtherRoles = IsShown(row) ? null : row.Roles.Concat(row.Groups.Select(group => $"Group {group}")),
        CanBuild = row.Permissions.Contains(Permission.ImagesBuild), CanPublish = row.Permissions.Contains(Permission.ImagesPublish), row.Revision
    };

    private sealed record MemberChange(string? Role, bool? CanBuild, bool? CanPublish, int? Revision);
}
