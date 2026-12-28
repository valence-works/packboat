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

    internal static void Configure(ModelBuilder model, bool sqlServer) => model.Entity<OrganizationRole>(entity =>
    {
        entity.HasKey(x => new { x.OrganizationId, x.Name });
        var name = entity.Property(x => x.Name).HasMaxLength(ShortName.MaxLength);
        if (sqlServer) name.UseCollation(PortalDb.Exact);
        entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    });
}

/// <summary>The roles that people get because their provider says that they are in a group.</summary>
public sealed class GroupRoles
{
    public const int MaxLength = 200;

    public Guid OrganizationId { get; init; }
    /// <summary>What the provider calls the group. Entra sends an ID, and others a name or a path.</summary>
    public required string Group { get; init; }
    public required string[] Roles { get; set; }

    internal static void Configure(ModelBuilder model, bool sqlServer) => model.Entity<GroupRoles>(entity =>
    {
        entity.HasKey(x => new { x.OrganizationId, x.Group });
        var group = entity.Property(x => x.Group).HasMaxLength(MaxLength);
        if (sqlServer) group.UseCollation(PortalDb.Exact);
        entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    });
}

/// <summary>What an organization decided about roles.</summary>
/// <param name="Roles">What its own roles allow in all of it.</param>
/// <param name="Groups">The roles of each group.</param>
public sealed record AccessRules(IReadOnlyDictionary<string, string[]> Roles, IReadOnlyDictionary<string, string[]> Groups)
{
    /// <summary>For an organization that decided nothing yet.</summary>
    public static readonly AccessRules None = new(new Dictionary<string, string[]>(), new Dictionary<string, string[]>());

    public static async Task<AccessRules> ReadAsync(PortalDb db, Guid organization, CancellationToken ct) => new(
        await db.Roles.AsNoTracking().Where(row => row.OrganizationId == organization && row.Projects == null && row.Environments == null).ToDictionaryAsync(row => row.Name, row => row.Permissions, ct),
        await db.GroupRoles.AsNoTracking().Where(row => row.OrganizationId == organization).ToDictionaryAsync(row => row.Group, row => row.Roles, ct));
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

    /// <summary>Gives a member these roles instead of the ones they have. Their groups can give more.</summary>
    public static Membership Give(this Membership member, IEnumerable<string> roles, AccessRules? rules = null)
    {
        member.Roles = [.. roles.Distinct().Order(StringComparer.Ordinal)];
        return member.WorkOut(rules ?? AccessRules.None);
    }

    /// <summary>Writes down which groups a member is in. Only the ones that give a role count.</summary>
    public static Membership PutIn(this Membership member, IEnumerable<string> groups, AccessRules rules)
    {
        member.Groups = Counting(groups, rules);
        return member.WorkOut(rules);
    }

    /// <summary>The groups that give a role here.</summary>
    public static string[] Counting(IEnumerable<string> groups, AccessRules rules) => [.. groups.Where(rules.Groups.ContainsKey).Distinct().Order(StringComparer.Ordinal)];

    /// <summary>The roles that a member has, also through groups.</summary>
    public static IEnumerable<string> RolesOf(Membership member, AccessRules rules) =>
        member.Roles.Concat(member.Groups.SelectMany(group => rules.Groups.GetValueOrDefault(group) ?? [])).Distinct();

    /// <summary>What these roles allow together.</summary>
    public static HashSet<string> Allowed(IEnumerable<string> roles, AccessRules rules) =>
        [.. roles.SelectMany(role => BuiltInRole.All.GetValueOrDefault(role) ?? rules.Roles.GetValueOrDefault(role) ?? [])];

    private static Membership WorkOut(this Membership member, AccessRules rules)
    {
        var allowed = Allowed(RolesOf(member, rules), rules);
        string[] permissions = [.. Permission.All.Where(allowed.Contains)];
        // What they approved for the infrastructure ends with the right to do that, also when they get it back later.
        if (member.Permissions.Except(permissions).Contains(Permission.InfrastructureManage)) member.OwnerGeneration++;
        if (!member.Permissions.SequenceEqual(permissions)) member.Permissions = permissions;
        return member;
    }

    /// <summary>Lets one change through at a time in an organization, until the transaction of the caller ends.</summary>
    public static Task LockAsync(PortalDb db, Guid organization, CancellationToken ct) => db.Organizations.Where(row => row.Id == organization)
        .ExecuteUpdateAsync(set => set.SetProperty(row => row.AccessRevision, row => row.AccessRevision + 1), ct);

    /// <summary>Works out again what the members may do, after a role or a group changed. Do that in the same transaction. Whoever has nothing left is no member any more.</summary>
    public static async Task RefreshAsync(PortalDb db, Guid organization, CancellationToken ct)
    {
        var rules = await AccessRules.ReadAsync(db, organization, ct);
        foreach (var member in await db.Memberships.Where(row => row.OrganizationId == organization).ToListAsync(ct))
        {
            var (permissions, groups) = (member.Permissions, member.Groups.Length);
            member.PutIn(member.Groups, rules);
            if (member is { Roles.Length: 0, Groups.Length: 0 }) db.Memberships.Remove(member);
            else if (!ReferenceEquals(permissions, member.Permissions) || groups != member.Groups.Length) member.Revision++;
        }
        await db.SaveChangesAsync(ct);
    }
}
