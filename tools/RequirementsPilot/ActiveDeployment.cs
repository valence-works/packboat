using System.Text.Json;
using Nuplane.Portal.Runner;

// The pilot serializes replacements by giving every child of a launch the same Docker name.
internal sealed record ActiveDeployment(string Container, Guid Launch, string Started, string Volume, Guid Secondary)
{
    internal static async Task<ActiveDeployment> ReadAsync(string id, string digest, string? continuity, CancellationToken ct)
    {
        const string fields = """
            {{.State.Running}} {{.ImageManifestDescriptor.Digest}} {{index .Config.Labels "io.packboat.continuity"}} {{index .Config.Labels "io.packboat.launch"}} {{.State.StartedAt}} {{range .Mounts}}{{if and (eq .Destination "/app/data") (eq .Type "volume")}}{{.Name}}{{end}}{{end}} {{index .Config.Labels "io.packboat.secondary"}}
            """;
        var actual = await DockerCli.RequireAsync(["container", "inspect", "--format", fields, id], "Missing active deployment.", ct);
        if (actual.Out.Trim().Split(' ') is not ["true", var image, var key, var launch, var started, var volume, var secondary] ||
            digest != image || key != continuity || volume.Length != 64 || !volume.All(char.IsAsciiHexDigitLower))
            throw new InvalidDataException();
        return new(id, Guid.Parse(launch), started, volume, Guid.Parse(secondary));
    }

    internal static async Task ReadyAsync(string id, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            var ready = await DockerCli.RunAsync(["exec", id, "curl", "-sS", "--max-time", "2", "-w", "%{http_code}", "http://localhost:8080/health/ready"], limit.Token);
            if (ready.Success && ready.Out.Length > 3)
            {
                using var body = JsonDocument.Parse(ready.Out[..^3]);
                if (ready.Out.EndsWith("200", StringComparison.Ordinal) && body.RootElement.GetProperty("status").GetString() == "ready")
                    return;
                if (body.RootElement.GetProperty("shells").EnumerateArray().Any(shell =>
                    shell.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.Object &&
                    reason.GetProperty("code").GetString() == "activation-refused"))
                    throw new InvalidOperationException();
            }
            var state = await DockerCli.RequireAsync(["inspect", "-f", "{{.State.Running}}", id], "Missing container.", limit.Token);
            if (state.Out.Trim() != "true") throw new InvalidOperationException();
            await Task.Delay(500, limit.Token);
        }
    }

    internal async Task<bool> ReplaceAsync(string candidate, CancellationToken ct)
    {
        // Keep the original container, settings and volume until the replacement passes readiness.
        try
        {
            await DockerCli.RequireAsync(["container", "stop", "-t", "20", Container], "Stop failed.", ct);
            await DockerCli.RequireAsync(["container", "start", candidate], "Start failed.", ct);
            await ReadyAsync(candidate, ct);
        }
        catch
        {
            using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            await DockerCli.RequireAsync(["container", "rm", "-f", candidate], "Cleanup failed.", recovery.Token);
            await DockerCli.RequireAsync(["container", "start", Container], "Recovery failed.", recovery.Token);
            await ReadyAsync(Container, recovery.Token);
            return false;
        }
        return true;
    }
}
