using System.Text.Json.Serialization;

namespace Packboat.Client;

/// <summary>An application and where it is deployed.</summary>
/// <param name="Name">The short name, such as webshop. It never changes.</param>
/// <param name="Title">The name as people read it, such as My webshop.</param>
/// <param name="Version">The newest saved version.</param>
/// <param name="SavedAt">When that version was saved.</param>
/// <param name="Deployments">Where it runs, or where a change of it failed.</param>
public sealed record Application(string Name, string Title, int Version, DateTimeOffset SavedAt, Deployment[] Deployments);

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
/// <param name="PreviousVersion">The version that a rollback goes back to, if there is one.</param>
/// <param name="Address">The public address, if it has one.</param>
/// <param name="Health">How it runs. Empty when nothing should run, or while a change is going on.</param>
/// <param name="LastChange">The last deployment, rollback or removal.</param>
/// <param name="Services">The services that should run now.</param>
public sealed record Deployment(string Environment, int? Version, int? PreviousVersion, string? Address, Health? Health, DeploymentChange LastChange, DeployedService[] Services);

/// <summary>A service of a deployed application.</summary>
/// <param name="Name">The name in the application file.</param>
/// <param name="Image">The exact image, with its digest.</param>
/// <param name="Copies">How many copies should run.</param>
/// <param name="Health">How it runs, if a recent check says so.</param>
/// <param name="Problem">What is wrong with it, if something is.</param>
public sealed record DeployedService(string Name, string Image, int Copies, Health? Health, string? Problem);

/// <summary>A change of what runs in an environment.</summary>
/// <param name="Kind">What was asked for.</param>
/// <param name="Version">The version it brings. Empty for a removal.</param>
/// <param name="Status">How far it is.</param>
/// <param name="RequestedBy">Who asked for it.</param>
/// <param name="RequestedAt">When it was asked for.</param>
/// <param name="CompletedAt">When it ended, also when it failed.</param>
/// <param name="Error">Why it failed.</param>
/// <param name="ChangedOutside">Services that somebody changed in Azure, outside Packboat. The change then stopped before it did anything.</param>
public sealed record DeploymentChange(ChangeKind Kind, int? Version, ChangeStatus Status, string RequestedBy, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt,
    string? Error, string[] ChangedOutside);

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
/// <param name="Name">The short name. Without one it comes from the name in the file, such as my-shop for My Shop.</param>
/// <param name="BasedOn">The version that you edited. Packboat then refuses when somebody saved a newer one. 0 means that the application must not exist yet.</param>
public sealed record SaveApplication(string File, string? Name = null, int? BasedOn = null);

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
public sealed record SaveEnvironmentSettings(string File, int? BasedOn = null);

/// <summary>What saving settings did.</summary>
/// <param name="Version">The newest version, which is what you sent.</param>
/// <param name="Changed">False when the newest version already was the same.</param>
public sealed record SavedSettings(int Version, bool Changed);
