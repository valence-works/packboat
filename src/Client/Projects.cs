using System.Text.Json;
using System.Text.Json.Serialization;

namespace Packboat.Client;

/// <summary>Turns NuGet packages into an image.</summary>
/// <param name="Name">The short name, such as webshop-api. It never changes.</param>
/// <param name="Title">The name as people read it.</param>
/// <param name="Image">The newest published image, with its digest. Empty when nothing was published yet.</param>
/// <param name="PublishedAt">When that was.</param>
public sealed record Project(string Name, string Title, string? Image, DateTimeOffset? PublishedAt);

/// <summary>A project to save. That makes it, or changes what you send. What you leave out stays as it is.</summary>
/// <param name="Name">The short name, such as webshop-api. It never changes. Without it, Packboat makes something new and gives it a short name from the title.</param>
/// <param name="Registry">The short name of the registry where the images go. A new project needs one, or an empty text to choose it later. It can't publish before that.</param>
/// <param name="Title">The name as people read it. Without it, a new project gets its short name.</param>
/// <param name="Repository">The path in the registry, such as acme/webshop-api. A new project gets one from its short name.</param>
/// <param name="Feed">The short name of the feed that has its packages. An empty text takes the feed away.</param>
/// <param name="BaseImage">The image that every build starts from, with a tag or a digest. A new project gets the CShells host. With an empty text it gets none yet, and it can't build before it has one.</param>
/// <param name="Settings">The settings of the CShells host, as a JSON object.</param>
/// <param name="BasedOn">The revision that you looked at. Packboat then refuses when somebody else changed this project in the meantime.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveProject(string? Name, string? Registry = null, string? Title = null, string? Repository = null, string? Feed = null, string? BaseImage = null, JsonElement? Settings = null,
    int? BasedOn = null);

/// <summary>How a project makes its images.</summary>
/// <param name="Name">The short name.</param>
/// <param name="Title">The name as people read it.</param>
/// <param name="Registry">The short name of the registry where the images go.</param>
/// <param name="Repository">The path in the registry.</param>
/// <param name="Feed">The short name of the feed that has its packages.</param>
/// <param name="BaseImage">The image that every build starts from.</param>
/// <param name="Settings">The settings of the CShells host.</param>
/// <param name="AutomaticBuilds">What starts a build by itself. Empty when nothing does.</param>
/// <param name="Revision">Goes up when these settings change. Send it back as BasedOn.</param>
public sealed record ProjectSettings(string Name, string Title, string? Registry, string? Repository, string? Feed, string? BaseImage, JsonElement Settings, AutomaticBuilds? AutomaticBuilds,
    int Revision);

/// <summary>Builds an image when the feed of the project has a new version of a package. Publishing stays a separate step.</summary>
/// <param name="Package">The package ID, such as Webshop.Api. It is the first package of the project.</param>
/// <param name="Versions">Which versions count, as a NuGet version range such as [1.0,2.0).</param>
/// <param name="Prereleases">Whether prereleases count too.</param>
/// <param name="BasedOn">The revision that you looked at. Packboat then refuses when somebody else changed this in the meantime. 0 means that nothing is set up.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveAutomaticBuilds(string Package, string Versions, bool Prereleases = false, int? BasedOn = null);

/// <summary>What starts a build of a project by itself.</summary>
/// <param name="Package">The package ID.</param>
/// <param name="Versions">Which versions count, as a NuGet version range.</param>
/// <param name="Prereleases">Whether prereleases count too.</param>
/// <param name="Revision">Goes up when this changes. Send it back as BasedOn.</param>
public sealed record AutomaticBuilds(string Package, string Versions, bool Prereleases, int Revision);

/// <summary>The images that a project published, and which of them has the tag stable.</summary>
/// <param name="Repository">Where the images go, such as acme.azurecr.io/webshop-api. Empty when the project has no registry yet.</param>
/// <param name="Stable">The digest of the image with the tag stable, if there is one.</param>
/// <param name="RegistryUnavailable">Whether the registry didn't answer. Packboat then doesn't know which image is stable.</param>
/// <param name="Images">The images in that repository, newest first.</param>
/// <param name="Changes">The last 50 times that somebody moved the tag, newest first.</param>
public sealed record ProjectReleases(string? Repository, string? Stable, bool RegistryUnavailable, ReleasedImage[] Images, StableChange[] Changes);

/// <summary>An image that a project published.</summary>
/// <param name="Digest">The digest, which starts with sha256.</param>
/// <param name="Package">The first package of the project.</param>
/// <param name="Version">The version of that package in this image.</param>
/// <param name="PublishedAt">When it was published.</param>
public sealed record ReleasedImage(string Digest, string Package, string Version, DateTimeOffset PublishedAt);

/// <summary>An image that gets the tag stable.</summary>
/// <param name="Digest">The digest of an image that this project published.</param>
/// <param name="BasedOn">The digest that was stable when you looked, or an empty text when there was none. Packboat then refuses when it is another one by now.</param>
/// <param name="Repository">Where you saw the image. Packboat then refuses when the project publishes to another place by now.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MakeStable(string Digest, string? BasedOn = null, string? Repository = null);

/// <summary>One time that somebody moved the tag stable.</summary>
/// <param name="Id">Follow the change with this.</param>
/// <param name="Digest">The image that gets the tag.</param>
/// <param name="PreviousDigest">The image that had it, if one did.</param>
/// <param name="Status">How far it is.</param>
/// <param name="RequestedBy">Who asked for it.</param>
/// <param name="RequestedAt">When it was asked for.</param>
/// <param name="CompletedAt">When it ended, also when it failed.</param>
/// <param name="Error">Why it failed.</param>
public sealed record StableChange(Guid Id, string Digest, string? PreviousDigest, ChangeStatus Status, string RequestedBy, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt, string? Error);

/// <summary>Somebody who maintains a project: sets up its automatic builds, and decides which image is stable.</summary>
/// <param name="Member">The ID of the member.</param>
/// <param name="Name">The name or address, if Packboat knows it.</param>
/// <param name="ByRole">Whether a role gives this for every project. It can't be taken away for one project then.</param>
public sealed record Maintainer(Guid Member, string? Name, bool ByRole);

/// <summary>A NuGet package of a project.</summary>
/// <param name="Id">The package ID, in lowercase.</param>
/// <param name="Version">The exact version.</param>
public sealed record ProjectPackage(string Id, string Version);

/// <summary>An image to build and publish.</summary>
/// <param name="Packages">Versions by package ID, such as 2.4.0 for Webshop.Api. Packages that you don't name stay as they are in the newest published image. A new ID is added. Without any, the same packages are built again, on the newest base image.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StartBuild(Dictionary<string, string>? Packages = null);

/// <summary>A build of a project, from its packages to a published image.</summary>
/// <param name="Id">Follow the build with this.</param>
/// <param name="Status">Whether it is done.</param>
/// <param name="Step">What it does now, or did last.</param>
/// <param name="RequestedBy">Who asked for it.</param>
/// <param name="RequestedAt">When it was asked for.</param>
/// <param name="CompletedAt">When it ended, also when it failed.</param>
/// <param name="Packages">The packages of the project in this image.</param>
/// <param name="OtherChanges">Packages that changed along, because the ones of the project need them. Empty until they are resolved.</param>
/// <param name="Image">The published image, with its digest. An application can use it from now on.</param>
/// <param name="Error">Why it failed. The log says more.</param>
public sealed record Build(Guid Id, BuildStatus Status, BuildStep Step, string RequestedBy, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt,
    ProjectPackage[] Packages, PackageChange[] OtherChanges, string? Image, string? Error);

/// <summary>A package that is different from the image before.</summary>
/// <param name="Id">The package ID, in lowercase.</param>
/// <param name="From">The version before. Empty when it wasn't there.</param>
/// <param name="To">The version now. Empty when it is gone.</param>
public sealed record PackageChange(string Id, string? From, string? To);

/// <summary>How far a build is.</summary>
[JsonConverter(typeof(JsonText<BuildStatus>))]
public enum BuildStatus
{
    /// <summary>Something that this version of the client doesn't know yet.</summary>
    Unknown,
    /// <summary>It waits or is going on.</summary>
    Running,
    /// <summary>The image is published.</summary>
    Succeeded,
    /// <summary>It stopped before the image was published.</summary>
    Failed
}

/// <summary>What a build does.</summary>
[JsonConverter(typeof(JsonText<BuildStep>))]
public enum BuildStep
{
    /// <summary>Something that this version of the client doesn't know yet.</summary>
    Unknown,
    /// <summary>Finds every package that the image needs.</summary>
    Resolve,
    /// <summary>Makes the image and starts it once, to see that it works.</summary>
    Build,
    /// <summary>Sends the image to the registry.</summary>
    Publish
}
