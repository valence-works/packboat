using CShells.Lifecycle;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Identity;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal.Api;

/// <summary>Who works in the organization, and what their roles allow.</summary>
internal static class People
{
    public static void MapPeople(this IEndpointRouteBuilder api)
    {
        var members = api.MapGroup("/members").WithTags("Members").RequirePermission(Permission.AccessManage);
        members.MapGet("", async (HttpContext http, PortalDb db, CancellationToken ct) =>
                Results.Ok((await db.Memberships.AsNoTracking().Where(row => row.OrganizationId == http.Caller().OrganizationId)
                    .OrderBy(row => row.DisplayName ?? row.Email).ThenBy(row => row.Id).ToListAsync(ct)).Select(Describe)))
            .WithSummary("Lists the members and their roles").Produces<Member[]>();
        members.MapPut("/{id:guid}", SaveMemberAsync).WithSummary("Gives a member these roles instead of the ones they have").Produces<Member>()
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
        members.MapDelete("/{id:guid}", RemoveMemberAsync).WithSummary("Takes away all access of a member at once").Produces(StatusCodes.Status204NoContent)
            .Refuses(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

        var invitations = api.MapGroup("/invitations").WithTags("Invitations").RequirePermission(Permission.AccessManage);
        invitations.MapGet("", async (HttpContext http, AccessControl access, IConfiguration configuration, CancellationToken ct) =>
                Results.Ok((await access.Pending(http.Caller().OrganizationId).AsNoTracking().OrderBy(row => row.CreatedUtc).ToListAsync(ct)).Select(row => Describe(row, configuration.Registration()))))
            .WithSummary("Lists the invitations that are still open").Produces<Invitation[]>();
        invitations.MapPost("", InviteAsync).WithSummary("Invites somebody. An earlier link for the same address stops working").Produces<CreatedInvitation>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict);
        invitations.MapDelete("/{id:guid}", RevokeAsync).WithSummary("Makes the link of an invitation stop working").Produces(StatusCodes.Status204NoContent)
            .Refuses(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

        var groups = api.MapGroup("/groups").WithTags("Groups").RequirePermission(Permission.AccessManage);
        groups.MapGet("", async (HttpContext http, PortalDb db, CancellationToken ct) =>
                Results.Ok((await db.GroupRoles.AsNoTracking().Where(row => row.OrganizationId == http.Caller().OrganizationId).OrderBy(row => row.Group).ToListAsync(ct)).Select(row => new Group(row.Group, row.Roles))))
            .WithSummary("Lists the groups at the provider that give roles").Produces<Group[]>();
        groups.MapPost("", SaveGroupAsync).WithSummary("Gives everybody in a group at the provider these roles").Produces<Group>().Refuses(StatusCodes.Status400BadRequest);

        var roles = api.MapGroup("/roles").WithTags("Roles").RequirePermission(Permission.AccessManage);
        roles.MapGet("", async (HttpContext http, PortalDb db, CancellationToken ct) => Results.Ok(await RolesAsync(db, http.Caller().OrganizationId, ct)))
            .WithSummary("Lists the roles of Packboat itself, and then those of the organization").Produces<Role[]>();
        roles.MapPost("", SaveRoleAsync).WithSummary("Makes a role, or changes what an existing one allows").Produces<Role>().Produces<Role>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict);
        roles.MapDelete("/{name}", RemoveRoleAsync).WithSummary("Removes a role that nobody has").Produces(StatusCodes.Status204NoContent)
            .Refuses(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> SaveGroupAsync(SaveGroup input, HttpContext http, PortalDb db, AccessControl access, CancellationToken ct)
    {
        // Without a list, a typing mistake would take the roles away.
        if (input.Roles is null) return Refusal.Invalid("no-roles", "Send the roles of the group. An empty list means that it gives nothing any more.").AsResult();
        var refusal = await ChangeAsync(http, db, giver => access.SetGroupAsync(giver.Organization, input.Name, input.Roles, giver.Giver, ct), ct);
        return refusal?.AsResult() ?? Results.Ok(new Group(input.Name, [.. input.Roles.Distinct().Order(StringComparer.Ordinal)]));
    }

    private static async Task<IResult> SaveMemberAsync(Guid id, SaveMember input, HttpContext http, PortalDb db, AccessControl access, CancellationToken ct)
    {
        Member? member = null;
        var refusal = await ChangeAsync(http, db, async giver =>
        {
            var (saved, refused) = await access.SetRolesAsync(giver.Organization, id, input.Roles, input.BasedOn, giver.Giver, ct);
            member = saved is null ? null : Describe(saved);
            return refused;
        }, ct);
        return refusal?.AsResult() ?? Results.Ok(member);
    }

    private static async Task<IResult> RemoveMemberAsync(Guid id, int? basedOn, HttpContext http, PortalDb db, AccessControl access, CancellationToken ct) =>
        (await ChangeAsync(http, db, giver => access.RemoveAsync(giver.Organization, id, basedOn, giver.Giver, ct), ct))?.AsResult() ?? Results.NoContent();

    private static async Task<IResult> InviteAsync(CreateInvitation input, HttpContext http, PortalDb db, AccessControl access, CancellationToken ct)
    {
        if (http.RequestServices.GetService<InvitationEmail>() is null) return NoWebsite.AsResult();
        (OrganizationInvitation? Invitation, string? Token, Refusal? Refusal) made = default;
        if (await ChangeAsync(http, db, async giver => (made = await access.InviteAsync(giver.Organization, input.Email, input.Roles, input.EvenIfMember, giver.Giver, ct)).Refusal, ct) is { } refusal)
            return refusal.AsResult();

        return Results.Json(await SendAsync(http, db, made.Invitation!, made.Token!, ct), statusCode: StatusCodes.Status201Created);
    }

    public static readonly Refusal NoWebsite = Refusal.Conflict("no-website", "This Packboat has no website, so there is nothing that people can sign in to. Give a program a key instead.");

    /// <summary>Mails an invitation when Packboat can do that. Commit it first, because nobody can take a mail back.</summary>
    public static async Task<CreatedInvitation> SendAsync(HttpContext http, PortalDb db, OrganizationInvitation invitation, string token, CancellationToken ct)
    {
        var email = http.RequestServices.GetRequiredService<InvitationEmail>();
        var organization = await db.Organizations.Where(row => row.Id == invitation.OrganizationId).Select(row => row.Name).SingleAsync(ct);
        // The module of the provider lives with the website.
        var website = await http.RequestServices.GetRequiredService<IShellRegistry>().GetOrActivateAsync("api", ct);
        await using var scope = website.ServiceProvider.CreateAsyncScope();
        await email.SendAsync(db, invitation, organization, token, scope.ServiceProvider.GetService<IInvitationAccounts>(), ct);
        return new(Describe(invitation, http.RequestServices.GetRequiredService<IConfiguration>().Registration()), email.Link(http.Request, token));
    }

    private static async Task<IResult> RevokeAsync(Guid id, HttpContext http, PortalDb db, AccessControl access, CancellationToken ct) =>
        (await ChangeAsync(http, db, giver => access.RevokeInvitationAsync(giver.Organization, id, giver.Giver, ct), ct))?.AsResult() ?? Results.NoContent();

    private static async Task<IResult> SaveRoleAsync(SaveRole input, HttpContext http, PortalDb db, AccessControl access, CancellationToken ct)
    {
        if (input.Name is null || !ShortName.IsValid(input.Name)) return PublicApi.InvalidName.AsResult();
        var (organization, own) = (http.Caller().OrganizationId, http.Caller().Permissions);
        var (grant, invalid) = await Grant.ReadAsync(db, organization, "role", input.Permissions, input.Projects, input.Environments, own, ct);
        if (grant is null) return invalid!.AsResult();
        var (added, saved) = (false, default(Role));
        var refusal = await ChangeAsync(http, db, async giver =>
        {
            (_, added, var refused) = await access.SaveRoleAsync(organization, input.Name, grant.Permissions, grant.Projects, grant.Environments, giver.Giver, ct);
            // Afterwards, somebody else can already have removed it.
            if (refused is null) saved = (await RolesAsync(db, organization, ct)).Single(row => row.Name == input.Name);
            return refused;
        }, ct);
        return refusal?.AsResult() ?? Results.Json(saved, statusCode: added ? StatusCodes.Status201Created : StatusCodes.Status200OK);
    }

    private static async Task<IResult> RemoveRoleAsync(string name, HttpContext http, PortalDb db, AccessControl access, CancellationToken ct) =>
        (await ChangeAsync(http, db, giver => access.DeleteRoleAsync(giver.Organization, name, giver.Giver, ct), ct))?.AsResult() ?? Results.NoContent();

    /// <summary>Makes one change of access, and keeps nothing of it when it is refused. Only one goes at a time.</summary>
    public static Task<Refusal?> ChangeAsync(HttpContext http, PortalDb db, Func<(Guid Organization, AccessGiver Giver), Task<Refusal?>> change, CancellationToken ct) =>
        ChangeAsync(http, db, [Permission.AccessManage], change, ct);

    /// <param name="needed">What the caller must still be allowed to do when it is their turn.</param>
    public static async Task<Refusal?> ChangeAsync(HttpContext http, PortalDb db, string[] needed, Func<(Guid Organization, AccessGiver Giver), Task<Refusal?>> change, CancellationToken ct)
    {
        var caller = http.Caller();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Rights.LockAsync(db, caller.OrganizationId, ct);
        var (permissions, late) = await AgainAsync(http, db, needed, ct);
        if (late is not null) return late;
        var refusal = await change((caller.OrganizationId, new(caller.Account.Issuer, caller.Account.Subject, permissions)));
        if (refusal is null) await tx.CommitAsync(ct);
        return refusal;
    }

    /// <summary>Looks again at what the caller may do. Somebody can have taken that away while the request waited for its turn.</summary>
    public static async Task<(string[] Permissions, Refusal? Refusal)> AgainAsync(HttpContext http, PortalDb db, string[] needed, CancellationToken ct)
    {
        if (http.Caller().Key is { } key)
            return await db.ApiKeys.AnyAsync(row => row.Id == key.Id && row.RevokedUtc == null, ct) ? (key.Permissions, null) : ([], ApiSignIn.Revoked(key.Name));
        var (caller, refusal) = await Caller.ReadPersonAsync(http, http.Caller().Person!, db);
        if (caller is null) return ([], refusal);
        return needed.Except(caller.Permissions).ToArray() is { Length: > 0 } missing ? ([], ApiSignIn.MissingPermission(missing)) : (caller.Permissions, null);
    }

    public static async Task<Role[]> RolesAsync(PortalDb db, Guid organization, CancellationToken ct)
    {
        var own = await db.Roles.AsNoTracking().Where(row => row.OrganizationId == organization).OrderBy(row => row.Name).ToListAsync(ct);
        var projects = await Grant.NamesAsync(db, organization, NamedKind.Project, own.Select(row => row.Projects), ct);
        var environments = await Grant.NamesAsync(db, organization, NamedKind.Environment, own.Select(row => row.Environments), ct);
        return [.. BuiltInRole.All.Select(row => new Role(row.Key, true, row.Value, null, null)),
            .. own.Select(row => new Role(row.Name, false, row.Permissions, projects(row.Projects), environments(row.Environments)))];
    }

    private static Member Describe(Membership row) => new(row.Id, row.DisplayName, row.Email, row.Roles, row.Groups, row.Permissions, row.Revision);

    private static Invitation Describe(OrganizationInvitation row, string? registration) =>
        new(row.Id, row.Email, row.Roles, Reading.Utc(row.CreatedUtc), Reading.Utc(row.ExpiresUtc), row.EmailSentUtc is { } sent ? Reading.Utc(sent) : null, row.NotForRegistration is { } notFor && notFor == registration);
}
