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
