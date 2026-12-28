namespace Packboat.Client;

/// <summary>Turns packages into images. A project is named by its short name, such as webshop-api.</summary>
public sealed class ProjectCalls
{
    // The end of the log says what went wrong. More would hide that in the output of a pipeline.
    private const int LastLines = 20;
    // Packboat refuses more without reading it, and that looks like a broken connection here.
    private const int LargestPackage = 32 * 1024 * 1024;
    private readonly Connection connection;
    internal ProjectCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the projects and the newest image of each.</summary>
    public Task<Result<Project[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<Project[]>("projects", ct);

    /// <summary>Makes a project, or changes what you send. When nothing changed, nothing happens.</summary>
    public Task<Result<ProjectSettings>> SaveAsync(SaveProject project, CancellationToken ct = default) => connection.SendAsync<ProjectSettings>(HttpMethod.Post, "projects", project, ct);

    /// <summary>Shows how a project makes its images.</summary>
    public Task<Result<ProjectSettings>> GetSettingsAsync(string project, CancellationToken ct = default) => connection.GetAsync<ProjectSettings>(Address(project) + "/settings", ct);

    /// <summary>Lets the project build by itself when its feed has a new version of a package.</summary>
    public Task<Result<AutomaticBuilds>> BuildAutomaticallyAsync(string project, SaveAutomaticBuilds builds, CancellationToken ct = default) =>
        connection.SendAsync<AutomaticBuilds>(HttpMethod.Put, Address(project) + "/automatic-builds", builds, ct);

    /// <summary>Stops the automatic builds of a project.</summary>
    /// <param name="project">The short name of the project.</param>
    /// <param name="basedOn">The revision that you looked at. Packboat then refuses when somebody else changed this in the meantime.</param>
    /// <param name="ct">Stops the call.</param>
    public Task<Result<Nothing>> StopBuildingAutomaticallyAsync(string project, int? basedOn = null, CancellationToken ct = default) =>
        connection.SendAsync<Nothing>(HttpMethod.Delete, $"{Address(project)}/automatic-builds{(basedOn is null ? "" : $"?basedOn={basedOn}")}", null, ct);

    /// <summary>Lists the images that a project published, and shows which one has the tag stable.</summary>
    public Task<Result<ProjectReleases>> GetReleasesAsync(string project, CancellationToken ct = default) => connection.GetAsync<ProjectReleases>(Address(project) + "/releases", ct);

    /// <summary>Gives an image the tag stable, and waits until the registry has it. The key also needs projects:read, to follow it.</summary>
    /// <param name="project">The short name of the project.</param>
    /// <param name="image">The digest of an image that this project published, and what was stable when you looked.</param>
    /// <param name="ct">Stops waiting. The change goes on.</param>
    public Task<Result<StableChange>> MakeStableAsync(string project, MakeStable image, CancellationToken ct = default) => StartMakeStableAsync(project, image, ct)
        .Then(started => connection.FollowAsync<StableChange>($"{Address(project)}/stable/{started.Id}", row => row.CompletedAt is null, ct))
        .Then(change => Task.FromResult(change.Status == ChangeStatus.Succeeded ? new Success<StableChange>(change)
            : (Result<StableChange>)new Failure<StableChange>(new("change-failed", change.Error ?? "The registry didn't take the tag, and Packboat doesn't know why."))));

    /// <summary>Starts to give an image the tag stable, and doesn't wait. Follow it with <see cref="GetReleasesAsync"/>.</summary>
    public Task<Result<StableChange>> StartMakeStableAsync(string project, MakeStable image, CancellationToken ct = default) =>
        connection.SendAsync<StableChange>(HttpMethod.Post, Address(project) + "/stable", image, ct);

    /// <summary>Lists who maintains a project.</summary>
    public Task<Result<Maintainer[]>> ListMaintainersAsync(string project, CancellationToken ct = default) => connection.GetAsync<Maintainer[]>(Address(project) + "/maintainers", ct);

    /// <summary>Lets a member maintain a project. Members and their IDs are in <see cref="MemberCalls.ListAsync"/>.</summary>
    public Task<Result<Nothing>> AddMaintainerAsync(string project, Guid member, CancellationToken ct = default) =>
        connection.SendAsync<Nothing>(HttpMethod.Put, $"{Address(project)}/maintainers/{member}", null, ct);

    /// <summary>Takes that away again.</summary>
    public Task<Result<Nothing>> RemoveMaintainerAsync(string project, Guid member, CancellationToken ct = default) =>
        connection.SendAsync<Nothing>(HttpMethod.Delete, $"{Address(project)}/maintainers/{member}", null, ct);

    /// <summary>Adds a package to a project, so a build can use it. Sending the same file again changes nothing.</summary>
    /// <param name="project">The short name of the project.</param>
    /// <param name="file">Where the .nupkg file is, such as artifacts/Webshop.Api.2.4.0.nupkg.</param>
    /// <param name="ct">Stops the call.</param>
    public async Task<Result<ProjectPackage>> UploadPackageAsync(string project, string file, CancellationToken ct = default)
    {
        if (!File.Exists(file)) return new Failure<ProjectPackage>(new("no-file", $"There is no file {file}."));
        if (new FileInfo(file).Length > LargestPackage) return new Failure<ProjectPackage>(new("invalid-package", $"{file} is larger than 32 MiB, which is the most that Packboat takes."));
        using var content = new ByteArrayContent(await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false));
        content.Headers.ContentType = new("application/octet-stream");
        return await connection.SendAsync<ProjectPackage>(HttpMethod.Post, Address(project) + "/packages", content, ct).ConfigureAwait(false);
    }

    /// <summary>Builds an image with other versions of packages, publishes it, and waits until that is done. The key also needs projects:read, to follow it.</summary>
    /// <param name="project">The short name of the project.</param>
    /// <param name="packages">Versions by package ID. Other packages stay as they are in the newest published image. Without any, the same packages are built again, on the newest base image.</param>
    /// <param name="ct">Stops waiting. The build goes on.</param>
    public Task<Result<PublishedBuild>> BuildAsync(string project, Dictionary<string, string>? packages = null, CancellationToken ct = default) => StartBuildAsync(project, packages, ct)
        .Then(started => connection.FollowAsync<Build>($"{Address(project)}/builds/{started.Id}", row => row.CompletedAt is null, ct))
        .Then(async build => build is { Status: BuildStatus.Succeeded, Image: { } image } ? new Success<PublishedBuild>(new(build.Id, image, build.Packages, build.OtherChanges))
            : (Result<PublishedBuild>)new Failure<PublishedBuild>(new("build-failed", $"{build.Error ?? "The build failed, and Packboat doesn't know why."}{await EndOfLogAsync(project, build.Id, ct).ConfigureAwait(false)}")));

    /// <summary>Starts a build and doesn't wait. Follow it with <see cref="GetBuildAsync"/>.</summary>
    public Task<Result<Build>> StartBuildAsync(string project, Dictionary<string, string>? packages = null, CancellationToken ct = default) =>
        connection.SendAsync<Build>(HttpMethod.Post, Address(project) + "/builds", new StartBuild(packages), ct);

    /// <summary>Lists the last builds that programs started, newest first.</summary>
    public Task<Result<Build[]>> ListBuildsAsync(string project, CancellationToken ct = default) => connection.GetAsync<Build[]>(Address(project) + "/builds", ct);

    /// <summary>Shows how far a build is.</summary>
    public Task<Result<Build>> GetBuildAsync(string project, Guid build, CancellationToken ct = default) => connection.GetAsync<Build>($"{Address(project)}/builds/{build}", ct);

    /// <summary>Shows the log of a build.</summary>
    public Task<Result<string>> GetBuildLogAsync(string project, Guid build, CancellationToken ct = default) => connection.GetTextAsync($"{Address(project)}/builds/{build}/log", ct);

    private async Task<string> EndOfLogAsync(string project, Guid build, CancellationToken ct)
    {
        // The build failed whether or not its log can be read.
        try
        {
            var log = await GetBuildLogAsync(project, build, ct).Match(text => text, _ => "").ConfigureAwait(false);
            return string.Concat(log.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(LastLines).Select(line => "\n  " + line));
        }
        catch (Exception error) when (error is HttpRequestException or PackboatException) { return ""; }
    }

    private static string Address(string project) => "projects/" + Connection.Part(project);
}

/// <summary>An image that was just built and published.</summary>
/// <param name="Id">The build.</param>
/// <param name="Image">The image, with its digest. An application can use it from now on.</param>
/// <param name="Packages">The packages of the project in this image.</param>
/// <param name="OtherChanges">Packages that changed along, because the ones of the project need them.</param>
public sealed record PublishedBuild(Guid Id, string Image, ProjectPackage[] Packages, PackageChange[] OtherChanges);
