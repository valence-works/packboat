using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalBerths
{
    private async Task<IResult> CheckConnectionAsync(Guid org, Guid server, CancellationToken ct)
    {
        using var admission = await DeliveryAsync(org, ct);
        var snapshot = ReadSettings(org, Store(org));
        return await VerifiedConnectionAsync(org, snapshot, server, ct) is not null
            ? Results.Ok(snapshot) : Results.NotFound();
    }

    // DNS names alone do not establish continuity. Require the exact managed launch, retained mount,
    // environment bridge and a unique owner of each alias, including among non-Packboat containers.
    private async Task<ConnectionEndpoint?> VerifiedConnectionAsync(Guid org, SettingSnapshot snapshot, Guid server, CancellationToken ct)
    {
        if (environmentId is not { } env || ConnectionEndpoint.From(snapshot, server) is not { } connection) return null;
        var member = snapshot.Deployments.Single(a => a.Application.ResourceOnly && a.Application.Members[0].Launch.Id == server)
            .Application.Members[0];
        if (member.Launch.Source?.Container?.Volume is not { } volume ||
            DatabaseProviders.Find(member.ResourceKind)?.Matches(member.Launch) != true) return null;
        try
        {
            await ClaimedVolume.ForContainer(paths, volume.Name, env).RequireRetainedAsync(org, volume.Id, ct);
            if (await ReadAsync(org, Guid.Empty, ct, serviceName:member.Service) is not { Status:"Running", ContainerId:{ } id } run ||
                run.Launch != member.Launch) return null;
            var mount = ContainerVolume.DockerName(org, volume.Name, env);
            var info = await DockerCli.RequireAsync(["container","inspect","--format",
                "{{index .Config.Labels \"io.packboat.launch\"}} {{index .Config.Labels \"io.packboat.environment\"}} {{json .Mounts}}",id],
                "Cannot verify the database container.", ct);
            var prefix = $"{server:D} {env:D} ";
            if (!info.Out.StartsWith(prefix, StringComparison.Ordinal)) return null;
            using var mounts = JsonDocument.Parse(info.Out[prefix.Length..]);
            if (!mounts.RootElement.EnumerateArray().Any(m => m.GetProperty("Type").GetString() == "volume" &&
                m.GetProperty("Destination").GetString() == volume.MountPath && m.GetProperty("Name").GetString() == mount)) return null;
            var network = await ServiceNetworkAsync(org, ct, createIfMissing:false);
            var endpoints = await DockerCli.RequireAsync(["network","inspect","--format","{{json .Containers}}",network],
                "Cannot verify the database network.", ct);
            using var peers = JsonDocument.Parse(endpoints.Out);
            if (!peers.RootElement.TryGetProperty(id, out _)) return null;
            var aliases = connection.Aliases;
            foreach (var peer in peers.RootElement.EnumerateObject())
            {
                var response = await DockerCli.RequireAsync(["container","inspect","--format","{{json .NetworkSettings.Networks}}",peer.Name],
                    "Cannot verify private endpoints.", ct);
                using var networks = JsonDocument.Parse(response.Out);
                var endpoint = networks.RootElement.EnumerateObject().Single(e => e.Value.GetProperty("NetworkID").GetString() == network).Value;
                if (!endpoint.TryGetProperty("DNSNames", out var names) || names.ValueKind != JsonValueKind.Array) return null;
                var dns = names.EnumerateArray().Select(n => n.GetString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (peer.Name == id ? !aliases.All(dns.Contains) : aliases.Any(dns.Contains)) return null;
            }
            return connection;
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or KeyNotFoundException)
        {
            logger.LogWarning("Cannot confirm endpoint ownership for launch {Launch}.", server);
            return null;
        }
    }
}
