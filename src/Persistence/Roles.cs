using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

/// <summary>A role that an organization defined itself: a name for a set of permissions.</summary>
public sealed class OrganizationRole
{
    public Guid OrganizationId { get; init; }
    public required string Name { get; init; }
    public required string[] Permissions { get; set; }
    /// <summary>The only projects that it reaches. Null means all of them, also new ones.</summary>
    public Guid[]? Projects { get; set; }
    /// <summary>The only environments that it reaches. Null means all of them, also new ones.</summary>
    public Guid[]? Environments { get; set; }

    public bool IsLimited => (Projects ?? Environments) is not null;

    internal static void Configure(ModelBuilder model) => model.Entity<OrganizationRole>(entity =>
    {
        entity.HasKey(x => new { x.OrganizationId, x.Name });
        entity.Property(x => x.Name).HasMaxLength(ShortName.MaxLength);
        entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    });
}

/// <summary>The roles that every organization has.</summary>
public static class BuiltInRole
{
    public const string Reader = "reader", Builder = "builder", Publisher = "publisher", Developer = "developer", Pipeline = "pipeline", Owner = "owner", Administrator = "administrator";

    private static readonly string[] Read = [Permission.ApplicationsRead, Permission.ProjectsRead, Permission.InfrastructureRead];
    private static readonly string[] Build = [.. Read, Permission.ApplicationsEdit, Permission.SettingsEdit, Permission.ApplicationsDeploy, Permission.ImagesBuild];

    /// <summary>What each of them allows. This is the only place that knows.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> All = new Dictionary<string, string[]>
    {
        [Reader] = Read,
        [Builder] = Build,
        [Publisher] = [.. Read, Permission.ImagesPublish],
        [Developer] = [.. Build, Permission.ImagesPublish],
        [Pipeline] = [Permission.ApplicationsRead, Permission.ApplicationsEdit, Permission.ApplicationsDeploy, Permission.ProjectsRead, Permission.ImagesBuild, Permission.ImagesPublish],
        [Owner] = [.. Permission.All.Except([Permission.InstallationManage])],
        [Administrator] = Permission.All
    };
}

/// <summary>Turns roles into permissions. Members keep the result, so a check needs only their own row, also inside the query that makes a change.</summary>
public static class Rights
{
    /// <summary>The permissions of this member. A maintainer has one more inside the project they maintain.</summary>
    public static IReadOnlySet<string> Of(Membership member, bool maintainsProject = false) =>
        maintainsProject ? [.. member.Permissions, Permission.ProjectsMaintain] : member.Permissions.ToHashSet();

    /// <summary>The members with this permission, for a check inside the query that makes a change.</summary>
    public static IQueryable<Membership> Allowed(this IQueryable<Membership> members, string permission) => members.Where(member => member.Permissions.Contains(permission));

    /// <summary>Whether somebody has one of the roles that can let others in again. An organization with members always keeps one of them.</summary>
    public static bool IsOwner(IEnumerable<string> roles) => roles.Any(role => role is BuiltInRole.Owner or BuiltInRole.Administrator);

    /// <summary>Gives a member these roles instead of the ones they have.</summary>
    /// <param name="own">What the roles of the organization itself allow.</param>
    public static Membership Give(this Membership member, IEnumerable<string> roles, IReadOnlyDictionary<string, string[]>? own = null)
    {
        member.Roles = [.. roles.Distinct().Order(StringComparer.Ordinal)];
        var allowed = member.Roles.SelectMany(role => BuiltInRole.All.GetValueOrDefault(role) ?? own?.GetValueOrDefault(role) ?? []).ToHashSet();
        string[] permissions = [.. Permission.All.Where(allowed.Contains)];
        // What they approved for the infrastructure ends with the right to do that, also when they get it back later.
        if (member.Permissions.Except(permissions).Contains(Permission.InfrastructureManage)) member.OwnerGeneration++;
        if (!member.Permissions.SequenceEqual(permissions)) member.Permissions = permissions;
        return member;
    }

    /// <summary>What the roles of this organization allow in all of it.</summary>
    public static Task<Dictionary<string, string[]>> OwnRolesAsync(PortalDb db, Guid organization, CancellationToken ct) =>
        db.Roles.AsNoTracking().Where(row => row.OrganizationId == organization && row.Projects == null && row.Environments == null).ToDictionaryAsync(row => row.Name, row => row.Permissions, ct);

    /// <summary>Lets one change of access through at a time, until the transaction of the caller ends.</summary>
    public static Task LockAsync(PortalDb db, Guid organization, CancellationToken ct) => db.Organizations.Where(row => row.Id == organization)
        .ExecuteUpdateAsync(set => set.SetProperty(row => row.AccessRevision, row => row.AccessRevision + 1), ct);

    /// <summary>Works out again what the members may do, after a role changed. Save that together with the role.</summary>
    public static async Task RefreshAsync(PortalDb db, Guid organization, CancellationToken ct)
    {
        var own = await OwnRolesAsync(db, organization, ct);
        foreach (var member in await db.Memberships.Where(row => row.OrganizationId == organization).ToListAsync(ct))
        {
            var before = member.Permissions;
            if (!ReferenceEquals(before, member.Give(member.Roles, own).Permissions)) member.Revision++;
        }
        await db.SaveChangesAsync(ct);
    }
}
