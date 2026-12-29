using System.Diagnostics;
using System.Text.Json;

namespace Nuplane.Portal.Runner;

internal sealed record DockerOutput(bool Success, string Out, string Error);

/// <summary>Runs the local <c>docker</c> command.</summary>
internal static class DockerCli
{
    internal static async Task<string> PlatformAsync(CancellationToken ct)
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

    internal static async Task<DockerOutput> CreateWithEnvironmentAsync(List<string> create, string image, string? networkId,
        IEnumerable<string> environment, CancellationToken ct, string[]? command = null)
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
            create.AddRange(["--env-file", environmentPath, image, .. command ?? []]);
            var created = await RunAsync(create.ToArray(), ct);
            if (!created.Success) throw new InvalidOperationException("Could not create the reviewed container.");
            return created;
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    // External pulls use only a repository-scoped bearer, never ambient workstation credentials.
    // The owner-only directory and token live for one pull, outside all journals and logs.
    internal static async Task PullAsync(string image, string registry, string? bearer, CancellationToken ct)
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
        var output = await RunAsync(args, ct);
        return output.Success ? output : throw new InvalidOperationException(error);
    }

    internal static async Task<DockerOutput> RunAsync(string[] args, CancellationToken ct, Stream? input = null, Stream? output = null)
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
        try
        {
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
        finally
        {
            // A callback on the token can be disposed before it runs, which leaves docker running.
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
        }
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
}
