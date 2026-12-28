namespace Packboat.Client;

/// <summary>Defines, deploys and shows applications. An application and an environment are named by their short name, such as webshop and demo.</summary>
public sealed class ApplicationCalls
{
    private readonly Connection connection;
    internal ApplicationCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the applications and where they are deployed.</summary>
    public Task<Result<Application[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<Application[]>("applications", ct);

    /// <summary>Shows an application and where it is deployed.</summary>
    public Task<Result<Application>> GetAsync(string application, CancellationToken ct = default) => connection.GetAsync<Application>(Address(application), ct);

    /// <summary>Lists the saved versions of an application, newest first.</summary>
    public Task<Result<ApplicationVersion[]>> ListVersionsAsync(string application, CancellationToken ct = default) => connection.GetAsync<ApplicationVersion[]>(Address(application) + "/versions", ct);

    /// <summary>Shows a saved version as an application file.</summary>
    public Task<Result<ApplicationContent>> GetVersionAsync(string application, int version, CancellationToken ct = default) =>
        connection.GetAsync<ApplicationContent>($"{Address(application)}/versions/{version}", ct);

    /// <summary>Makes an application, or adds a version to it when something changed. You can run this again and again.</summary>
    /// <param name="application">The whole application.</param>
    /// <param name="name">The short name. Without one, Packboat looks for the application with the same title.</param>
    /// <param name="basedOn">The version that you edited. Packboat then refuses when somebody saved a newer one. 0 means that the application must not exist yet.</param>
    /// <param name="ct">Stops the call.</param>
    public Task<Result<SavedApplication>> SaveAsync(ApplicationDefinition application, string? name = null, int? basedOn = null, CancellationToken ct = default) =>
        SaveFileAsync(application.ToFile(), name, basedOn, ct);

    /// <summary>The same as <see cref="SaveAsync"/>, with an application file.</summary>
    /// <param name="file">The content of the file, in YAML or in JSON.</param>
    /// <param name="name">The short name. Without one, Packboat looks for the application with the same title.</param>
    /// <param name="basedOn">The version that you edited. Packboat then refuses when somebody saved a newer one. 0 means that the application must not exist yet.</param>
    /// <param name="ct">Stops the call.</param>
    public Task<Result<SavedApplication>> SaveFileAsync(string file, string? name = null, int? basedOn = null, CancellationToken ct = default) =>
        connection.SendAsync<SavedApplication>(HttpMethod.Post, "applications", new SaveApplication(file, name, basedOn), ct);

    /// <summary>Gives services another image, and keeps everything else. That adds a version when something changed.</summary>
    /// <param name="application">The short name of the application.</param>
    /// <param name="images">Images by service, such as the one that a build published.</param>
    /// <param name="ct">Stops the call.</param>
    public Task<Result<SavedApplication>> UseImagesAsync(string application, Dictionary<string, string> images, CancellationToken ct = default) =>
        connection.SendAsync<SavedApplication>(HttpMethod.Post, Address(application) + "/images", new UseImages(images), ct);

    /// <summary>Shows what an environment fills in for an application.</summary>
    public Task<Result<EnvironmentSettings>> GetSettingsAsync(string application, string environment, CancellationToken ct = default) =>
        connection.GetAsync<EnvironmentSettings>(Address(application, environment) + "/settings", ct);

    /// <summary>Replaces what an environment fills in for an application. It takes effect with the next deployment.</summary>
    /// <param name="application">The short name of the application.</param>
    /// <param name="environment">The short name of the environment.</param>
    /// <param name="file">The complete file of the environment, in YAML or in JSON. What it leaves out uses the default.</param>
    /// <param name="basedOn">The version that you edited. Packboat then refuses when somebody saved a newer one.</param>
    /// <param name="ct">Stops the call.</param>
    public Task<Result<SavedSettings>> SaveSettingsAsync(string application, string environment, string file, int? basedOn = null, CancellationToken ct = default) =>
        connection.SendAsync<SavedSettings>(HttpMethod.Put, Address(application, environment) + "/settings", new SaveEnvironmentSettings(file, basedOn), ct);

    /// <summary>Shows what runs of an application in an environment.</summary>
    public Task<Result<Deployment>> GetDeploymentAsync(string application, string environment, CancellationToken ct = default) =>
        connection.GetAsync<Deployment>(Address(application, environment), ct);

    /// <summary>Lists the last deployments, rollbacks and removals, newest first.</summary>
    public Task<Result<DeploymentChange[]>> ListChangesAsync(string application, string environment, CancellationToken ct = default) =>
        connection.GetAsync<DeploymentChange[]>(Address(application, environment) + "/changes", ct);

    /// <summary>Shows how far a change is.</summary>
    public Task<Result<DeploymentChange>> GetChangeAsync(string application, string environment, Guid change, CancellationToken ct = default) =>
        connection.GetAsync<DeploymentChange>($"{Address(application, environment)}/changes/{change}", ct);

    /// <summary>Shows what a deployment would do, and changes nothing.</summary>
    public Task<Result<PlannedDeployment>> CheckAsync(string application, string environment, DeployApplication? options = null, CancellationToken ct = default) =>
        connection.SendAsync<PlannedDeployment>(HttpMethod.Post, Address(application, environment) + "/check", options ?? new(), ct);

    /// <summary>Brings a version to an environment, and waits until it runs. The key also needs applications:read, to follow it.</summary>
    /// <param name="application">The short name of the application.</param>
    /// <param name="environment">The short name of the environment.</param>
    /// <param name="options">The version, the secrets and more. Without them, the newest version goes.</param>
    /// <param name="ct">Stops waiting. The deployment goes on.</param>
    /// <returns>How it runs right after that. When somebody removed it in between, that is the error not-deployed.</returns>
    public Task<Result<Deployment>> DeployAsync(string application, string environment, DeployApplication? options = null, CancellationToken ct = default) =>
        StartDeployAsync(application, environment, options, ct).Then(change => FollowAsync(application, environment, change, ct)).Then(_ => ArrivedAsync(application, environment, ct));

    /// <summary>Brings the version that you just saved to an environment, and waits until it runs. The key also needs applications:read, to follow it.</summary>
    /// <param name="version">What <see cref="SaveAsync"/> or <see cref="UseImagesAsync"/> gave.</param>
    /// <param name="environment">The short name of the environment.</param>
    /// <param name="options">The secrets and more.</param>
    /// <param name="ct">Stops waiting. The deployment goes on.</param>
    /// <returns>How it runs right after that. When somebody removed it in between, that is the error not-deployed.</returns>
    public Task<Result<Deployment>> DeployAsync(SavedApplication version, string environment, DeployApplication? options = null, CancellationToken ct = default) =>
        DeployAsync(version.Name, environment, (options ?? new()) with { Version = version.Version }, ct);

    /// <summary>Starts a deployment and doesn't wait. Follow it with <see cref="GetChangeAsync"/>.</summary>
    public Task<Result<DeploymentChange>> StartDeployAsync(string application, string environment, DeployApplication? options = null, CancellationToken ct = default) =>
        connection.SendAsync<DeploymentChange>(HttpMethod.Post, Address(application, environment) + "/deploy", options ?? new(), ct);

    /// <summary>Goes back to the deployment before, and waits until that runs.</summary>
    /// <param name="application">The short name of the application.</param>
    /// <param name="environment">The short name of the environment.</param>
    /// <param name="options">Send From with the change that you want to undo, and running this twice is safe.</param>
    /// <param name="ct">Stops waiting. The rollback goes on.</param>
    /// <returns>How it runs right after that. When somebody removed it in between, that is the error not-deployed.</returns>
    public Task<Result<Deployment>> RollBackAsync(string application, string environment, RollBackApplication? options = null, CancellationToken ct = default) =>
        StartRollBackAsync(application, environment, options, ct).Then(change => FollowAsync(application, environment, change, ct)).Then(_ => ArrivedAsync(application, environment, ct));

    /// <summary>Starts a rollback and doesn't wait. Follow it with <see cref="GetChangeAsync"/>.</summary>
    public Task<Result<DeploymentChange>> StartRollBackAsync(string application, string environment, RollBackApplication? options = null, CancellationToken ct = default) =>
        connection.SendAsync<DeploymentChange>(HttpMethod.Post, Address(application, environment) + "/rollback", options ?? new(), ct);

    /// <summary>Takes an application away from an environment, and waits until it is gone. Its versions, databases and kept folders stay.</summary>
    /// <param name="application">The short name of the application.</param>
    /// <param name="environment">The short name of the environment.</param>
    /// <param name="options">Whether to go on when somebody changed the application in Azure.</param>
    /// <param name="ct">Stops waiting. The removal goes on.</param>
    public Task<Result<DeploymentChange>> RemoveAsync(string application, string environment, RemoveApplication? options = null, CancellationToken ct = default) =>
        StartRemoveAsync(application, environment, options, ct).Then(change => FollowAsync(application, environment, change, ct));

    /// <summary>Starts a removal and doesn't wait. Follow it with <see cref="GetChangeAsync"/>.</summary>
    public Task<Result<DeploymentChange>> StartRemoveAsync(string application, string environment, RemoveApplication? options = null, CancellationToken ct = default) =>
        connection.SendAsync<DeploymentChange>(HttpMethod.Post, Address(application, environment) + "/remove", options ?? new(), ct);

    // The deployment is done, so a server that is away for a moment shouldn't make it look as if it failed.
    private Task<Result<Deployment>> ArrivedAsync(string application, string environment, CancellationToken ct) => connection.FollowAsync<Deployment>(Address(application, environment), _ => false, ct);

    private Task<Result<DeploymentChange>> FollowAsync(string application, string environment, DeploymentChange change, CancellationToken ct) =>
        connection.FollowAsync<DeploymentChange>($"{Address(application, environment)}/changes/{change.Id}", row => row.CompletedAt is null, ct)
            .Then(done => Task.FromResult<Result<DeploymentChange>>(done.Status == ChangeStatus.Succeeded ? new Success<DeploymentChange>(done) : new Failure<DeploymentChange>(Explain(done))));

    private static Error Explain(DeploymentChange change) => change.ChangedOutside.Length > 0
        ? new("changed-outside", $"Somebody changed {string.Join(" and ", change.ChangedOutside)} in Azure, outside Packboat. Nothing was changed. Use Replace to overwrite that.")
        : new(change.Kind switch { ChangeKind.Rollback => "rollback-failed", ChangeKind.Remove => "removal-failed", _ => "deployment-failed" }, change.Error ?? "It failed, and Packboat doesn't know why.");

    private static string Address(string application) => "applications/" + Connection.Part(application);
    private static string Address(string application, string environment) => $"{Address(application)}/environments/{Connection.Part(environment)}";
}
