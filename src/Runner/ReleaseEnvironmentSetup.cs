using System.Security.Cryptography;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal static partial class LocalApplications
{
    // Only the operator's installation can specify runtime settings and secret formats.
    private sealed record SetupProfile(Profile Profile, Dictionary<string, string> SecretKinds);
    private static readonly string[] LocalEnvironments = ["Development", "Staging"];
    private const string Postgres = "postgres@sha256:f9cf3e1f0066f0eb0c48707d864f0ac5941e9ff454a072077d97a4d278d07d73";

    private static async Task<IResult> EnvironmentsAsync(Guid org, string scope, IConfiguration config, string registry,
        LocalApplicationRequest input, string root, ReleaseDatabase[] installed, CancellationToken ct)
    {
        var command = input.Command;
        var requirements = input.Requirements!;
        var profile = ReadSetupProfile(config["Runner:PresetRoot"], root, input);
        var available = profile is null ? [] : LocalEnvironments.Except(installed.Select(d => d.Placement.EnvironmentName),
            StringComparer.OrdinalIgnoreCase).ToArray();
        if (command.Action == "placements")
            return Results.Ok(new { placements = installed.Select(d => new { d.Placement.Id, name = d.Placement.EnvironmentName }), available });

        if (profile is null || command.Environment is not { } name || !available.Contains(name) ||
            command.Database is not null || command.Placement is not null || !Pinned(command.Reference, registry) ||
            !Pinned(input.Images.Single().Reference, registry))
            return Results.Ok(new { error = "This environment is unavailable. Refresh the release and check its deployment profile." });

        var engine = await LocalMonitoring.TargetAsync(org, ct);
        if (input.Images.Single().Platform != engine.Platform ||
            !(await DockerCli.RunAsync(["image", "inspect", "--format", "{{.Id}}", Postgres], ct)).Success)
            return Results.Ok(new { error = "Check the local Docker platform and install the approved PostgreSQL image." });

        var subnetFile = Path.Combine(config["Runner:PresetRoot"]!, "postgres-subnets.json");
        var subnets = File.Exists(subnetFile) ? PortalJson.Decode<string[]>(File.ReadAllText(subnetFile)) : [];
        var database = name.ToLowerInvariant() + "_" + input.BuildId.ToString("N")[..8];
        var approval = Hash(PortalJson.Encode(new
        {
            scope, command.Reference, input.ProjectRevision, input.Images, requirements, name, database, engine,
            postgres = Postgres, profile, subnets, placements = installed.Select(d => d.Placement)
        }));
        if (command.Action == "review-setup")
            return Results.Ok(new { approval, database, requirements.Connection, requirements.Consumers });
        if (command.Approval != approval)
            return Results.Ok(new { error = "Environment settings changed. Refresh and review setup again." });

        // Stage outside the placements directory. Readers only see complete, usable grants.
        var placement = new TemplatePlacement(Guid.NewGuid(), Guid.NewGuid(), 1, 1, name, input.Preset, engine.Id);
        var destination = installed.Length == 0 ? root : Path.Combine(root, "placements", placement.Id.ToString("N"));
        var staging = root + ".setup-" + placement.Id.ToString("N");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(1));
        var token = deadline.Token;
        var host = "packboat-pg-" + placement.Id.ToString("N");
        var label = WorkbenchProjectionAuthority.PlacementLabel(org, placement.Id);
        string? network = null, container = null;
        try
        {
            Directory.CreateDirectory(staging);
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(staging, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var secrets = profile.SecretKinds.ToDictionary(kv => kv.Key, kv => GenerateSecret(kv.Value));
            var password = GenerateSecret("password");
            var bridge = await DockerCli.RunAsync(["network", "create", "--internal", "--label", label, host], token);
            if (!bridge.Success && bridge.Error.Contains("address pools", StringComparison.OrdinalIgnoreCase))
            {
                // Only try ranges assigned to this runner. Docker rejects overlaps atomically.
                foreach (var subnet in subnets)
                {
                    bridge = await DockerCli.RunAsync(["network", "create", "--internal", "--label", label, "--subnet", subnet, host], token);
                    if (bridge.Success || !bridge.Error.Contains("overlap", StringComparison.OrdinalIgnoreCase)) break;
                }
                if (!bridge.Success)
                    return Results.Ok(new { error = "Docker has no free address pools. Ask the operator to assign more PostgreSQL subnets." });
            }
            if (!bridge.Success) return Results.Ok(new { error = "Docker could not create the isolated PostgreSQL network." });
            network = bridge.Out.Trim();
            container = (await DockerCli.CreateWithEnvironmentAsync(["container", "create", "--pull=never", "--name", host,
                "--label", label, "--tmpfs", "/var/lib/postgresql/data"], Postgres, network,
                ["POSTGRES_PASSWORD=" + password, "POSTGRES_DB=" + database], token)).Out.Trim();
            await DockerCli.RequireAsync(["container", "start", container], "Could not start PostgreSQL.", token);
            while (!(await DockerCli.RunAsync(["exec", container, "pg_isready", "-h", "127.0.0.1", "-U", "postgres", "-d", database], token)).Success)
                await Task.Delay(500, token);
            await DockerCli.RequireAsync(["exec", container, "createdb", "-U", "postgres", database + "_alternate"],
                "Could not prepare the alternate database.", token);

            var settings = PortalJson.Encode(profile.Profile);
            if (installed.Length == 0)
                await File.WriteAllTextAsync(Path.Combine(staging, "local-deployment.json"), settings, token);
            WorkbenchProjectionAuthority.WriteReleaseGrants(staging, org, placement, network, host, container,
                database, password, secrets);
            var prepared = new ReleaseDatabase(org, staging, config["Runner:Token"]!, placement, installed.Length == 0);
            var primary = prepared.Options().Single(d => d.Name == database);
            var probe = input with { Command = command with { Database = primary.Id } };
            if (await prepared.ResolveAsync(probe, "sha256:" + Hash(settings), profile.Profile.RequiredSettings!,
                    profile.Profile.ConnectionVariable!, false, token) is null)
                throw new InvalidDataException("PostgreSQL did not pass the deployment checks.");
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            Directory.Move(staging, destination);
            return Results.Ok(new { placement = new { placement.Id, name }, database = primary.Id });
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or InvalidDataException or
            UnauthorizedAccessException or OperationCanceledException or CryptographicException)
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            if (container is not null) await DockerCli.RunAsync(["container", "rm", "-fv", container], cleanup.Token);
            if (network is not null) await DockerCli.RunAsync(["network", "rm", network], cleanup.Token);
            return Results.Ok(new { error = container is null
                ? "Docker could not create PostgreSQL. Check the local image and retry."
                : "PostgreSQL failed its startup or access checks. Refresh the environment and retry." });
        }
        finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
    }

    private static SetupProfile? ReadSetupProfile(string? install, string root, LocalApplicationRequest input)
    {
        var digest = input.Requirements!.Digest;
        if (string.IsNullOrEmpty(install) || !ContainerRegistryReleases.IsDigest(digest)) return null;
        var path = Path.Combine(install, "deployment-profiles", digest[7..] + ".json");
        if (!File.Exists(path)) return null;
        var setup = PortalJson.Decode<SetupProfile>(File.ReadAllText(path));
        var p = setup.Profile;
        if (p.Preset != input.Preset || p.Revision != input.Revision || p.Requirements != digest ||
            input.Images is not [var image] || image.Reference.Split('@').Last() != p.Image ||
            p.Targets is not [var target] || target.Id != image.Id || target.Port is < 1 or > 65535 ||
            !target.Readiness.StartsWith('/') || string.IsNullOrEmpty(p.ConnectionVariable) ||
            target.Environment.ContainsKey(p.ConnectionVariable) || p.RequiredSettings is null ||
            !setup.SecretKinds.Keys.ToHashSet().SetEquals(p.RequiredSettings) ||
            setup.SecretKinds.Values.Any(k => k is not ("rsa-pkcs8" or "random-32" or "password"))) return null;
        var existing = Path.Combine(root, "local-deployment.json");
        if (Directory.Exists(root) && (!File.Exists(existing) ||
            PortalJson.Encode(PortalJson.Decode<Profile>(File.ReadAllText(existing))) != PortalJson.Encode(p))) return null;
        return setup;
    }

    private static string GenerateSecret(string kind)
    {
        if (kind == "password") return "Aa9!" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        if (kind == "random-32") return Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        using var key = RSA.Create(2048);
        return Convert.ToBase64String(key.ExportPkcs8PrivateKey());
    }
}
