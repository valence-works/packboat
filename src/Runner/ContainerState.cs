using System.Globalization;
using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

/// <summary>Translates the output of <c>docker container inspect</c> into the state of a launch.</summary>
internal static class ContainerState
{
    /// <summary>Returns the launch with its observed state, or null when the container belongs to something else.</summary>
    internal static BerthRun? Read(JsonElement container, BerthRun run)
    {
        if (!Owns(container.GetProperty("Config"), run)) return null;
        run = run with
        {
            ContainerId = container.GetProperty("Id").GetString(), ContainerName = container.GetProperty("Name").GetString()?.TrimStart('/'),
            HostPort = null, ExitCode = null, Health = null, Readiness = null
        };
        var state = container.GetProperty("State");
        switch (state.GetProperty("Status").GetString())
        {
            case "running":
                return run with { Status = "Running", HostPort = LoopbackPort(container, run.Launch.ContainerPort), Health = HealthOf(state), FinishedAt = null };
            case "exited":
                var finished = state.GetProperty("FinishedAt").GetString();
                // Docker reports the same state for a requested stop and a crash. The journal knows which one it was.
                var intentional = run.Status == "Stopping" || run.Status == "Stopped" && (run.FinishedAt is null || run.FinishedAt == finished);
                return run with { Status = intentional ? "Stopped" : "Exited", ExitCode = state.GetProperty("ExitCode").GetInt32(), FinishedAt = finished };
            case var status:
                return run with
                {
                    Status = status switch
                    {
                        "created" => "Created", "dead" => "Dead", "paused" => "Paused",
                        "restarting" => "Restarting", "removing" => "Removing", _ => "Unknown"
                    },
                    FinishedAt = null
                };
        }
    }

    private static bool Owns(JsonElement config, BerthRun run)
    {
        if (config.GetProperty("Image").GetString() != run.Image) return false;
        // A crash between create and journal persistence needs name lookup. New launches also
        // require their ownership label, so a Docker name collision cannot adopt another container.
        return run.ContainerId is not null || run.ContainerName is null ||
            config.TryGetProperty("Labels", out var labels) && labels.ValueKind == JsonValueKind.Object &&
            labels.TryGetProperty("io.packboat.launch", out var owner) && owner.GetString() == run.Launch.Id.ToString("D");
    }

    private static int? LoopbackPort(JsonElement container, int? containerPort)
    {
        int? hostPort = null;
        if (container.GetProperty("NetworkSettings").GetProperty("Ports").TryGetProperty($"{containerPort}/tcp", out var ports) &&
            ports.ValueKind == JsonValueKind.Array)
            foreach (var binding in ports.EnumerateArray())
                if (binding.GetProperty("HostIp").GetString() == "127.0.0.1" &&
                    int.TryParse(binding.GetProperty("HostPort").GetString(), CultureInfo.InvariantCulture, out var port))
                    hostPort = port;
        return hostPort;
    }

    private static string? HealthOf(JsonElement state) =>
        state.TryGetProperty("Health", out var check) && check.ValueKind == JsonValueKind.Object ? check.GetProperty("Status").GetString() : null;
}
