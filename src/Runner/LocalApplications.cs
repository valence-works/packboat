using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nuplane.Portal.Persistence;
using static Nuplane.Portal.Runner.LocalBerths;

namespace Nuplane.Portal.Runner;

// Local, disposable deployments. No build workspace, package source or Docker tag is an input.
internal static class LocalApplications
{
    private sealed record Profile(string Preset, string Revision, Target[] Targets);
    private sealed record Target(string Id, int Port, string Readiness, Dictionary<string, string> Environment);
    private sealed record Instance(string Id, string Container, string Url, string State);
    private const string Owner = "packboat.application";
    private static readonly SemaphoreSlim Changes = new(1, 1);
    private static readonly HttpClient Probe = new(new SocketsHttpHandler
        { AllowAutoRedirect = false, UseCookies = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(2) };

    internal static void Map(RouteGroupBuilder group, IConfiguration config, string registry) =>
        group.MapPost("/application", async (Guid org, Guid project, LocalApplicationRequest input, CancellationToken ct) =>
        {
            if (config["Runner:PresetRoot"] is not { Length: > 0 } root) return Results.NotFound();
            var mutation = input.Command.Action is "deploy" or "remove";
            if (mutation && !await Changes.WaitAsync(0, ct)) return Results.Ok(new { error = "A deployment is in progress. Refresh status shortly." });
            try
            {
                return await RunAsync($"{org:N}.{project:N}.{input.BuildId:N}", input, registry, root, ct);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or JsonException or KeyNotFoundException
                or ArgumentException or SocketException or InvalidDataException)
            {
                return Results.Ok(new { error = "Could not verify local Docker or the installed settings. Refresh status before retrying." });
            }
            finally { if (mutation) Changes.Release(); }
        });

    private static async Task<IResult> RunAsync(string scope, LocalApplicationRequest input, string registry, string root, CancellationToken ct)
    {
        var command = input.Command;
        var platform = await PlatformAsync(ct);
        var instances = await InspectAsync(scope, input, ct);
        string Change() => Hash(PortalJson.Encode(new { scope, command.Reference, ids = instances.Select(i => i.Container) }));
        if (command.Action == "status") return Results.Ok(new { instances, change = Change() });
        if (command.Action == "remove")
        {
            if (command.Approval != Change()) return Results.Ok(new { error = "The running deployment changed. Refresh status." });
            foreach (var item in instances.Reverse())
                await RequireAsync(["container", "rm", "-f", "-v", item.Container], "Could not remove container.", ct);
            return Results.Ok(new { instances = Array.Empty<Instance>() });
        }
        if (command.Action is not ("review" or "deploy")) return Results.BadRequest();
        if (instances.Length > 0) return Results.Ok(new { instances, change = Change() });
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
        var approval = Hash(PortalJson.Encode(new { scope, command.Reference, input.ProjectRevision, input.Images, platform, settings }));
        if (command.Action == "review") return Results.Ok(new { approval, platform, instances });
        if (command.Approval != approval) return Results.Ok(new { error = "Deployment settings changed. Review the release again." });

        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var attempt = Guid.NewGuid().ToString("N");
        try
        {
            foreach (var image in input.Images)
                await RequireAsync(["image", "pull", image.Reference], "Could not pull a pinned image.", deadline.Token);
            await StartAsync(scope, attempt, profile.Targets, images, deadline.Token);
            do
            {
                instances = await InspectAsync(scope, input, deadline.Token);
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
            await RequireAsync(["container", "rm", "-f", "-v", .. created], "Refresh the deployment to remove remaining containers.", cleanup.Token);
        return Results.Ok(new { error = "The images could not start and pass readiness together. This attempt was removed. Check the registry and local settings, then review again." });
    }

    private static bool Pinned(string image, string registry) =>
        image.Split('@') is [var path, var digest] && path.StartsWith(registry + "/", StringComparison.Ordinal) &&
        WorkspaceAddresses.IsRepository(path[(registry.Length + 1)..]) && ContainerRegistryReleases.IsDigest(digest);

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static async Task StartAsync(string scope, string attempt, Target[] targets,
        Dictionary<string, LocalApplicationImage> images, CancellationToken ct)
    {
        // Reserve browser origins together so even the first target can allow a later target's origin.
        var ports = new Dictionary<string, TcpListener>();
        var urls = new Dictionary<string, string>();
        try
        {
            foreach (var target in targets)
            {
                var socket = ports[target.Id] = new TcpListener(IPAddress.Loopback, 0);
                socket.Start();
                urls["{url:" + target.Id + "}"] = "http://" + socket.LocalEndpoint;
            }
            foreach (var target in targets)
            {
                var socket = ports[target.Id];
                var port = ((IPEndPoint)socket.LocalEndpoint).Port;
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
                socket.Stop();
                var created = await CreateWithEnvironmentAsync(args, images[target.Id].Reference, "bridge", environment, ct);
                var id = created.Out.Trim();
                await RequireAsync(["container", "start", id], "Could not start target.", ct);
                var address = await RequireAsync(["container", "inspect", "--format",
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
        var result = await RequireAsync(args.ToArray(), "Could not list deployment.", ct);
        return result.Out.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
    }

    private static async Task<Instance[]> InspectAsync(string scope, LocalApplicationRequest input, CancellationToken ct)
    {
        var result = new List<Instance>();
        foreach (var id in await OwnedAsync(scope, null, ct))
        {
            var json = await RequireAsync(["container", "inspect", id], "Could not inspect deployment.", ct);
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
            result.Add(new(name, id, url + path, state));
        }
        return result.OrderBy(i => i.Id, StringComparer.Ordinal).ToArray();
    }
}
