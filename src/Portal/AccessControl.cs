using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Api;
using Nuplane.Portal.Identity;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>Who changes something, and with which permissions. For people, that is their membership.</summary>
internal sealed record AccessGiver(string Issuer, string Subject, IReadOnlyCollection<string> Permissions);

/// <summary>Decides who may do what in an organization, for the portal and for programs. Nobody can give, change or take away more than they have themselves.</summary>
internal sealed class AccessControl(PortalDb db, TimeProvider clock, IConfiguration configuration)
{
    private static readonly Refusal LastOwner = Refusal.Conflict("last-owner", "The organization must have at least one owner.");
    private static readonly Refusal MemberChanged = Refusal.Conflict("changed", "Somebody else changed this member. Look at the list again.");
    private static readonly Refusal UnknownMember = new(StatusCodes.Status404NotFound, "unknown-member", "There is no such member.");
    private static readonly Refusal UnknownInvitation = new(StatusCodes.Status404NotFound, "unknown-invitation", "This invitation is no longer pending.");

    public IQueryable<OrganizationInvitation> Pending(Guid organization)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return db.Invitations.Where(row => row.OrganizationId == organization && row.RevokedUtc == null && row.RedeemedUtc == null && row.ExpiresUtc > now);
    }

    /// <param name="revision">What the sender looked at. Without it, the newest counts.</param>
    public async Task<(Membership? Member, Refusal? Refusal)> SetRolesAsync(Guid organization, Guid id, string[]? roles, int? revision, AccessGiver giver, CancellationToken ct)
    {
        var (member, refusal) = await FindAsync(organization, id, revision, giver, ct);
        if (member is null) return (null, refusal);
        // Somebody who gets a role from a group doesn't need one here.
        if ((roles is not [] || member.Groups.Length == 0) && await CheckAsync(organization, roles, giver, ct) is { } wrong) return (null, wrong);
        if (Rights.IsOwner(member.Roles) && !Rights.IsOwner(roles!) && await IsLastOwnerAsync(member, ct)) return (null, LastOwner);
        var rules = await AccessRules.ReadAsync(db, organization, ct);
        // An invitation from before must not bring back what they lose now, for example after another provider makes them somebody new.
        if (Rights.Allowed(member.Roles, rules).Except(Rights.Allowed(roles!, rules)).Any() && member.Email is { } email && await RevokeAsync(organization, email, giver, ct) is { } more) return (null, more);
        var (before, owned) = (member.Roles, Owns(member, rules));
        if (!before.SequenceEqual(member.Give(roles!, rules).Roles)) member.Revision++;
        if (owned && !Owns(member, rules)) await EndServerLinksAsync(organization, ct);
        return await SaveAsync(ct) ? (member, null) : (null, MemberChanged);
    }

    public async Task<Refusal?> RemoveAsync(Guid organization, Guid id, int? revision, AccessGiver giver, CancellationToken ct)
    {
        var (member, refusal) = await FindAsync(organization, id, revision, giver, ct);
        if (member is null) return refusal;
        if (Rights.IsOwner(member.Roles) && await IsLastOwnerAsync(member, ct)) return LastOwner;
        // Otherwise they come back in with a link that they still have.
        if (member.Email is { } email && await RevokeAsync(organization, email, giver, ct) is { } more) return more;
        if (Owns(member, await AccessRules.ReadAsync(db, organization, ct))) await EndServerLinksAsync(organization, ct);
        db.Memberships.Remove(member);
        return await SaveAsync(ct) ? null : MemberChanged;
    }

    /// <summary>Makes an invitation, without sending it. Earlier links for this address stop working.</summary>
    /// <param name="evenIfMember">Whether members are invited after all, with a link that only works after a change of provider.</param>
    public async Task<(OrganizationInvitation? Invitation, string? Token, Refusal? Refusal)> InviteAsync(Guid organization, string? address, string[]? roles, bool evenIfMember, AccessGiver giver, CancellationToken ct)
    {
        if (OnboardingEndpoints.ParseEmail(address) is not { } email) return (null, null, Refusal.Invalid("invalid-email", "Enter a valid email address."));
        if (await CheckAsync(organization, roles, giver, ct) is { } refusal) return (null, null, refusal);
        var normalized = email.ToUpperInvariant();
        var replaced = await To(organization, email).AsNoTracking().ToListAsync(ct);
        // A link that a member can use now, such as one from the server or from before a change of provider, can be sent again.
        var again = replaced.Exists(row => row.NotForRegistration != configuration.Registration() && row.Roles.ToHashSet().SetEquals(roles!));
        if (!evenIfMember && !again && await db.Memberships.AnyAsync(row => row.OrganizationId == organization && row.Email != null && row.Email.ToUpper() == normalized, ct))
            return (null, null, Refusal.Conflict("already-member", "Somebody with this email address is a member already. Change their roles instead. When they lost access because Packboat changed to another sign-in provider, remove them first. To prepare such a change, invite them through the API with evenIfMember."));
        if (await RevokeAsync(organization, email, giver, ct) is { } more) return (null, null, more);
        // Only a link from the server can make an owner of a member, so the same one sent again stays one from the server.
        var by = replaced.Find(row => row.InvitedByIssuer == InstallationData.ByServer && row.Roles.ToHashSet().SetEquals(roles!)) is { } server ? (server.InvitedByIssuer, server.InvitedBySubject) : (giver.Issuer, giver.Subject);
        var (invitation, token) = OnboardingEndpoints.Issue(organization, email, [.. roles!.Distinct()], by, clock.GetUtcNow().UtcDateTime,
            isFirstOwner: Rights.IsOwner(roles!) && replaced.Exists(row => row.IsFirstOwner), notFor: evenIfMember ? configuration.Registration() : null);
        db.Invitations.Add(invitation);
        await db.SaveChangesAsync(ct);
        return (invitation, token, null);
    }

    public async Task<Refusal?> RevokeInvitationAsync(Guid organization, Guid id, AccessGiver giver, CancellationToken ct)
    {
        if (await Pending(organization).SingleOrDefaultAsync(row => row.Id == id, ct) is not { } invitation) return UnknownInvitation;
        if (await CheckAsync(organization, invitation.Roles, giver, ct) is { } more) return more;
        invitation.RevokedUtc = clock.GetUtcNow().UtcDateTime;
        return await SaveAsync(ct) ? null : Refusal.Conflict(AzureDeployments.Busy, "This invitation just changed. Refresh the list and try again.");
    }

    /// <summary>Makes a role, or changes what an existing one allows. That counts at once for everybody who has it.</summary>
    public async Task<(OrganizationRole? Role, bool Added, Refusal? Refusal)> SaveRoleAsync(Guid organization, string name, string[] permissions, Guid[]? projects, Guid[]? environments, AccessGiver giver, CancellationToken ct)
    {
        if (BuiltInRole.All.ContainsKey(name)) return Refused(Refusal.Conflict("built-in-role", $"{name} is a role of Packboat itself, and can't change. Choose another name."));
        if (Exceeds(permissions, giver) is { } more) return Refused(more);
        var role = await db.Roles.SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Name == name, ct);
        var added = role is null;
        if (role is null) db.Roles.Add(role = new() { OrganizationId = organization, Name = name, Permissions = permissions, Projects = projects, Environments = environments });
        else
        {
            if (Exceeds(role.Permissions, giver) is { } had) return Refused(had);
            if ((projects ?? environments) is not null && !role.IsLimited && await UsedByAsync(organization, name, ct) is { } used)
                return Refused(Refusal.Conflict("in-use", $"{used} the role {name}, and a role for people can't have a limit yet. Make another one."));
            (role.Permissions, role.Projects, role.Environments) = (permissions, projects, environments);
        }
        await db.SaveChangesAsync(ct);
        await Rights.RefreshAsync(db, organization, ct);
        return (role, added, null);

        static (OrganizationRole?, bool, Refusal?) Refused(Refusal refusal) => (null, false, refusal);
    }

    public async Task<Refusal?> DeleteRoleAsync(Guid organization, string name, AccessGiver giver, CancellationToken ct)
    {
        if (BuiltInRole.All.ContainsKey(name)) return Refusal.Conflict("built-in-role", $"{name} is a role of Packboat itself, and always exists.");
        if (await db.Roles.SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Name == name, ct) is not { } role)
            return new(StatusCodes.Status404NotFound, "unknown-role", $"There is no role {name}.");
        if (Exceeds(role.Permissions, giver) is { } more) return more;
        if (await UsedByAsync(organization, name, ct) is { } used) return Refusal.Conflict("in-use", $"{used} the role {name}. Give them another one first.");
        db.Roles.Remove(role);
        await db.SaveChangesAsync(ct);
        return null;
    }

    /// <summary>Gives everybody in a group at the provider these roles. For members it counts at once, and for others when they sign in.</summary>
    /// <param name="roles">Empty when the group gives nothing any more.</param>
    public async Task<Refusal?> SetGroupAsync(Guid organization, string group, string[] roles, AccessGiver giver, CancellationToken ct)
    {
        // SQL Server ignores spaces at the end, so it would take one group for another.
        if (string.IsNullOrWhiteSpace(group) || group.Length > GroupRoles.MaxLength || group.Any(char.IsControl) || group.Trim().Length != group.Length)
            return Refusal.Invalid("invalid-group", $"Send the group as your provider writes it, at most {GroupRoles.MaxLength} characters and without spaces around it.");
        if (roles.Length > 0 && await CheckAsync(organization, roles, giver, ct) is { } refusal) return refusal;
        var known = await db.GroupRoles.SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Group == group, ct);
        if (known is not null && await CheckAsync(organization, known.Roles, giver, ct) is { } more) return more;
        if (known is not null && Rights.IsOwner(known.Roles) && !Rights.IsOwner(roles)) await EndServerLinksAsync(organization, ct);
        roles = [.. roles.Distinct().Order(StringComparer.Ordinal)];
        if (known is null && roles.Length > 0) db.GroupRoles.Add(new() { OrganizationId = organization, Group = group, Roles = roles });
        else if (known is not null && roles.Length > 0) known.Roles = roles;
        else if (known is not null) db.GroupRoles.Remove(known);
        await db.SaveChangesAsync(ct);
        await Rights.RefreshAsync(db, organization, ct);
        return null;
    }

    /// <summary>Writes down what the provider says about the groups of somebody who signs in. That makes them a member, changes what they may do, or ends it.</summary>
    public async Task SignInAsync(ClaimsPrincipal person, string[] groups, CancellationToken ct)
    {
        var members = OnboardingEndpoints.MembershipsFor(db, person);
        var organizations = await db.GroupRoles.Select(row => row.OrganizationId).Union(members.Select(row => row.OrganizationId)).ToListAsync(ct);
        foreach (var organization in organizations)
        {
            if (await IsUpToDateAsync(organization)) continue;
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await Rights.LockAsync(db, organization, ct);
            var rules = await AccessRules.ReadAsync(db, organization, ct);
            var member = await members.SingleOrDefaultAsync(row => row.OrganizationId == organization, ct);
            var owned = member is not null && Owns(member, rules);
            if (member is not null) member.Revision++;
            else if (Rights.Counting(groups, rules).Length == 0) continue;
            else db.Memberships.Add(member = new()
            {
                OrganizationId = organization, Issuer = person.FindFirstValue(PortalFeature.IssuerClaim)!, Subject = person.FindFirstValue("sub")!,
                // An address that nobody checked can be somebody else's.
                Email = person.FindFirstValue(Identity.SignIn.EmailVerified) == "true" ? OnboardingEndpoints.ParseEmail(person.FindFirstValue("email")) : null, DisplayName = OrganizationAccess.DisplayName(person)
            });
            member.PutIn(groups, rules);
            if (owned && !Owns(member, rules)) await EndServerLinksAsync(organization, ct);
            if (member is { Roles.Length: 0, Groups.Length: 0 }) db.Memberships.Remove(member);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        // Most of the time nothing changed, and then nobody has to wait for anybody.
        async Task<bool> IsUpToDateAsync(Guid organization)
        {
            var known = await members.AsNoTracking().Where(row => row.OrganizationId == organization).Select(row => row.Groups).SingleOrDefaultAsync(ct) ?? [];
            var rules = await AccessRules.ReadAsync(db, organization, ct);
            return known.SequenceEqual(Rights.Counting(groups, rules));
        }
    }

    /// <summary>Whether these roles exist, and the sender may give them to people.</summary>
    public async Task<Refusal?> CheckAsync(Guid organization, string[]? roles, AccessGiver giver, CancellationToken ct)
    {
        if (roles is not { Length: > 0 }) return Refusal.Invalid("no-roles", "Choose at least one role.");
        var own = await db.Roles.AsNoTracking().Where(row => row.OrganizationId == organization).ToDictionaryAsync(row => row.Name, ct);
        foreach (var role in roles)
        {
            if (role is null || !BuiltInRole.All.ContainsKey(role) && !own.ContainsKey(role))
                return Refusal.Invalid("unknown-role", $"There is no role {role}. These exist: {string.Join(", ", BuiltInRole.All.Keys.Concat(own.Keys.Order()))}.");
            // The pages of the portal can't show a part of an organization yet.
            if (own.GetValueOrDefault(role) is { IsLimited: true }) return Refusal.Invalid("limited-role", $"{role} only reaches some projects or environments. That works for keys, and not for people yet.");
            if (Exceeds(BuiltInRole.All.GetValueOrDefault(role) ?? own[role].Permissions, giver) is { } more) return more;
        }
        return null;
    }

    private static Refusal? Exceeds(IEnumerable<string> permissions, AccessGiver giver) => permissions.Except(giver.Permissions).ToArray() is { Length: > 0 } missing
        ? new(StatusCodes.Status403Forbidden, "missing-permission", $"This takes {string.Join(" and ", missing)}, which you don't have yourself.") : null;

    private async Task<(Membership? Member, Refusal? Refusal)> FindAsync(Guid organization, Guid id, int? revision, AccessGiver giver, CancellationToken ct)
    {
        if (await db.Memberships.SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Id == id, ct) is not { } member) return (null, UnknownMember);
        if (revision is not null && member.Revision != revision) return (null, MemberChanged);
        return Exceeds(member.Permissions, giver) is { } more ? (null, more) : (member, null);
    }

    /// <summary>Whether somebody is an owner now, also through a group.</summary>
    private static bool Owns(Membership member, AccessRules rules) => Rights.IsOwner(Rights.RolesOf(member, rules));

    private async Task<bool> IsLastOwnerAsync(Membership member, CancellationToken ct) =>
        !(await db.Memberships.AsNoTracking().Where(row => row.OrganizationId == member.OrganizationId && row.Id != member.Id).Select(row => row.Roles).ToListAsync(ct)).Exists(Rights.IsOwner);

    private async Task<string?> UsedByAsync(Guid organization, string role, CancellationToken ct)
    {
        var members = await db.Memberships.CountAsync(row => row.OrganizationId == organization && row.Roles.Contains(role), ct);
        var invitations = await Pending(organization).CountAsync(row => row.Roles.Contains(role), ct);
        var groups = (await db.GroupRoles.AsNoTracking().Where(row => row.OrganizationId == organization).ToListAsync(ct)).Where(row => row.Roles.Contains(role)).Select(row => row.Group).ToArray();
        return (members, invitations) switch
        {
            (0, 0) => groups.Length == 0 ? null : $"The group {groups[0]} has",
            (0, _) => invitations == 1 ? "1 invitation has" : $"{invitations} invitations have",
            _ => members == 1 ? "1 member has" : $"{members} members have"
        };
    }

    /// <summary>A link from the server makes an owner, also of a member. One that is still open must not bring an owner back. The server can always make another.</summary>
    private Task EndServerLinksAsync(Guid organization, CancellationToken ct) => RevokeAsync(Pending(organization).Where(row => row.InvitedByIssuer == InstallationData.ByServer), ct);

    private IQueryable<OrganizationInvitation> To(Guid organization, string email)
    {
        var normalized = email.ToUpperInvariant();
        return Pending(organization).Where(row => row.Email.ToUpper() == normalized);
    }

    /// <summary>Makes the links for this address stop working. Only somebody who could have sent them may do that.</summary>
    private async Task<Refusal?> RevokeAsync(Guid organization, string email, AccessGiver giver, CancellationToken ct)
    {
        foreach (var earlier in await To(organization, email).AsNoTracking().ToListAsync(ct))
            if (await CheckAsync(organization, earlier.Roles, giver, ct) is { } more) return more;
        await RevokeAsync(To(organization, email), ct);
        return null;
    }

    private Task RevokeAsync(IQueryable<OrganizationInvitation> invitations, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return invitations.ExecuteUpdateAsync(set => set.SetProperty(row => row.RevokedUtc, now), ct);
    }

    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return false; }
        return true;
    }
}
