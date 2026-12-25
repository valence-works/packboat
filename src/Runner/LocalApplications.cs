using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

// Local, disposable deployments. No build workspace, package source or Docker tag is an input.
internal static partial class LocalApplications
{
    private sealed record Profile(string Preset, string Revision, Target[] Targets, string? Requirements = null,
        string? Image = null, string[]? RequiredSettings = null, string? ConnectionVariable = null);
    private sealed record Target(string Id, int Port, string Readiness, Dictionary<string, string> Environment);
    private sealed record Instance(string Id, string Container, string Url, string State, ReleaseDatabase.Selection? Binding, string Started);
    private const string Owner = "packboat.application";
    private static readonly SemaphoreSlim Changes = new(1, 1);
    private static readonly HttpClient Probe = new(new SocketsHttpHandler
        { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };

    internal static void Map(RouteGroupBuilder group, IConfiguration config, string registry) =>
        group.MapPost("/application", async (Guid org, Guid project, LocalApplicationRequest input, ArtifactPaths paths, CancellationToken ct) =>
        {
            var mutation = input.Command.Action is "setup" or "deploy" or "remove" or "apply-change" or "recover";
            if (mutation && !await Changes.WaitAsync(0, ct)) return Results.Ok(new { error = "A deployment is in progress. Refresh status shortly." });
            try
            {
                var scope = $"{org:N}.{project:N}.{input.BuildId:N}";
                var root = config["Runner:PresetRoot"];
                ReleaseDatabase? database = null;
                if (input.Requirements is not null)
                {
                    root = Path.Combine(paths.Project(org, project), "application-bindings", input.BuildId.ToString("N"));
                    var installed = ReleaseDatabase.Installed(org, root, config["Runner:Token"]!);
                    if (input.Command.Action is "placements" or "review-setup" or "setup")
                        return await EnvironmentsAsync(org, scope, config, registry, input, root, installed, ct);
                    database = input.Command.Placement is { } id
                        ? installed.SingleOrDefault(d => d.Placement.Id == id)
                        : installed.Length == 1 || input.Command.Action == "status" ? installed.FirstOrDefault() : null;
                    if (database is null) return Results.Ok(new { error = "Choose an installed environment for this release." });
                    if (!database.Primary) scope += "." + database.Placement.Id.ToString("N");
                }
                else if (input.Command.Placement is not null || input.Command.Action == "placements")
                    return Results.Ok(new { error = "This release has no configured environments." });
                if (string.IsNullOrEmpty(root) && input.Command.Action is not "remove") return Results.NotFound();
                return await RunAsync(scope, input, registry, root ?? "", database, ct);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or KeyNotFoundException
                or ArgumentException or SocketException or InvalidDataException)
            {
                return Results.Ok(new { error = "Could not verify local Docker or the installed settings. Refresh status before retrying." });
            }
            finally { if (mutation) Changes.Release(); }
        });

    private static async Task<IResult> RunAsync(string scope, LocalApplicationRequest input, string registry, string root, ReleaseDatabase? database, CancellationToken ct)
    {
        var command = input.Command;
        var platform = await DockerCli.PlatformAsync(ct);
        var owned = await InspectAsync(scope, input, ct);
        var saved = database is null ? null : ReadSwitch(database);
        var instances = saved is null ? owned : [owned.Single(i => i.Container == saved.Active.Container)];
        var previous = saved?.Previous is null ? null : owned.Single(i => i.Container == saved.Previous.Container);
        string Change() => Hash(PortalJson.Encode(new { scope, command.Reference, placement = database?.Placement,
            saved, ids = owned.OrderBy(i => i.Container).Select(i => new { i.Container, i.Started }) }));
        if (saved?.Attempt is not null)
        {
            if (command.Action == "status") return Results.Ok(new { instances, change = Change(), recovery = true });
            if (command.Action != "recover" || command.Approval != Change())
                return Results.Ok(new { error = "An interrupted change needs recovery. Refresh status." });
            return await RecoverAsync(scope, input, database!, saved);
        }
        if (database is not null && (owned.Length > (previous is null ? 1 : 2) || previous is { State: not "Stopped" }))
            return Results.Ok(new { error = "Unexpected deployment containers. Check local Docker before continuing." });
        if (command.Action == "status") return Results.Ok(new { instances, change = Change(),
            databases = database?.Options().Where(d => d.Id != instances.FirstOrDefault()?.Binding?.Id &&
                (previous is null || previous.Binding?.Id == d.Id)).ToArray(),
            previous = previous?.Binding, message = saved?.Message });
        if (command.Action == "remove")
        {
            if (command.Approval != Change()) return Results.Ok(new { error = "The running deployment changed. Refresh status." });
            if (previous is not null)
                await DockerCli.RequireAsync(["container", "rm", "-v", previous.Container], "Could not remove retained container.", ct);
            if (database is not null) File.Delete(SwitchFile(database));
            foreach (var item in instances.Reverse())
                await DockerCli.RequireAsync(["container", "rm", "-f", "-v", item.Container], "Could not remove container.", ct);
            return Results.Ok(new { instances = Array.Empty<Instance>() });
        }
        var switching = command.Action is "review-change" or "apply-change";
        if (switching)
        {
            if (database is null || command.Placement != database.Placement.Id ||
                instances is not [{ State: "Ready", Binding: { } active }] || command.Database is null ||
                command.Database == active.Id || previous is not null && previous.Binding?.Id != command.Database)
                return Results.Ok(new { error = "Choose a different approved database for a ready deployment." });
        }
        else if (command.Action is not ("review" or "deploy")) return Results.BadRequest();
        else if (instances.Length > 0)
        {
            if (database is not null && instances.Any(i => i.Binding?.Id != command.Database))
                return Results.Ok(new { error = "This environment already has a deployment. Refresh status." });
            return Results.Ok(new { instances, change = Change() });
        }
        var path = Path.Combine(root, "local-deployment.json");
        if (!File.Exists(path)) return Results.Ok(new { error = "Install a local deployment profile for this application first." });
        var settings = await File.ReadAllTextAsync(path, ct);
        var profile = PortalJson.Decode<Profile>(settings);
        var images = input.Images.ToDictionary(i => i.Id);
        if (profile.Preset != input.Preset || profile.Revision != input.Revision || images.Count == 0 ||
            !profile.Targets.Select(t => t.Id).Order().SequenceEqual(images.Keys.Order()) ||
            profile.Targets.Any(t => t.Port is < 1 or > 65535 || !t.Readiness.StartsWith('/') ||
                !WorkspaceAddresses.IsRepository(t.Id) || t.Id.Contains('/')) ||
            images.Values.Any(i => i.Platform != platform || !Pinned(i.Reference, registry)) || !Pinned(command.Reference, registry))
            return Results.Ok(new { error = "The release does not match the local profile, registry or Docker platform." });
        ReleaseDatabase.Resolution? binding = null;
        if (database is not null)
        {
            if (profile.Requirements != input.Requirements!.Digest || profile.RequiredSettings is null ||
                string.IsNullOrEmpty(profile.ConnectionVariable) || profile.ConnectionVariable.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '_') ||
                profile.Targets.Single().Environment.ContainsKey(profile.ConnectionVariable) || profile.RequiredSettings.Contains(profile.ConnectionVariable) ||
                input.Images.Single().Reference.Split('@')[1] != profile.Image)
                return Results.Ok(new { error = "This release does not match the approved database profile." });
            if (switching)
                return await SwitchAsync(scope, input, database, profile, path, settings, images, instances.Single(),
                    previous, saved, Change(), ct);
            binding = await database.ResolveAsync(input, "sha256:" + Hash(settings), profile.RequiredSettings, profile.ConnectionVariable, false, ct);
            if (binding is null) return Results.Ok(new { error = "Choose an approved, empty PostgreSQL database for this deployment." });
        }
        else if (command.Database is not null || profile.Requirements is not null)
            return Results.Ok(new { error = "The database selection does not match the release." });
        var approval = Hash(PortalJson.Encode(new { scope, command.Reference, input.ProjectRevision, input.Images, platform,
            settings, binding = binding?.Fingerprint }));
        if (command.Action == "review") return Results.Ok(new { approval, platform, instances, binding = binding?.Selection });
        if (command.Approval != approval) return Results.Ok(new { error = "Deployment settings changed. Review the release again." });

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var attempt = Guid.NewGuid().ToString("N");
        try
        {
            foreach (var image in input.Images)
                await DockerCli.RequireAsync(["image", "pull", image.Reference], "Could not pull a pinned image.", deadline.Token);
            if (database is not null)
            {
                var confirmed = await database.ResolveAsync(input, "sha256:" + Hash(settings), profile.RequiredSettings!, profile.ConnectionVariable!, true, deadline.Token);
                if (confirmed is null || confirmed.Fingerprint != binding!.Fingerprint ||
                    await File.ReadAllTextAsync(path, deadline.Token) != settings)
                    return Results.Ok(new { error = "The database or local settings changed. Review again." });
                binding = confirmed;
            }
            await StartAsync(scope, attempt, profile.Targets, images, binding, deadline.Token);
            do
            {
                owned = instances = await InspectAsync(scope, input, deadline.Token);
                if (instances.Length == images.Count && instances.All(i => i.State == "Ready"))
                    return Results.Ok(new { instances, change = Change() });
                if (instances.Any(i => i.State == "Stopped")) break;
                await Task.Delay(750, deadline.Token);
            } while (!deadline.IsCancellationRequested);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or OperationCanceledException or SocketException
            or KeyNotFoundException or JsonException or InvalidDataException or System.ComponentModel.Win32Exception) { }

        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var created = await OwnedAsync(scope, attempt, cleanup.Token);
        if (created.Length > 0)
            await DockerCli.RequireAsync(["container", "rm", "-f", "-v", .. created], "Refresh the deployment to remove remaining containers.", cleanup.Token);
        return Results.Ok(new { error = "The images could not start and pass readiness together. This attempt was removed. Check the registry and local settings, then review again." });
    }

    private static bool Pinned(string image, string registry) =>
        image.Split('@') is [var path, var digest] && path.StartsWith(registry + "/", StringComparison.Ordinal) &&
        WorkspaceAddresses.IsRepository(path[(registry.Length + 1)..]) && ContainerRegistryReleases.IsDigest(digest);

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static async Task StartAsync(string scope, string attempt, Target[] targets,
        Dictionary<string, LocalApplicationImage> images, ReleaseDatabase.Resolution? binding, CancellationToken ct, int? reusePort = null)
    {
        // Reserve browser origins together so even the first target can allow a later target's origin.
        var ports = new Dictionary<string, TcpListener>();
        var urls = new Dictionary<string, string>();
        try
        {
            foreach (var target in targets)
            {
                if (reusePort is { } reserved)
                {
                    urls["{url:" + target.Id + "}"] = $"http://127.0.0.1:{reserved}";
                    continue;
                }
                var socket = ports[target.Id] = new TcpListener(IPAddress.Loopback, 0);
                socket.Start();
                urls["{url:" + target.Id + "}"] = "http://" + socket.LocalEndpoint;
            }
            foreach (var target in targets)
            {
                var port = new Uri(urls["{url:" + target.Id + "}"]).Port;
                List<string> args = ["container", "create", "--pull", "never",
                    "--label", $"{Owner}={scope}", "--label", $"packboat.attempt={attempt}",
                    "--label", $"packboat.target={target.Id}", "--label", $"packboat.probe={target.Readiness}",
                    "--publish", $"127.0.0.1:{port}:{target.Port}"];
                var environment = target.Environment.Select(pair =>
                {
                    if (pair.Key.IndexOfAny(['=', '\r', '\n']) >= 0 || pair.Value.IndexOfAny(['\r', '\n']) >= 0)
                        throw new InvalidDataException();
                    var value = pair.Value.StartsWith("{url:") || pair.Value.StartsWith("{internal:") ? urls[pair.Value] : pair.Value;
                    return pair.Key + "=" + value;
                });
                if (binding is not null)
                {
                    args.AddRange(["--label", "packboat.binding=" + PortalJson.Encode(binding.Selection)]);
                    environment = environment.Concat(binding.Inputs.Environment);
                }
                ports.GetValueOrDefault(target.Id)?.Stop();
                var created = await DockerCli.CreateWithEnvironmentAsync(args, images[target.Id].Reference, "bridge", environment, ct);
                var id = created.Out.Trim();
                // Docker only publishes the loopback port on a non-internal network.
                if (binding is not null)
                    await DockerCli.RequireAsync(["network", "connect", binding.Inputs.NetworkId!, id], "Could not attach the database network.", ct);
                await DockerCli.RequireAsync(["container", "start", id], "Could not start target.", ct);
                var address = await DockerCli.RequireAsync(["container", "inspect", "--format",
                    "{{.NetworkSettings.Networks.bridge.IPAddress}}", id], "Could not identify target.", ct);
                urls["{internal:" + target.Id + "}"] = $"http://{address.Out.Trim()}:{target.Port}";
            }
        }
        finally { foreach (var socket in ports.Values) socket.Stop(); }
    }

    private static async Task<string[]> OwnedAsync(string scope, string? attempt, CancellationToken ct)
    {
        List<string> args = ["container", "ls", "-aq", "--no-trunc", "--filter", $"label={Owner}={scope}"];
        if (attempt is not null) args.AddRange(["--filter", $"label=packboat.attempt={attempt}"]);
        var result = await DockerCli.RequireAsync(args.ToArray(), "Could not list deployment.", ct);
        return result.Out.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task<Instance[]> InspectAsync(string scope, LocalApplicationRequest input, CancellationToken ct)
    {
        var result = new List<Instance>();
        foreach (var id in await OwnedAsync(scope, null, ct))
        {
            var json = await DockerCli.RequireAsync(["container", "inspect", id], "Could not inspect deployment.", ct);
            using var doc = JsonDocument.Parse(json.Out);
            var container = doc.RootElement[0];
            var config = container.GetProperty("Config");
            var labels = config.GetProperty("Labels");
            var name = labels.GetProperty("packboat.target").GetString()!;
            var image = input.Images.Single(i => i.Id == name);
            if (labels.GetProperty(Owner).GetString() != scope || config.GetProperty("Image").GetString() != image.Reference ||
                container.TryGetProperty("ImageManifestDescriptor", out var manifest) && manifest.ValueKind == JsonValueKind.Object &&
                manifest.GetProperty("digest").GetString() != image.Reference.Split('@')[1]) throw new InvalidDataException();
            var binding = container.GetProperty("HostConfig").GetProperty("PortBindings").EnumerateObject().Single().Value[0];
            if (binding.GetProperty("HostIp").GetString() != "127.0.0.1") throw new InvalidDataException();
            var url = "http://127.0.0.1:" + int.Parse(binding.GetProperty("HostPort").GetString()!);
            var path = labels.GetProperty("packboat.probe").GetString();
            if (path is null || !path.StartsWith('/')) throw new InvalidDataException();
            var state = "Stopped";
            if (container.GetProperty("State").GetProperty("Running").GetBoolean())
            {
                state = "Not ready";
                try
                {
                    using var response = await Probe.GetAsync(url + path,
                        HttpCompletionOption.ResponseHeadersRead, ct);
                    if (response.IsSuccessStatusCode) state = "Ready";
                }
                catch (HttpRequestException) { }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }
            }
            var selection = labels.TryGetProperty("packboat.binding", out var value)
                ? PortalJson.Decode<ReleaseDatabase.Selection>(value.GetString()!) : null;
            result.Add(new(name, id, url + path, state, selection, container.GetProperty("State").GetProperty("StartedAt").GetString()!));
        }
        return result.OrderBy(i => i.Id, StringComparer.Ordinal).ToArray();
    }
}
