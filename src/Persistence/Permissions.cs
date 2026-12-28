using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

/// <summary>Everything that Packboat can allow someone to do. The code that does the work asks for one of these, never for a role.</summary>
public static class Permission
{
    /// <summary>See applications, their status and their history.</summary>
    public const string ApplicationsRead = "applications:read";
    /// <summary>Open the design of an application and save new versions.</summary>
    public const string ApplicationsEdit = "applications:edit";
    /// <summary>Check, deploy, roll back, restart and remove an application.</summary>
    public const string ApplicationsDeploy = "applications:deploy";
    /// <summary>Fill in values, copies and size of an application for one environment.</summary>
    public const string SettingsEdit = "settings:edit";
    /// <summary>See projects, their packages, builds and published images.</summary>
    public const string ProjectsRead = "projects:read";
    /// <summary>Create and set up projects, and choose who maintains them.</summary>
    public const string ProjectsManage = "projects:manage";
    /// <summary>Choose the stable image of a project and its automatic builds.</summary>
    public const string ProjectsMaintain = "projects:maintain";
    /// <summary>Add packages to a project, and plan and build images.</summary>
    public const string ImagesBuild = "images:build";
    /// <summary>Publish a built image to a registry.</summary>
    public const string ImagesPublish = "images:publish";
    /// <summary>See environments, and the registries and package feeds in use.</summary>
    public const string InfrastructureRead = "infrastructure:read";
    /// <summary>Create and connect environments, databases, servers, registries and package feeds, and decide which application may use them.</summary>
    public const string InfrastructureManage = "infrastructure:manage";
    /// <summary>Invite and remove people, and decide what they may do.</summary>
    public const string AccessManage = "access:manage";
    /// <summary>Create organizations. This belongs to the installation, not to one organization.</summary>
    public const string InstallationManage = "installation:manage";

    public static readonly string[] All = [ApplicationsRead, ApplicationsEdit, ApplicationsDeploy, SettingsEdit, ProjectsRead, ProjectsManage, ProjectsMaintain,
        ImagesBuild, ImagesPublish, InfrastructureRead, InfrastructureManage, AccessManage, InstallationManage];
}

/// <summary>What the roles of an organization allow. This is the only place that knows.</summary>
public static class Rights
{
    private static readonly string[] Everyone = [Permission.ApplicationsRead, Permission.ProjectsRead, Permission.InfrastructureRead];
    private static readonly string[] Builder = [Permission.ApplicationsEdit, Permission.SettingsEdit, Permission.ApplicationsDeploy, Permission.ImagesBuild];
    private static readonly string[] Publisher = [Permission.ImagesPublish];
    private static readonly string[] Maintainer = [Permission.ProjectsMaintain];
    private static readonly string[] Owner = [.. Everyone, .. Builder, .. Publisher, .. Maintainer,
        Permission.ProjectsManage, Permission.InfrastructureManage, Permission.AccessManage];

    /// <summary>The permissions of this member. A maintainer has more of them inside the project they maintain.</summary>
    public static IReadOnlySet<string> Of(Membership member, bool maintainsProject = false) => member.Role == MembershipRole.Owner ? Owner.ToHashSet() :
    [
        .. Everyone,
        .. member.CanBuild ? Builder : [],
        .. member.CanPublish ? Publisher : [],
        .. maintainsProject ? Maintainer : []
    ];

    /// <summary>Lets one change through at a time in an organization, until the transaction of the caller ends.</summary>
    public static Task LockAsync(PortalDb db, Guid organization, CancellationToken ct) => db.Organizations.Where(row => row.Id == organization)
        .ExecuteUpdateAsync(set => set.SetProperty(row => row.Name, row => row.Name), ct);

    /// <summary>The members with this permission in their whole organization, for a check inside the query that makes a change.</summary>
    public static IQueryable<Membership> Allowed(this IQueryable<Membership> members, string permission)
    {
        bool everyone = Everyone.Contains(permission), builder = Builder.Contains(permission), publisher = Publisher.Contains(permission), owner = Owner.Contains(permission);
        return members.Where(member => everyone || owner && member.Role == MembershipRole.Owner || builder && member.CanBuild || publisher && member.CanPublish);
    }
}
