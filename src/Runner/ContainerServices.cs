using System.Collections.Concurrent;
using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalBerths
{
    // Reserve a service and its storage atomically, then let pulls proceed independently.
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> admissions = new();
    private string ServicesDirectory(Guid org) => Path.Combine(RuntimeDirectory(org), "services");

    private IEnumerable<string> Names(Guid org)
    {
        var root = ServicesDirectory(org);
        if (!Directory.Exists(root)) yield break;
        foreach (var directory in Directory.EnumerateDirectories(root).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(directory);
            if (ContainerSettings.ValidService(name)) yield return name;
        }
    }

    public async Task<List<ContainerService>> ServicesAsync(Guid org, CancellationToken ct)
    {
        var services = new List<ContainerService>();
        var resources = Groups(org).SelectMany(g => g.Application.Members)
            .Where(m => m.ResourceKind is not null && m.Owned).Select(m => m.Launch.Id).ToHashSet();
        foreach (var name in Names(org))
        {
            var run = await ReadAsync(org, Guid.Empty, ct, serviceName: name);
            if (run?.Launch.Source?.Container?.ServiceName == name)
                services.Add(new(name, run.Launch.Name!, run.Launch.Id, run.Launch.Source.Image, run.Status,
                    run.ContainerId is not null || run.Status is "Pulling" or "Creating" or "Starting",
                    run.Launch.Source.Container.Volume?.Name, run.Launch.Source.Container.Dependency?.Name,
                    run.Launch.Source.Container.Dependency?.All().Select(d => d.Name).ToArray(), resources.Contains(run.Launch.Id)));
        }
        return services;
    }

    private bool InUse(Guid org, string? volume, string? self)
    {
        if (volume is null) return false;
        foreach (var name in Names(org).Cast<string?>().Prepend(null))
        {
            if (name == self) continue;
            var other = Get(org, Guid.Empty, name).Read();
            if (other?.Launch.Source?.Container?.Volume?.Name == volume &&
                (other.ContainerId is not null || other.Status is "Pulling" or "Creating" or "Starting")) return true;
        }
        return false;
    }

    private async Task<bool> AvailableAsync(Guid org, ContainerDependency? dependency, CancellationToken ct)
    {
        if (dependency is null) return true;
        foreach (var provider in dependency.All())
        {
            var target = await ReadAsync(org, Guid.Empty, ct, serviceName: provider.Name);
            if (target is not { Status: "Running" } || target.Launch.Id != provider.LaunchId) return false;
        }
        return true;
    }

    private async Task<string> ServiceNetworkAsync(Guid org, CancellationToken ct, bool createIfMissing = true)
    {
        if (environmentEngine is not null && (await LocalMonitoring.TargetAsync(org, ct)).Id != environmentEngine)
            throw new InvalidOperationException("The selected environment uses a different Docker engine.");
        var name = $"packboat-services-{org:N}" + (environmentId is { } id ? $"-{id:N}" : "");
        var inspect = new[] { "network", "inspect", name };
        var network = await DockerCli.RunAsync(inspect, ct);
        if (!network.Success)
        {
            if (!createIfMissing || !network.Error.Contains("not found", StringComparison.OrdinalIgnoreCase) &&
                !network.Error.Contains("no such network", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Cannot inspect the workspace network.");
            // Another service can create it at the same time. Verify ownership in both cases.
            List<string> create = ["network", "create", "--driver", "bridge", "--label", $"io.packboat.services={org:D}"];
            if (environmentId.HasValue) create.AddRange(["--label", $"io.packboat.environment={environmentId:D}"]);
            var created = await DockerCli.RunAsync([..create, name], ct);
            // Some development engines have exhausted the default Docker pool. Only the operator
            // can supply additional bridge subnets. Docker arbitrates overlapping allocations.
            if (environmentId.HasValue && !created.Success && created.Error.Contains("address pools", StringComparison.OrdinalIgnoreCase))
                foreach (var subnet in configuration.GetSection("Runner:Docker:EnvironmentSubnets").Get<string[]>() ?? [])
                {
                    if (!System.Net.IPNetwork.TryParse(subnet, out _)) continue;
                    created = await DockerCli.RunAsync([..create, "--subnet", subnet, name], ct);
                    if (created.Success || !created.Error.Contains("overlap", StringComparison.OrdinalIgnoreCase)) break;
                }
            network = await DockerCli.RequireAsync(inspect,
                created.Error.Contains("address pools", StringComparison.OrdinalIgnoreCase)
                    ? "Docker has no free network address pools. Ask the local operator to allocate a workspace subnet."
                    : "Cannot create the workspace network.", ct);
        }
        using var json = JsonDocument.Parse(network.Out);
        var entry = json.RootElement[0];
        if (entry.GetProperty("Name").GetString() != name || entry.GetProperty("Driver").GetString() != "bridge" ||
            entry.GetProperty("Labels") is not { ValueKind: JsonValueKind.Object } labels ||
            !labels.TryGetProperty("io.packboat.services", out var owner) || owner.GetString() != org.ToString("D") ||
            (labels.TryGetProperty("io.packboat.environment", out var scope) ? scope.GetString() : null) != environmentId?.ToString("D"))
            throw new InvalidOperationException("This network does not belong to the workspace.");
        return entry.GetProperty("Id").GetString()!;
    }
}
