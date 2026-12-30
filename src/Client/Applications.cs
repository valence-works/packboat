using System.Text.Json.Serialization;

namespace Packboat.Client;

/// <summary>An application and where it is deployed.</summary>
/// <param name="Name">The short name, such as webshop. It never changes.</param>
/// <param name="Title">The name as people read it, such as My webshop.</param>
/// <param name="Version">The newest saved version.</param>
/// <param name="SavedAt">When that version was saved.</param>
/// <param name="Deployments">Where it runs, or where a change of it failed.</param>
/// <param name="Template">The short name of the template that it was made from, if it was.</param>
public sealed record Application(string Name, string Title, int Version, DateTimeOffset SavedAt, Deployment[] Deployments, string? Template);

/// <summary>A saved version of an application.</summary>
/// <param name="Version">The number, counted from 1.</param>
/// <param name="Title">What the application was called in this version.</param>
/// <param name="SavedAt">When it was saved.</param>
public sealed record ApplicationVersion(int Version, string Title, DateTimeOffset SavedAt);

/// <summary>What a saved version contains.</summary>
/// <param name="Version">The number, counted from 1.</param>
/// <param name="Title">What the application was called in this version.</param>
/// <param name="SavedAt">When it was saved.</param>
/// <param name="File">The application file, in YAML.</param>
public sealed record ApplicationContent(int Version, string Title, DateTimeOffset SavedAt, string File);

/// <summary>One application in one environment.</summary>
/// <param name="Environment">The short name of the environment.</param>
/// <param name="Version">The version that should run now. Empty when nothing runs, such as after a first deployment that failed.</param>
/// <param name="BroughtBy">The change that brought what should run now. A rollback can name it, so that it never undoes something else.</param>
/// <param name="PreviousVersion">The version that a rollback goes back to, if there is one. It is the same version when that was deployed twice, such as with another secret.</param>
/// <param name="Address">The public address, if it has one.</param>
/// <param name="FirstPage">Where a person opens it: the public address with the path of the service that has it. Empty without a public address.</param>
/// <param name="Health">How it runs. Empty when nothing should run, or while a change is going on.</param>
/// <param name="LastChange">The last deployment, rollback or removal.</param>
/// <param name="Services">The services that should run now.</param>
public sealed record Deployment(string Environment, int? Version, Guid? BroughtBy, int? PreviousVersion, string? Address, string? FirstPage, Health? Health, DeploymentChange LastChange, DeployedService[] Services);

/// <summary>A service of a deployed application.</summary>
/// <param name="Name">The name in the application file.</param>
/// <param name="Image">The exact image, with its digest.</param>
/// <param name="Copies">How many copies should run.</param>
/// <param name="Health">How it runs, if a recent check says so.</param>
/// <param name="Problem">What is wrong with it, if something is.</param>
public sealed record DeployedService(string Name, string Image, int Copies, Health? Health, string? Problem);

/// <summary>A change of what runs in an environment.</summary>
/// <param name="Id">Follow the change with this.</param>
/// <param name="Kind">What was asked for.</param>
/// <param name="Version">The version it brings. Empty for a removal.</param>
/// <param name="Status">How far it is.</param>
/// <param name="RequestedBy">Who asked for it.</param>
/// <param name="RequestedAt">When it was asked for.</param>
/// <param name="CompletedAt">When it ended, also when it failed.</param>
/// <param name="Error">Why it failed.</param>
/// <param name="ChangedOutside">Services that somebody changed in Azure, outside Packboat. The change then stopped before it did anything. Ask again with Replace to overwrite them.</param>
/// <param name="Services">How far each service is. Empty until the change starts.</param>
public sealed record DeploymentChange(Guid Id, ChangeKind Kind, int? Version, ChangeStatus Status, string RequestedBy, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt,
    string? Error, string[] ChangedOutside, ServiceProgress[] Services);

/// <summary>How far a change is with one service.</summary>
/// <param name="Name">The name in the application file.</param>
/// <param name="State">What happens with it.</param>
/// <param name="Detail">What Azure says about it, if it says something.</param>
public sealed record ServiceProgress(string Name, ServiceState State, string? Detail);

/// <summary>What a change does.</summary>
[JsonConverter(typeof(JsonText<ChangeKind>))]
public enum ChangeKind
{
    /// <summary>Something that this version of the client doesn't know yet.</summary>
    Unknown,
    /// <summary>Brings a version.</summary>
    Deploy,
    /// <summary>Goes back to the version before.</summary>
    Rollback,
    /// <summary>Takes the application away.</summary>
    Remove
}

/// <summary>How far a change is.</summary>
[JsonConverter(typeof(JsonText<ChangeStatus>))]
public enum ChangeStatus
{
    /// <summary>Something that this version of the client doesn't know yet.</summary>
    Unknown,
    /// <summary>It waits or is going on.</summary>
    Running,
    /// <summary>It is done.</summary>
    Succeeded,
    /// <summary>It stopped before it was done.</summary>
    Failed
}

/// <summary>What a change does with a service.</summary>
[JsonConverter(typeof(JsonText<ServiceState>))]
public enum ServiceState
{
    /// <summary>Something that this version of the client doesn't know yet.</summary>
    Unknown,
    /// <summary>Its turn comes later.</summary>
    Waiting,
    /// <summary>The new version starts.</summary>
    Starting,
    /// <summary>The new version works, but the old one still gets the visitors.</summary>
    Healthy,
    /// <summary>The new version gets the visitors.</summary>
    Serving,
    /// <summary>It was taken away.</summary>
    Stopped,
    /// <summary>It didn't start.</summary>
    Failed
}

/// <summary>How something runs.</summary>
[JsonConverter(typeof(JsonText<Health>))]
public enum Health
{
    /// <summary>There is no recent check.</summary>
    Unknown,
    /// <summary>Everything works.</summary>
    Ready,
    /// <summary>It works, but something is wrong.</summary>
    Degraded,
    /// <summary>It doesn't work.</summary>
    Down,
    /// <summary>It was just changed, and the first check isn't done.</summary>
    Checking
}

/// <summary>An application to save. That makes it, or adds a version. When nothing changed, nothing is saved.</summary>
/// <param name="File">The application file, in YAML or in JSON.</param>
/// <param name="Name">The short name. Without one, Packboat looks for the application with the same title. If there is none, a new one gets its short name from the title, such as my-shop for My Shop.</param>
/// <param name="BasedOn">The version that you edited. Packboat then refuses when somebody saved a newer one. 0 means that the application must not exist yet.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveApplication(string File, string? Name = null, int? BasedOn = null);

/// <summary>Other images for services of an application.</summary>
/// <param name="Images">Images by service, such as the one that a build published. Services that you don't name keep theirs.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UseImages(Dictionary<string, string> Images);

/// <summary>What saving did.</summary>
/// <param name="Name">The short name.</param>
/// <param name="Title">The name as people read it.</param>
/// <param name="Version">The newest version, which is what you sent.</param>
/// <param name="Changed">False when the newest version already was the same.</param>
public sealed record SavedApplication(string Name, string Title, int Version, bool Changed);

/// <summary>What an environment fills in for an application: values, copies and sizes.</summary>
/// <param name="Version">Counted from 1. It is 0 when nothing was filled in yet.</param>
/// <param name="File">The file of the environment, in YAML. It never has secrets.</param>
public sealed record EnvironmentSettings(int Version, string File);

/// <summary>What an environment should fill in from now on. It takes effect with the next deployment.</summary>
/// <param name="File">The complete file of the environment, in YAML or in JSON. What it leaves out uses the default.</param>
/// <param name="BasedOn">The version that you edited. Packboat then refuses when somebody saved a newer one.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveEnvironmentSettings(string File, int? BasedOn = null);

/// <summary>What saving settings did.</summary>
/// <param name="Version">The newest version, which is what you sent.</param>
/// <param name="Changed">False when the newest version already was the same.</param>
public sealed record SavedSettings(int Version, bool Changed);

/// <summary>A version to bring to an environment. Checking it takes the same.</summary>
/// <param name="Version">The saved version. Without one, it is the newest.</param>
/// <param name="PublicService">The service that gets the public address. Without one, the address stays where it is. For a first deployment, Packboat then takes the only HTTP service that no other service calls.</param>
/// <param name="Private">Gives no service a public address.</param>
/// <param name="Secrets">Values by service and then by name. They go to the Key Vault of the environment, and nothing shows them again. A secret that already has a value there can be left out.</param>
/// <param name="Replace">Overwrites what somebody changed in Azure, outside Packboat.</param>
/// <param name="BasedOn">The Plan of a check. Packboat then only deploys when a check would still say the same, so nothing goes along that you didn't see. Send the rest as you did for that check.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DeployApplication(int? Version = null, string? PublicService = null, bool Private = false,
    Dictionary<string, Dictionary<string, string>>? Secrets = null, bool Replace = false, string? BasedOn = null);

/// <summary>Goes back to the deployment before, with the version, values and secrets that it had.</summary>
/// <param name="From">The change that you want to undo, such as the Id that a deployment gave. Packboat then refuses when something else runs, so sending it twice is safe. Without it, a second rollback goes forward again.</param>
/// <param name="Replace">Overwrites what somebody changed in Azure, outside Packboat.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RollBackApplication(Guid? From = null, bool Replace = false);

/// <summary>Takes an application away from an environment. Its saved versions stay, and so do its database and its kept folders.</summary>
/// <param name="Replace">Goes on when somebody changed the application in Azure, outside Packboat.</param>
/// <param name="From">The change that brought what you want to remove. Packboat then refuses when something else runs. When nothing runs, it is the last change.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RemoveApplication(bool Replace = false, Guid? From = null);

/// <summary>What a deployment would do.</summary>
/// <param name="Version">The version that it brings.</param>
/// <param name="CurrentVersion">The version that runs now, if one does.</param>
/// <param name="PublicService">The service with the public address, if there is one.</param>
/// <param name="PublicServices">The services that could have the public address.</param>
/// <param name="Address">The public address, if there is one.</param>
/// <param name="Services">The services that run afterwards.</param>
/// <param name="Stops">The services that run now and won't afterwards.</param>
/// <param name="Secrets">The secrets that this version needs.</param>
/// <param name="ChangedOutside">Services that somebody changed in Azure, as far as the last change noticed. Deploying needs Replace to overwrite them.</param>
/// <param name="Settings">The settings that the services get, without the secrets.</param>
/// <param name="Plan">Stands for everything in this answer. Send it back as BasedOn to deploy exactly this.</param>
public sealed record PlannedDeployment(int Version, int? CurrentVersion, string? PublicService, string[] PublicServices, string? Address, PlannedService[] Services,
    string[] Stops, NeededSecret[] Secrets, string[] ChangedOutside, PlannedSetting[] Settings, string Plan);

/// <summary>A service that a deployment would bring.</summary>
/// <param name="Name">The name in the application file.</param>
/// <param name="Image">The exact image, with its digest.</param>
/// <param name="Copies">How many copies would run.</param>
/// <param name="New">Whether it doesn't run yet.</param>
/// <param name="Changes">What would be different, in words, such as image or settings. Empty for a new service.</param>
/// <param name="Cpu">The cores that each copy gets.</param>
/// <param name="Memory">The memory that each copy gets, in GB.</param>
/// <param name="Folder">The folder whose files it keeps, if there is one.</param>
/// <param name="Database">The name of its own database, if it has one.</param>
public sealed record PlannedService(string Name, string Image, int Copies, bool New, string[] Changes, decimal Cpu, decimal Memory, string? Folder, string? Database);

/// <summary>A setting that a service would get.</summary>
/// <param name="Service">The service that gets it.</param>
/// <param name="Name">The name of the setting.</param>
/// <param name="Value">The value. Empty when you don't have applications:edit, or settings:edit for one that the environment fills in. You always see the public address.</param>
/// <param name="FromEnvironment">Whether the environment fills it in. If not, it is the default of the version, or the public address.</param>
/// <param name="PublicAddress">Whether Packboat fills in the public address of the service.</param>
public sealed record PlannedSetting(string Service, string Name, string? Value, bool FromEnvironment, bool PublicAddress);

/// <summary>A secret that a version needs.</summary>
/// <param name="Service">The service that gets it.</param>
/// <param name="Name">The name of the setting.</param>
/// <param name="Saved">Whether the environment already has a value. If not, send one with the deployment.</param>
/// <param name="About">What to fill in, in words, if the template of the application says so.</param>
public sealed record NeededSecret(string Service, string Name, bool Saved, string? About);
