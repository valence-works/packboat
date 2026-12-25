using System.Text.Json;
using System.Text.Json.Serialization;

namespace Packboat.Cli;

/// <summary>One backup.</summary>
internal sealed record Snapshot([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("time")] DateTimeOffset Time, [property: JsonPropertyName("tags")] string[]? Tags)
{
    /// <summary>The release that made it. Only that release can restore it.</summary>
    public string Version => Tags?.FirstOrDefault(tag => tag.StartsWith("packboat-", StringComparison.Ordinal))?["packboat-".Length..] ?? "unknown";
}

/// <summary>The program restic, which encrypts the backups before they leave the server.</summary>
internal sealed class Restic(string folder, BackupPlace place, string recoveryKey)
{
    private const string Image = "restic/restic:0.18.1";
    /// <summary>All backups of an installation have this name, also after it moved to another server.</summary>
    private const string Host = "packboat";
    private const int NoRepository = 10, WrongKey = 12;

    private string Ssh => Path.Combine(folder, "ssh");

    /// <summary>Checks that the place can be used, and prepares it the first time.</summary>
    public async Task PrepareAsync(CancellationToken ct)
    {
        var (exit, _, error) = await RunAsync(["cat", "config"], ct);
        if (exit == NoRepository) (exit, _, error) = await RunAsync(["init"], ct);
        else if (exit == WrongKey) throw new CommandException($"{place.Address} already holds backups with another recovery key. Choose an empty place.");
        if (exit != 0) throw await UnreachableAsync(error, ct);
    }

    public async Task<Snapshot[]> ListAsync(CancellationToken ct)
    {
        var (exit, output, error) = await RunAsync(["snapshots", "--host", Host, "--json"], ct);
        return exit switch
        {
            0 => JsonSerializer.Deserialize<Snapshot[]>(output)!.OrderBy(snapshot => snapshot.Time).ToArray(),
            NoRepository => throw new CommandException($"There are no backups at {place.Address}."),
            WrongKey => throw new CommandException("This recovery key doesn't belong to these backups."),
            _ => throw await UnreachableAsync(error, ct)
        };
    }

    /// <summary>Backs up folders, each under its own name.</summary>
    public async Task SaveAsync(string version, IReadOnlyDictionary<string, string> folders, CancellationToken ct)
    {
        await RequireAsync(["unlock"], ct); // Only removes what an interrupted backup left behind.
        await RequireAsync(["backup", "--quiet", "--host", Host, "--tag", "packboat-" + version, "--exclude", "verified-image.tar", "--exclude", "checked-image.tar",
            "/source"], ct, folders.SelectMany(row => new[] { "--volume", $"{row.Value}:/source/{row.Key}:ro" }).ToArray());
    }

    public Task ForgetOldAsync(bool clean, CancellationToken ct) =>
        RequireAsync(["forget", "--quiet", "--host", Host, "--group-by", "host", "--keep-hourly", "24", "--keep-daily", "14", "--keep-weekly", "8", .. clean ? new[] { "--prune" } : []], ct);

    /// <summary>Checks that the backups are complete. It reads the overview, not all data.</summary>
    public Task CheckAsync(CancellationToken ct) => RequireAsync(["check", "--quiet"], ct);

    public Task RestoreAsync(string id, string target, CancellationToken ct) =>
        RequireAsync(["restore", id + ":/source", "--quiet", "--target", "/target"], ct, "--volume", target + ":/target");

    private async Task RequireAsync(string[] arguments, CancellationToken ct, params string[] container)
    {
        var (exit, _, error) = await RunAsync(arguments, ct, container);
        if (exit != 0) throw new CommandException($"The backup at {place.Address} failed: {error.Trim()}");
    }

    private async Task<CommandException> UnreachableAsync(string error, CancellationToken ct) => new($"Can't use {place.Address}: {error.Trim()}" +
        (place.IsSftp ? $"\nPackboat signs in with its own key. Add this line to ~/.ssh/authorized_keys of that user, and check that the folder exists:\n{await File.ReadAllTextAsync(Path.Combine(Ssh, "id_ed25519.pub"), ct)}" : ""));

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(string[] arguments, CancellationToken ct, params string[] container)
    {
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (place.IsSftp) await PrepareSshAsync(ct);
        var environment = place.Environment(recoveryKey);
        // The network of the server itself, so an address in a private network works as well.
        return await Shell.RunAsync("docker", ["run", "--rm", "--network", "host", "--volume", Path.Combine(folder, "cache") + ":/cache", "--volume", Ssh + ":/root/.ssh",
            .. environment.Keys.SelectMany(name => new[] { "--env", name }), .. container, Image, "--cache-dir", "/cache", "--retry-lock", "5m", .. arguments], null, null, environment, ct);
    }

    private async Task PrepareSshAsync(CancellationToken ct)
    {
        if (File.Exists(Path.Combine(Ssh, "id_ed25519"))) return;
        Directory.CreateDirectory(Ssh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        // The first connection decides which server is the right one. A key that changes later is refused.
        await File.WriteAllTextAsync(Path.Combine(Ssh, "config"), "Host *\n  StrictHostKeyChecking accept-new\n  BatchMode yes\n  ServerAliveInterval 60\n", ct);
        await Shell.ReadAsync("docker", ["run", "--rm", "--network", "none", "--volume", Ssh + ":/root/.ssh", "--entrypoint", "ssh-keygen", Image,
            "-q", "-t", "ed25519", "-N", "", "-C", "packboat", "-f", "/root/.ssh/id_ed25519"], ct: ct);
    }
}
