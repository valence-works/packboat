using System.Text.Json;

namespace Packboat.Cli;

internal sealed record Service(string Name, string State, string Health)
{
    public bool Works => State == "running" && Health is "" or "healthy";
}

/// <summary>Docker Compose, for the installation in one folder.</summary>
internal sealed class Compose(Installation installation)
{
    /// <summary>In the order in which they wait for each other, so the first one that doesn't work is the cause.</summary>
    public string[] Services => [.. installation.Settings.SignInWith() is SignInWith.Keycloak ? Keycloak : [], "runner", "portal", "worker", "caddy"];
    private static readonly string[] Keycloak = ["keycloak-database", "keycloak"];

    /// <summary>Starts the services and waits until they work. It leaves a service alone that already runs with the same settings.</summary>
    public async Task StartAsync(CancellationToken ct, params string[] services)
    {
        if (await Shell.ShowAsync("docker", ["compose", "up", .. Shell.Quiet("--quiet-pull"), "--detach", "--wait", "--wait-timeout", "300", "--remove-orphans", .. services], installation.Folder, ct)) return;
        var broken = (await StateAsync(ct)).FirstOrDefault(service => !service.Works)?.Name;
        throw new CommandException($"Packboat didn't start. To see why, run: sudo docker compose --project-directory {installation.Folder} logs {broken}");
    }

    public Task StopAsync(CancellationToken ct, params string[] services) => RunAsync(ct, null, ["stop", .. services]);

    public async Task<Service[]> StateAsync(CancellationToken ct) => Parse(await RunAsync(ct, null, "ps", "--all", "--format", "json"), Services);

    /// <summary>One JSON object per line. A service that was never created is missing from it, and a program that ran once is in it.</summary>
    internal static Service[] Parse(string output, string[] services)
    {
        var found = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => JsonDocument.Parse(line).RootElement)
            .Where(row => !row.TryGetProperty("Labels", out var labels) || !labels.GetString()!.Contains("com.docker.compose.oneoff=True", StringComparison.Ordinal))
            .Select(row => new Service(row.GetProperty("Service").GetString()!, row.GetProperty("State").GetString()!, row.GetProperty("Health").GetString()!)).ToArray();
        // Replacing a container that is cut off leaves two of them. Docker Compose removes the extra one at the next start.
        return services.Select(name => found.Where(service => service.Name == name).MaxBy(service => (service.Works, service.State == "running")) ?? new Service(name, "missing", "")).ToArray();
    }

    /// <summary>Lets the portal's own program change its database, and returns what it says.</summary>
    /// <param name="organization">The short name of the organization that it is about. Not needed when there is only one.</param>
    public Task<string> ChangeDatabaseAsync(string command, object? input, CancellationToken ct, string? organization = null) =>
        RunAsync(ct, input is null ? null : JsonSerializer.Serialize(input, JsonSerializerOptions.Web), ["run", "--rm", "--no-deps", "-T", "portal", "--installation", command, .. organization is null ? Array.Empty<string>() : [organization]]);

    public Task<string> RunAsync(CancellationToken ct, string? input, params string[] arguments) =>
        Shell.ReadAsync("docker", ["compose", .. arguments], installation.Folder, input, ct);
}
