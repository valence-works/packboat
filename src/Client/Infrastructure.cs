using System.Text.Json.Serialization;

namespace Packboat.Client;

/// <summary>An environment to create in Azure, or one that has to get a PostgreSQL server too.</summary>
/// <param name="Name">The short name, such as production. It never changes. Without it, Packboat makes something new and gives it a short name from the title.</param>
/// <param name="Connection">The short name of the Azure connection. It says in which resource group the environment comes.</param>
/// <param name="Title">The name as people read it. It only counts for a new environment. Without it, that is the short name.</param>
/// <param name="Postgres">Whether it has a PostgreSQL server for the databases of applications. Leaving this out never takes a server away.</param>
/// <param name="Approve">Whether Packboat may create it at once. Without this, it first shows what Azure is going to create, and waits for a yes.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateEnvironment(string? Name, string Connection, string? Title = null, bool Postgres = false, bool Approve = false);

/// <summary>A registry for images to create in Azure.</summary>
/// <param name="Name">The short name, such as images. It never changes. Without it, Packboat makes something new and gives it a short name from the title.</param>
/// <param name="Connection">The short name of the Azure connection. It says in which resource group the registry comes.</param>
/// <param name="Title">The name as people read it. Without it, that is the short name.</param>
/// <param name="AzureName">The name in Azure, with 5 to 50 lowercase letters and digits. Nobody else in the world may have it. Without it, Packboat makes one that is free.</param>
/// <param name="Approve">Whether Packboat may create it at once. Without this, it first shows what Azure is going to create, and waits for a yes.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateRegistry(string? Name, string Connection, string? Title = null, string? AzureName = null, bool Approve = false);

/// <summary>A registry that holds images.</summary>
/// <param name="Name">The short name, such as images. It never changes.</param>
/// <param name="Title">The name as people read it.</param>
/// <param name="Address">Where it is, such as acmeimages.azurecr.io.</param>
/// <param name="Connection">The Azure connection that Packboat made it with. Empty for a registry that already existed, or when this key can't see the connection.</param>
public sealed record Registry(string Name, string Title, string Address, string? Connection);

/// <summary>A registry that already exists, such as one that your company uses.</summary>
/// <param name="Name">The short name, such as company. It never changes. Without it, Packboat makes something new and gives it a short name from the title.</param>
/// <param name="Address">Where it is, such as acmeimages.azurecr.io. It has to be a registry in Azure.</param>
/// <param name="Username">The name of a token that may push and pull in the repositories of your projects.</param>
/// <param name="Password">The password of that token. Packboat encrypts it, and nobody can read it again.</param>
/// <param name="Title">The name as people read it. It only counts for a new one. Without it, that is the short name.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveRegistry(string? Name, string Address, string Username, string Password, string? Title = null)
{
    /// <summary>Leaves out the password, so that it can't end up in a log.</summary>
    public override string ToString() => $"{Name} ({Address})";
}

/// <summary>A NuGet feed that projects get packages from.</summary>
/// <param name="Name">The short name, such as company. It never changes. Without it, Packboat makes something new and gives it a short name from the title.</param>
/// <param name="Address">The address of its index, such as https://api.nuget.org/v3/index.json.</param>
/// <param name="Username">The name to sign in with. A public feed needs none. Without a username and password, a feed that exists keeps what it has. Two empty texts take that away.</param>
/// <param name="Password">The password or token. Packboat encrypts it, and nobody can read it again.</param>
/// <param name="Title">The name as people read it. It only counts for a new one. Without it, that is the short name.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveFeed(string? Name, string Address, string? Username = null, string? Password = null, string? Title = null)
{
    /// <summary>Leaves out the password, so that it can't end up in a log.</summary>
    public override string ToString() => $"{Name} ({Address})";
}

/// <summary>A NuGet feed that projects get packages from.</summary>
/// <param name="Name">The short name, such as company. It never changes.</param>
/// <param name="Title">The name as people read it.</param>
/// <param name="Address">The address of its index.</param>
/// <param name="HasLogin">Whether Packboat signs in there.</param>
public sealed record Feed(string Name, string Title, string Address, bool HasLogin);

/// <summary>A public image that projects can start from.</summary>
/// <param name="Image">The image, with a tag or a digest.</param>
/// <param name="Title">The name as people read it.</param>
public sealed record BaseImage(string Image, string Title);

/// <summary>A public image that projects can start from.</summary>
/// <param name="Image">The image, such as ghcr.io/acme/host:2. It comes from ghcr.io, mcr.microsoft.com or docker.io, and has a tag or a digest.</param>
/// <param name="Title">The name as people read it. Without it, that is the image with a shorter digest.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveBaseImage(string Image, string? Title = null);

/// <summary>Something that Packboat creates in Azure.</summary>
/// <param name="Id">Follow it, approve it or discard it with this.</param>
/// <param name="Kind">What it is.</param>
/// <param name="Name">The short name. Empty for an old change of something that never came to exist.</param>
/// <param name="Title">The name as people read it.</param>
/// <param name="Connection">The Azure connection. Empty when that is gone, or when this key can't see it.</param>
/// <param name="Status">How far it is.</param>
/// <param name="Creates">What Azure is going to create. Empty before Packboat knows that, and when it is done.</param>
/// <param name="RequestedBy">Who asked for it.</param>
/// <param name="RequestedAt">When it was asked for.</param>
/// <param name="CompletedAt">When it ended, also when it failed.</param>
/// <param name="Error">Why it failed. Ask for the same thing again to go on where it stopped.</param>
public sealed record InfrastructureChange(Guid Id, InfrastructureKind Kind, string? Name, string Title, string? Connection, InfrastructureStatus Status, CloudResource[] Creates,
    string RequestedBy, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt, string? Error);

/// <summary>A resource in Azure.</summary>
/// <param name="Kind">What it is, such as Virtual network.</param>
/// <param name="Name">Its name in Azure.</param>
public sealed record CloudResource(string Kind, string Name);

/// <summary>What Packboat creates.</summary>
[JsonConverter(typeof(JsonText<InfrastructureKind>))]
public enum InfrastructureKind
{
    /// <summary>Something that this version of the client doesn't know yet.</summary>
    Unknown,
    /// <summary>A place where applications run.</summary>
    Environment,
    /// <summary>A place for images.</summary>
    Registry
}

/// <summary>How far a change of the infrastructure is.</summary>
[JsonConverter(typeof(JsonText<InfrastructureStatus>))]
public enum InfrastructureStatus
{
    /// <summary>Something that this version of the client doesn't know yet.</summary>
    Unknown,
    /// <summary>Packboat finds out what Azure has to create.</summary>
    Planning,
    /// <summary>The plan is ready and waits for a yes. Azure does nothing yet.</summary>
    Waiting,
    /// <summary>Azure is creating it.</summary>
    Creating,
    /// <summary>It is ready.</summary>
    Succeeded,
    /// <summary>It stopped. What Azure already created is still there, and may cost money.</summary>
    Failed,
    /// <summary>Somebody said no, or gave up after it failed.</summary>
    Discarded
}
