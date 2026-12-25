using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalBerths(ArtifactPaths paths, string registry, IConfiguration configuration, IHostApplicationLifetime lifetime, ILogger<LocalBerths> logger, IEnumerable<IResourceProvider> providers, IEnvironmentSecretStore secrets)
{
    private readonly WorkbenchProjectionAuthority workbench = new(configuration);

    public Task<ProjectionReview> ReviewWorkbenchAsync(Guid org, Guid slot, ProjectionReviewRequest request, CancellationToken ct) =>
        workbench.ReviewAsync(org, slot, request, ct);

    private readonly ConcurrentDictionary<(Guid, Guid, string?), Berth> berths = new();

    public async Task<TemplateTarget> TargetAsync(Guid org, Guid slot, DeploymentTemplate template, CancellationToken ct)
    {
        var target = slot == Guid.Empty ? null : await LocalMonitoring.TargetAsync(org, ct);
        return new(target?.Platform ?? await PlatformAsync(ct), await new ClaimedVolume(paths, template, slot).ObserveAsync(org, ct),
            template.ContractDigest, target?.Id);
    }

    public bool Accepts(Guid organization, Guid project, BerthRequest request)
    {
        if (request.Launch.Source?.Container is { } settings
            ? !settings.IsValid() || !settings.Matches(request.Variables)
            : request.Variables is not null) return false;
        if (request.Launch.Source is { } source)
            return project == (source.Template?.Placement?.SlotId ?? Guid.Empty) && request.Image == source.Image + "@" + source.Digest &&
                (source.Template is null ? OciSources.For(organization, registry, configuration).Any(source.Matches) : DeploymentTemplates.ForLaunch(organization, request.Launch) is not null);
        if (project == Guid.Empty || request.PullToken is not null) return false;
        var image = request.Image;
        if (!Uri.TryCreate($"http://{registry}", UriKind.Absolute, out var host) || !host.IsLoopback || host.Authority != registry)
            return false;
        var prefix = registry + "/";
        if (image is null || !image.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var separator = image.IndexOf('@', prefix.Length);
        return separator > prefix.Length && WorkspaceAddresses.IsRepository(image[prefix.Length..separator]) &&
            ContainerRegistryReleases.IsDigest(image[(separator + 1)..]);
    }

    public static async Task<string> PlatformAsync(CancellationToken ct)
    {
        await LocalEndpointAsync(ct);
        return (await RequireAsync(["version", "--format", "{{.Server.Os}}/{{.Server.Arch}}"], "Could not inspect the Docker platform.", ct)).Out.Trim();
    }

    private static async Task<string> LocalEndpointAsync(CancellationToken ct)
    {
        var host = Environment.GetEnvironmentVariable("DOCKER_HOST");
        if (string.IsNullOrEmpty(host) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_CONTEXT")))
            host = (await RequireAsync(["context", "inspect", "--format", "{{.Endpoints.docker.Host}}"], "Could not inspect the Docker context.", ct)).Out.Trim();
        if (!(host.StartsWith("unix:///", StringComparison.Ordinal) || host.StartsWith("npipe:////./pipe/", StringComparison.Ordinal) ||
            Uri.TryCreate(host, UriKind.Absolute, out var address) && address.Scheme == "tcp" && address.IsLoopback))
            throw new InvalidOperationException("External workloads require a local Docker endpoint.");
        return host;
    }

    public async Task<BerthRun?> ReadAsync(Guid org, Guid project, CancellationToken ct, bool probeReadiness = true, string? serviceName = null)
    {
        var berth = Get(org, project, serviceName);
        await berth.Gate.WaitAsync(ct);
        try { return await ReadAsync(berth, ct, probeReadiness); }
        finally { berth.Gate.Release(); }
    }

    public Task<BerthLaunchRecord?> FindLaunchAsync(Guid org, Guid project, Guid launch, CancellationToken ct, string? serviceName = null) =>
        ReadJournalAsync(org, project, serviceName, berth => berth.FindLaunch(launch), ct);

    public Task<List<BerthLaunchRecord>> RecentLaunchesAsync(Guid org, Guid project, CancellationToken ct, string? serviceName = null) =>
        ReadJournalAsync(org, project, serviceName, berth => berth.RecentLaunches(), ct);

    // Take the same placement lock as LaunchAsync so a reader sees the journal before or
    // after a handover. Background observations replace the current file atomically.
    private async Task<T> ReadJournalAsync<T>(Guid org, Guid project, string? serviceName, Func<Berth, T> read, CancellationToken ct)
    {
        var berth = Get(org, project, serviceName);
        await berth.Gate.WaitAsync(ct);
        try { return read(berth); }
        finally { berth.Gate.Release(); }
    }

    public async Task<BerthRun?> LaunchAsync(Guid org, Guid project, BerthRequest request, CancellationToken ct)
    {
        if (request.Launch.Source?.Container is not { } settings)
            return await AdmitAsync(org, project, request, null, ct);
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (applicationJobs.TryGetValue(org, out var job) && job.Members.Any(m => m.Service == settings.ServiceName ||
                settings.Dependency?.All().Any(d => d.Name == m.Service) == true || settings.Volume is { } requested && requested.Name == m.Launch.Source!.Container!.Volume?.Name)) return null;
            if (settings.Dependency is { } dependency && Groups(org).SelectMany(g => g.Application.Members)
                .Any(m => m.ResourceKind is not null && dependency.All().Any(d => m.Launch.Id == d.LaunchId))) return null;
            if (InUse(org, settings.Volume?.Name, settings.ServiceName) || !await AvailableAsync(org, settings.Dependency, ct)) return null;
            return await AdmitAsync(org, project, request, settings.ServiceName, ct);
        }
        finally { gate.Release(); }
    }

    private async Task<BerthRun?> AdmitAsync(Guid org, Guid project, BerthRequest request, string? serviceName, CancellationToken ct, ContainerApplication? app = null)
    {
        var berth = Get(org, project, serviceName);
        await berth.Gate.WaitAsync(ct);
        try
        {
            var previous = await ReadAsync(berth, ct);
            if (previous?.Launch.Id == request.Launch.Id)
                return previous.Launch == request.Launch && previous.Image == request.Image ? previous : null;
            if (berth.Active || previous?.ContainerId is not null || berth.WasSuperseded(request.Launch.Id)) return null;

            var settings = request.Launch.Source?.Container;
            var volume = settings?.Volume;
            var data = volume is null ? null : ClaimedVolume.ForContainer(paths, volume.Name, environmentId);
            if (data is not null && volume is not null)
            {
                var storage = await data.ObserveAsync(org, ct);
                if (storage.State != volume.State || storage.VolumeId is { } id && id != volume.Id) return null;
            }
            var binding = request.Launch.Source?.Template;
            var template = DeploymentTemplates.ForLaunch(org, request.Launch);
            var volumes = template is null ? null : new ClaimedVolume(paths, template, project);
            if (binding is not null)
            {
                if (template is null) return null;
                var target = await TargetAsync(org, project, template, ct);
                if (target.Platform != template.Definition.Artifact.Platform || target.Storage.State != binding.StorageState ||
                    target.Engine != binding.Placement?.Engine ||
                    target.Storage.VolumeId is { } existing && existing != binding.VolumeId) return null;
            }

            if (binding?.EnvironmentProjection is { } projection)
            {
                var current = await workbench.ReviewAsync(org, project, new(projection.Layout, binding.Placement!), ct);
                if (current.Projection != projection || current.Target != binding.ProjectionTarget) return null;
            }

            // Keep historical request keys when another launch takes over this placement.
            if (previous is not null) berth.Archive(previous);
            var run = new BerthRun(request.Launch, request.Image, "Pulling", ContainerName: berth.Name(request.Launch));
            StartOperation(berth, run, async deadline =>
            {
                if (run.Launch.Source is { } source)
                {
                    if (await PlatformAsync(deadline) != source.Platform) throw new InvalidOperationException("The Docker platform changed after review.");
                    await PullExternalAsync(run.Image, source.Registry, request.PullToken, deadline);
                }
                else await RequireAsync(["image", "pull", run.Image], "Could not pull the selected digest from the registry.", deadline);
                berth.Save(run with { Status = "Creating" });
                List<string> create = ["container", "create", "--name", run.ContainerName!,
                    "--label", $"io.packboat.launch={run.Launch.Id:D}", "--cap-drop", "ALL", "--security-opt", "no-new-privileges"];
                if (run.Launch.ContainerPort is { } port) create.AddRange(["--publish", $"127.0.0.1::{port}"]);
                if (binding is not null && volumes is not null && template is not null)
                {
                    if (binding.Placement is { } scope && (await LocalMonitoring.TargetAsync(org, deadline)).Id != scope.Engine)
                        throw new InvalidOperationException("The reviewed Docker target changed.");
                    await volumes.EnsureAsync(org, binding.VolumeId, binding.StorageState, binding.MountPath, run.Image, deadline);
                    create.AddRange(["--mount", $"type=volume,source={binding.VolumeName},target={binding.MountPath},volume-nocopy"]);
                    foreach (var (key, value) in template.Definition.Settings.Environment)
                        create.AddRange(["--env", $"{key}={value}"]);
                }
                if (settings is not null)
                {
                    if (settings.ServiceName is { } alias)
                    {
                        if (!await AvailableAsync(org, settings.Dependency, deadline))
                            throw new InvalidOperationException("The selected service changed. Review the connection again.");
                        var network = await ServiceNetworkAsync(org, deadline);
                        create.AddRange(["--network", network, "--network-alias", alias]);
                        if (environmentId.HasValue && app?.ResourceOnly == true)
                            create.AddRange(["--network-alias", ConnectionEndpoint.Alias(alias, run.Launch.Id)]);
                        if (environmentId is { } id) create.AddRange(["--label", $"io.packboat.environment={id:D}"]);
                    }
                    create.AddRange(["--restart", settings.Restart]);
                    if (settings.User is not null) create.AddRange(["--user", settings.User]);
                    if (volume is not null && data is not null)
                    {
                        await data.EnsureAsync(org, volume.Id, volume.State, volume.MountPath, run.Image, deadline);
                        create.AddRange(["--mount", $"type=volume,source={ContainerVolume.DockerName(org, volume.Name, environmentId)},target={volume.MountPath}"]);
                    }
                }
                using var delivery = app?.SecretLinks is { Length: >0 } ? await DeliveryAsync(org, deadline) : null;
                if (delivery is not null && Invalidated(Store(org), app!.SecretLinks, serviceName!))
                    throw new InvalidOperationException("A credential was revoked. Review a replacement in Shared secrets.");
                var created = request.Variables is { Length: > 0 } variables
                    ? await CreateWithEnvironmentAsync(create, run.Image, null, variables.Select(v => $"{v.Name}={v.Value}"), deadline)
                    : binding?.EnvironmentProjection is not null
                    ? await CreateWorkbenchAsync(org, project, run, template!, binding, create, deadline)
                    : await RequireAsync([..create, run.Image], "Could not create the container.", deadline);
                var starting = run with { Status = "Starting", ContainerId = created.Out.Trim() };
                berth.Save(starting);
                if (data is not null && volume is not null) await data.RequireRetainedAsync(org, volume.Id, deadline);
                if (binding is not null && volumes is not null) await volumes.RequireRetainedAsync(org, binding.VolumeId, deadline);
                if (binding?.EnvironmentProjection is not null)
                {
                    var materialized = await workbench.MaterializeAsync(org, project, binding, deadline);
                    var actual = await RequireAsync(["container", "inspect", "--format", "{{.ImageManifestDescriptor.Digest}}", starting.ContainerId!],
                        "Could not verify the Workbench manifest.", deadline);
                    if (actual.Out.Trim() != run.Launch.Source!.Digest)
                        throw new InvalidOperationException("Docker selected a different Workbench manifest.");
                    if (materialized.AuxiliarySqlite is { } auxiliary)
                    {
                        var seed = await WorkbenchSqlitePreparation.SeedAsync(starting.ContainerId!, auxiliary, binding.ProjectionTarget!.AuxiliarySqlite!, deadline);
                        starting = starting with { AuxiliarySqlite = seed };
                        berth.Save(starting);
                        await workbench.MaterializeAsync(org, project, binding, deadline);
                    }
                }
                await RequireAsync(["container", "start", starting.ContainerId!], "Could not start the container.", deadline);
                return await ReconcileAsync(berth, starting, deadline);
            });
            return run;
        }
        finally { berth.Gate.Release(); }
    }

    public async Task<BerthRun?> ChangeAsync(Guid org, Guid project, Guid launch, string command, CancellationToken ct, string? serviceName = null, bool fromGroup = false)
    {
        if (!fromGroup && serviceName is not null)
        {
            var gate = admissions.GetOrAdd(org, _ => new(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                if (applicationJobs.TryGetValue(org, out var job) && job.Members.Any(m => m.Service == serviceName) ||
                    command == "remove" && Groups(org).Any(g => g.Application.Members.Any(m => m.Service == serviceName && m.Launch.Id == launch)))
                    return null;
                return await ChangeAsync(org, project, launch, command, ct, serviceName, true);
            }
            finally { gate.Release(); }
        }
        var berth = Get(org, project, serviceName);
        await berth.Gate.WaitAsync(ct);
        try
        {
            var run = await ReadAsync(berth, ct);
            if (run?.Launch.Id != launch) return null;
            var phase = command switch { "stop" => "Stopping", "restart" => "Starting", "remove" => "Removing", _ => throw new ArgumentException(nameof(command)) };
            if (run.Status == phase || (command, run.Status) is ("stop", "Stopped") or ("restart", "Running") or ("remove", "Removed"))
                return run;
            if (berth.Active || run.ContainerId is not { } id) return null;

            var args = (command, run.Status) switch
            {
                ("stop", "Running" or "Restarting") => new[] { "container", "stop", id },
                ("restart", "Stopped" or "Exited" or "Created") => ["container", "start", id],
                ("remove", "Stopped" or "Exited" or "Created" or "Dead") => run.Launch.Source?.Container is null
                    ? ["container", "rm", id] : ["container", "rm", "--volumes", id],
                _ => null
            };
            if (args is null) return null;
            if (command == "restart" && run.Launch.Source?.Template is { EnvironmentProjection: { } projection } projected)
            {
                if (projected.ProjectionTarget is { DisposableBootstrap: true } ||
                    projected.ProjectionTarget?.AuxiliarySqlite is { } preparation && run.AuxiliarySqlite?.Preparation != preparation)
                    return null;
                var current = await workbench.ReviewAsync(org, project, new(projection.Layout, projected.Placement!), ct);
                if (current.Projection != projection || current.Target != projected.ProjectionTarget) return null;
            }
            var next = run with { Status = phase, Error = null, Readiness = null };
            StartOperation(berth, next, async deadline =>
            {
                if (command == "restart" && run.Launch.Source?.Container?.Volume is { } volume)
                    await ClaimedVolume.ForContainer(paths, volume.Name, environmentId).RequireRetainedAsync(org, volume.Id, deadline);
                if (command == "restart" && run.Launch.Source?.Template is { } binding)
                {
                    var template = DeploymentTemplates.ForLaunch(org, run.Launch) ?? throw new InvalidOperationException("The recorded deployment template is unavailable.");
                    if (binding.Placement is { } scope && (await LocalMonitoring.TargetAsync(org, deadline)).Id != scope.Engine)
                        throw new InvalidOperationException("The reviewed Docker target changed.");
                    await new ClaimedVolume(paths, template, project).RequireRetainedAsync(org, binding.VolumeId, deadline);
                    if (binding.EnvironmentProjection is { } projection)
                    {
                        await workbench.MaterializeAsync(org, project, binding, deadline);
                        var overlay = await File.ReadAllBytesAsync(WorkbenchOverlay(org, project, run.Launch.Id), deadline);
                        if (WorkbenchProjection.Sha256(overlay) != projection.OverlaySha256)
                            throw new InvalidOperationException("The reviewed Workbench shell settings changed.");
                    }
                }
                await RequireAsync(args, $"Could not {command} the container.", deadline);
                if (command == "remove" && run.Launch.Source?.Template?.EnvironmentProjection is not null)
                    File.Delete(WorkbenchOverlay(org, project, run.Launch.Id));
                return await ReconcileAsync(berth, next, deadline);
            });
            return next;
        }
        finally { berth.Gate.Release(); }
    }

    private string WorkbenchOverlay(Guid org, Guid slot, Guid launch) =>
        Path.Combine(paths.Project(org, slot), $"workbench-{launch:N}.shells.json");

    private async Task<DockerOutput> CreateWorkbenchAsync(Guid org, Guid slot, BerthRun run, DeploymentTemplate template,
        TemplateBinding binding, List<string> create, CancellationToken ct)
    {
        var inputs = await workbench.MaterializeAsync(org, slot, binding, ct);
        var overlay = WorkbenchOverlay(org, slot, run.Launch.Id);
        if (overlay.Contains(',') || overlay.Any(char.IsControl))
            throw new InvalidOperationException("The local artifact directory cannot be used for a Docker bind mount.");
        var bytes = WorkbenchProjection.Overlay(template.Definition.EnvironmentProjection!, binding.EnvironmentProjection!.Layout);
        await File.WriteAllBytesAsync(overlay, bytes, ct);

        create.AddRange(["--mount", $"type=bind,source={overlay},target={WorkbenchProjection.OverlayPath},readonly"]);
        return await CreateWithEnvironmentAsync(create, run.Image, inputs.NetworkId, inputs.Environment, ct);
    }

    internal static async Task<DockerOutput> CreateWithEnvironmentAsync(List<string> create, string image, string? networkId,
        IEnumerable<string> environment, CancellationToken ct)
    {
        var temporary = Directory.CreateTempSubdirectory("packboat-env-");
        try
        {
            var environmentPath = Path.Combine(temporary.FullName, "container.env");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            await using (var stream = new FileStream(environmentPath, options))
            await using (var writer = new StreamWriter(stream))
                foreach (var entry in environment)
                    await writer.WriteLineAsync(entry.AsMemory(), ct);

            if (networkId is not null) create.AddRange(["--network", networkId]);
            create.AddRange(["--env-file", environmentPath, image]);
            var created = await DockerAsync(create.ToArray(), ct);
            if (!created.Success) throw new InvalidOperationException("Could not create the reviewed container.");
            return created;
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    private void StartOperation(Berth berth, BerthRun run, Func<CancellationToken, Task<BerthRun>> action)
    {
        berth.Save(run);
        berth.Active = true;
        _ = ExecuteAsync(berth, run, action);
    }

    public async Task<BerthLog?> LogsAsync(Guid org, Guid project, Guid launch, CancellationToken ct, string? serviceName = null)
    {
        var berth = Get(org, project, serviceName);
        await berth.Gate.WaitAsync(ct);
        try
        {
            var run = berth.Read();
            if (run?.Launch.Id != launch || run.Status == "Removed") return null;
            var observed = await InspectAsync(berth, run, ct);
            if (observed?.ContainerId is not { } id) return null;
            if (run.Launch.Source?.Container?.Secrets.Length > 0)
                return new("Container output is hidden because this deployment uses secrets.");
            if (run.Launch.Source?.Template?.EnvironmentProjection is not null)
                return new("Use the reviewed deployment receipt and application readiness for this managed placement.");
            var output = await RequireAsync(["container", "logs", "--tail", "100", id], "Could not read the container logs.", ct);
            return new((output.Out + output.Error).TrimEnd());
        }
        finally { berth.Gate.Release(); }
    }

    private Berth Get(Guid org, Guid project, string? serviceName = null)
    {
        if (serviceName is not null && (project != Guid.Empty || !ContainerSettings.ValidService(serviceName)))
            throw new InvalidOperationException("Invalid service scope.");
        return berths.GetOrAdd((org, project, serviceName), key => new Berth(
            key.Item3 is null ? paths.Project(org, project) : Path.Combine(ServicesDirectory(org), key.Item3), org, project, environmentId));
    }

    private static async Task<BerthRun?> ReadAsync(Berth berth, CancellationToken ct, bool probeReadiness = true)
    {
        var run = berth.Read();
        if (run is null || run.Status == "Removed")
        {
            // An empty journal is insufficient evidence of an available execution target.
            await RequireAsync(["version", "--format", "{{.Server.Version}}"], "Could not read the local Docker runtime.", ct);
            return run;
        }
        if (berth.Active) return run;
        var observed = await ReconcileAsync(berth, run, ct, probeReadiness);
        if (probeReadiness && observed != run) berth.Save(observed);
        return observed;
    }

    private static async Task<BerthRun> ReconcileAsync(Berth berth, BerthRun run, CancellationToken ct, bool probeReadiness = true)
    {
        var observed = await InspectAsync(berth, run, ct, probeReadiness);
        if (observed is not null) return observed;
        return run with
        {
            Status = run.Status == "Removing" ? "Removed" : "Failed",
            ContainerId = null, HostPort = null, ExitCode = null, Health = null, Readiness = null, FinishedAt = null,
            Error = run.Status == "Removing" ? null : run.Error ?? "Docker has no container for this launch."
        };
    }

    private async Task ExecuteAsync(Berth berth, BerthRun run, Func<CancellationToken, Task<BerthRun>> action)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
        deadline.CancelAfter(TimeSpan.FromMinutes(3));
        BerthRun? outcome = null;
        Exception? failure = null;
        try { outcome = await action(deadline.Token); }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or
            OperationCanceledException or System.ComponentModel.Win32Exception or JsonException)
        { failure = error; }
        finally
        {
            // Readers and the next command must see the final journal and the idle placement together.
            await berth.Gate.WaitAsync();
            try { SaveOutcome(berth, run, outcome, failure); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { logger.LogError(error, "Could not persist the outcome of local berth operation {LaunchId}", run.Launch.Id); }
            finally
            {
                berth.Active = false;
                berth.Gate.Release();
            }
        }
    }

    private void SaveOutcome(Berth berth, BerthRun run, BerthRun? outcome, Exception? failure)
    {
        if (outcome is not null)
        {
            try { berth.Save(outcome); return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failure = error; }
        }
        if (failure is null) return;
        logger.LogWarning(failure, "Local berth operation {LaunchId} did not complete", run.Launch.Id);
        // Keep the latest container ID and intent when Docker or the terminal journal write fails.
        var latest = berth.Read() ?? run;
        berth.Save(latest with { Error = failure is OperationCanceledException ? "The Docker operation was interrupted." : failure.Message });
    }

    private static async Task<BerthRun?> InspectAsync(Berth berth, BerthRun run, CancellationToken ct, bool probeReadiness = true, Action<JsonElement>? reuseSettings = null)
    {
        var result = await DockerAsync(["container", "inspect", run.ContainerId ?? berth.Name(run.Launch)], ct);
        if (!result.Success)
        {
            if (result.Error.Contains("No such container", StringComparison.OrdinalIgnoreCase)) return null;
            throw new InvalidOperationException("Could not read the local Docker runtime.");
        }
        using var json = JsonDocument.Parse(result.Out);
        var container = json.RootElement[0];
        var config = container.GetProperty("Config");
        if (config.GetProperty("Image").GetString() != run.Image) return null;
        // A crash between create and journal persistence needs name lookup. New launches also
        // require their ownership label, so a Docker name collision cannot adopt another container.
        if (run.ContainerId is null && run.ContainerName is not null &&
            (!config.TryGetProperty("Labels", out var labels) || labels.ValueKind != JsonValueKind.Object ||
             !labels.TryGetProperty("io.packboat.launch", out var owner) || owner.GetString() != run.Launch.Id.ToString("D")))
            return null;
        reuseSettings?.Invoke(config);
        run = run with { ContainerId = container.GetProperty("Id").GetString(), ContainerName = container.GetProperty("Name").GetString()?.TrimStart('/') };
        var state = container.GetProperty("State");
        var status = state.GetProperty("Status").GetString();
        if (status == "running")
        {
            int? hostPort = null;
            if (container.GetProperty("NetworkSettings").GetProperty("Ports").TryGetProperty($"{run.Launch.ContainerPort}/tcp", out var ports) &&
                ports.ValueKind == JsonValueKind.Array)
                foreach (var binding in ports.EnumerateArray())
                    if (binding.GetProperty("HostIp").GetString() == "127.0.0.1" &&
                        int.TryParse(binding.GetProperty("HostPort").GetString(), CultureInfo.InvariantCulture, out var port))
                        hostPort = port;
            var health = state.TryGetProperty("Health", out var check) && check.ValueKind == JsonValueKind.Object
                ? check.GetProperty("Status").GetString() : null;
            string? readiness = null;
            if (probeReadiness && run.Launch.Source?.Template is not null)
            {
                var probe = DeploymentTemplates.ForLaunch(berth.Organization, run.Launch)?.Definition.Readiness;
                readiness = await TemplateReadiness.ObserveAsync(probe, hostPort, ct);
            }
            return run with { Status = "Running", HostPort = hostPort, ExitCode = null, Health = health, Readiness = readiness, FinishedAt = null };
        }
        if (status == "exited")
        {
            var finished = state.GetProperty("FinishedAt").GetString();
            var intentional = run.Status == "Stopping" || run.Status == "Stopped" && (run.FinishedAt is null || run.FinishedAt == finished);
            return run with { Status = intentional ? "Stopped" : "Exited", HostPort = null, Health = null, Readiness = null,
                ExitCode = state.GetProperty("ExitCode").GetInt32(), FinishedAt = finished };
        }

        var observed = status switch
        {
            "created" => "Created", "dead" => "Dead", "paused" => "Paused",
            "restarting" => "Restarting", "removing" => "Removing", _ => "Unknown"
        };
        return run with { Status = observed, HostPort = null, ExitCode = null, Health = null, Readiness = null, FinishedAt = null };
    }

    // External pulls use only a repository-scoped bearer, never ambient workstation credentials.
    // The owner-only directory and token live for one pull, outside all journals and logs.
    private static async Task PullExternalAsync(string image, string registry, string? bearer, CancellationToken ct)
    {
        var endpoint = await LocalEndpointAsync(ct);
        var directory = Directory.CreateTempSubdirectory("packboat-oci-");
        try
        {
            var key = registry == "docker.io" ? "https://index.docker.io/v1/" : registry;
            var auths = new Dictionary<string, object> { [key] = bearer is null ? new { } : new { registrytoken = bearer } };
            var file = Path.Combine(directory.FullName, "config.json");
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new { auths }), ct);
            await RequireAsync(["--config", directory.FullName, "--host", endpoint, "image", "pull", image], "Could not pull the reviewed digest from the registry.", ct);
        }
        finally { directory.Delete(recursive: true); }
    }

    internal static async Task<DockerOutput> RequireAsync(string[] args, string error, CancellationToken ct)
    {
        var output = await DockerAsync(args, ct);
        return output.Success ? output : throw new InvalidOperationException(error);
    }

    internal static async Task<DockerOutput> DockerAsync(string[] args, CancellationToken ct, Stream? input = null, Stream? output = null)
    {
        var startInfo = new ProcessStartInfo("docker")
        {
            UseShellExecute = false, RedirectStandardInput = input is not null,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        if (args[0] == "--config")
        {
            startInfo.Environment.Remove("DOCKER_AUTH_CONFIG");
            startInfo.Environment.Remove("DOCKER_CONTEXT");
        }
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start Docker.");
        using var cancellation = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        });
        // Inspect is structured JSON. Log output is bounded independently of a container's line length.
        var stdout = output is null
            ? args[1] == "logs" ? ReadTailAsync(process.StandardOutput, ct) : process.StandardOutput.ReadToEndAsync(ct)
            : null;
        var copyOut = output is null ? Task.CompletedTask : process.StandardOutput.BaseStream.CopyToAsync(output, ct);
        var stderr = ReadTailAsync(process.StandardError, ct);
        if (input is not null)
        {
            try { await input.CopyToAsync(process.StandardInput.BaseStream, ct); }
            finally { process.StandardInput.Close(); }
        }
        await process.WaitForExitAsync(ct);
        await copyOut;
        return new(process.ExitCode == 0, stdout is null ? "" : await stdout, await stderr);
    }

    private static async Task<string> ReadTailAsync(StreamReader stream, CancellationToken ct)
    {
        const int limit = 12_000;
        var result = new System.Text.StringBuilder();
        var buffer = new char[2048];
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(), ct)) != 0)
        {
            result.Append(buffer, 0, read);
            if (result.Length > limit) result.Remove(0, result.Length - limit);
        }
        return result.ToString();
    }

    internal sealed record DockerOutput(bool Success, string Out, string Error);

    private sealed class Berth(string directory, Guid org, Guid project, Guid? environment)
    {
        public Guid Organization => org;
        private readonly string file = Path.Combine(directory, "berth.json");
        private readonly string historyDirectory = Path.Combine(directory, "berth-history");
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool Active { get; set; }
        public string Name(BerthLaunch launch) => launch.Source?.Container?.ServiceName is { } name
            ? environment is { } id ? $"packboat-{org:N}-env-{id:N}-svc-{name}-{launch.Id:N}" :
                $"packboat-{org:N}-svc-{name}-{launch.Id:N}" : $"packboat-{org:N}-{project:N}-{launch.Id:N}";
        private string HistoryFile(Guid id) => Path.Combine(historyDirectory, $"{id:N}.json");
        public BerthRun? Read() => File.Exists(file) ? ReadFile(file) : null;

        private static BerthRun ReadFile(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return PortalJson.Decode<BerthRun>(reader.ReadToEnd());
        }

        public BerthLaunchRecord? FindLaunch(Guid id)
        {
            if (Read() is { } latest && latest.Launch.Id == id) return new(true, latest);
            var path = HistoryFile(id);
            return File.Exists(path) ? new(false, ReadFile(path)) : null;
        }

        public List<BerthLaunchRecord> RecentLaunches()
        {
            const int limit = 20;
            var records = new List<BerthLaunchRecord>(limit);
            var latest = Read();
            if (latest is not null) records.Add(new(true, latest));
            var history = new DirectoryInfo(historyDirectory);
            if (!history.Exists) return records;

            // Existing archive files are written when a later launch takes over. A runner
            // interrupted between archive and handover may still have the same current ID.
            var archives = history.EnumerateFiles("*.json")
                .Where(entry => Guid.TryParseExact(Path.GetFileNameWithoutExtension(entry.Name), "N", out var id) && id != latest?.Launch.Id)
                .OrderByDescending(entry => entry.LastWriteTimeUtc)
                .ThenBy(entry => entry.Name, StringComparer.Ordinal)
                .Take(limit - records.Count);
            foreach (var archive in archives) records.Add(new(false, ReadFile(archive.FullName)));
            return records;
        }

        public bool WasSuperseded(Guid id) => File.Exists(HistoryFile(id));
        public void Archive(BerthRun run) => Write(HistoryFile(run.Launch.Id), run);
        public void Save(BerthRun run) => Write(file, run);

        private static void Write(string file, BerthRun run)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temporary = file + ".tmp";
            File.WriteAllText(temporary, PortalJson.Encode(run));
            File.Move(temporary, file, overwrite: true);
        }
    }
}
