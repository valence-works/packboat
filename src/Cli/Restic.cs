using System.Text.Json;
using System.Text.Json.Serialization;

namespace Packboat.Cli;

/// <summary>One backup.</summary>
internal sealed record Snapshot([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("time")] DateTimeOffset Time, [property: JsonPropertyName("tags")] string[]? Tags)
{
    /// <summary>The release that made it. Only that release can restore it. A backup that never finished has none.</summary>
    public string? Version => Tags?.FirstOrDefault(tag => tag.StartsWith("packboat-", StringComparison.Ordinal))?["packboat-".Length..];
}

/// <summary>The program restic, which encrypts the backups before they leave the server.</summary>
internal sealed class Restic(string folder, BackupPlace place, string recoveryKey)
{
    private const string Image = "restic/restic:0.18.1";
    /// <summary>All backups of an installation have this name, also after it moved to another server.</summary>
    private const string Host = "packboat";
    /// <summary>A fixed name, so there is never a second one that an interrupted command left behind.</summary>
    private const string Container = "packboat-restic";
    private const string Unfinished = "unfinished";
    private const string SaidBySsh = "SSH: ";
    private const int NoRepository = 10, WrongKey = 12;
    /// <summary>With a wrong password or address, restic itself keeps trying for a quarter of an hour.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private string Ssh => Path.Combine(folder, "ssh");

    /// <summary>Checks that the place can be used, and prepares it the first time.</summary>
    public async Task PrepareAsync(CancellationToken ct)
    {
        var (exit, _, error) = await RunAsync(["cat", "config", "--no-lock"], Patience, ct);
        if (exit == NoRepository) (exit, _, error) = await RunAsync(["init"], Patience, ct);
        else if (exit == WrongKey) throw new CommandException($"{place.Address} already holds backups with another recovery key. Choose an empty place.");
        if (error.Contains("already contains keys", StringComparison.Ordinal))
            throw new CommandException($"An earlier attempt to use {place.Address} stopped halfway. Empty that place or choose another one.");
        if (exit != 0) throw await UnreachableAsync(error, ct);
    }

    /// <summary>The finished backups, the newest last. It also works when the old server stopped halfway a cleanup and never unlocked the place.</summary>
    public async Task<Snapshot[]> ListAsync(CancellationToken ct)
    {
        var (exit, output, error) = await RunAsync(["snapshots", "--host", Host, "--json", "--no-lock"], Patience, ct);
        return exit switch
        {
            0 => JsonSerializer.Deserialize<Snapshot[]>(output)!.Where(snapshot => snapshot.Version is not null).OrderBy(snapshot => snapshot.Time).ToArray(),
            NoRepository => throw new CommandException($"There are no backups at {place.Address}."),
            WrongKey => throw new CommandException("This recovery key doesn't belong to these backups."),
            _ => throw await UnreachableAsync(error, ct)
        };
    }

    /// <summary>Backs up folders, each under its own name. It only counts as a backup when everything is in it.</summary>
    public async Task SaveAsync(string version, IReadOnlyDictionary<string, string> folders, CancellationToken ct)
    {
        // Only this command writes here, one at a time, so every lock is one that an interrupted run left behind.
        await RequireAsync(["unlock", "--remove-all"], ct);
        await RequireAsync(["forget", "--quiet", "--host", Host, "--tag", Unfinished, "--unsafe-allow-remove-all"], ct);
        await RequireAsync(["backup", "--quiet", "--host", Host, "--tag", Unfinished,
            // Built images are large and can be built again. The others only exist while an image is being built.
            .. new[] { "verified-image.tar", "checked-image.tar", "*.oci.tar", "*.tmp", "dependency-cache", "prepare-" + new string('?', 32) }.SelectMany(name => new[] { "--exclude", name }),
            "/source"], ct, folders.SelectMany(row => new[] { "--volume", $"{row.Value}:/source/{row.Key}:ro" }).ToArray());
        var tagged = await RequireAsync(["tag", "--json", "--host", Host, "--tag", Unfinished, "--set", "packboat-" + version, "latest"], ct);
        // When restic can't write that last step, it only gives a warning. Nobody could restore the backup then.
        if (!tagged.Contains("\"changed_snapshots\":1}", StringComparison.Ordinal))
            throw new CommandException($"The backup at {place.Address} was not finished, because its last step could not be saved. Run this again.");
    }

    public Task ForgetOldAsync(CancellationToken ct) => RequireAsync(Forget, ct);

    /// <summary>Frees the space of old backups, and checks that the others are complete. It reads the overview, not all data.</summary>
    public async Task CleanAsync(CancellationToken ct)
    {
        await RequireAsync([.. Forget, "--prune"], ct);
        try { await RequireAsync(["check", "--quiet"], ct); }
        catch (CommandException error)
        {
            throw new CommandException($"{error.Message}\nThe newest backup was made, but older ones can be damaged. To start with fresh ones, run: sudo packboat backup --to <another, empty place>");
        }
    }

    private static string[] Forget => ["forget", "--quiet", "--host", Host, "--group-by", "host", "--keep-hourly", "24", "--keep-daily", "14", "--keep-weekly", "8"];

    public Task RestoreAsync(string id, string target, CancellationToken ct) =>
        RequireAsync(["restore", id + ":/source", "--quiet", "--no-lock", "--target", "/target"], ct, "--volume", target + ":/target");

    private async Task<string> RequireAsync(string[] arguments, CancellationToken ct, params string[] container)
    {
        var (exit, output, error) = await RunAsync(arguments, null, ct, container);
        return exit == 0 ? output : throw new CommandException($"The backup at {place.Address} failed: {error.Trim()}");
    }

    private async Task<CommandException> UnreachableAsync(string error, CancellationToken ct) => new($"Can't use {place.Address}: {Last(error)}" +
        (place.IsSftp ? $"\nThis server signs in with its own key. Add this line to ~/.ssh/authorized_keys of that user, check that the folder exists, and try again:\n{await File.ReadAllTextAsync(Path.Combine(Ssh, "id_ed25519.pub"), ct)}" : ""));

    /// <summary>What restic passes on from SSH has another prefix. That can be the welcome text of the server, which explains nothing.</summary>
    internal static string WithSsh(IEnumerable<string> messages, string error) => string.Concat(messages.Select(line => $"{SaidBySsh}{line}\n")) + error;

    /// <summary>What it said last. While restic keeps trying, it repeats the same problem many times. When SSH can't connect, only SSH itself says why.</summary>
    internal static string Last(string error)
    {
        var lines = error.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var last = lines.LastOrDefault() ?? "it doesn't answer.";
        return last.Contains("unable to start the sftp session", StringComparison.Ordinal) && lines.LastOrDefault(line => line.StartsWith(SaidBySsh, StringComparison.Ordinal) && !line.StartsWith(SaidBySsh + "Warning:", StringComparison.Ordinal)) is { } reason
            ? reason[SaidBySsh.Length..] : last;
    }

    private async Task<(int ExitCode, string Output, string Error)> RunAsync(string[] arguments, TimeSpan? limit, CancellationToken ct, params string[] container)
    {
        Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        if (await Shell.RunAsync("docker", ["image", "inspect", Image], null, null, null, ct) is not { ExitCode: 0 }) await Shell.ReadAsync("docker", ["pull", "--quiet", Image], ct: ct);
        // On a busy server restic can stop before it passes on what SSH said, so SSH writes it down itself.
        var messages = Path.Combine(Ssh, "messages");
        if (place.IsSftp)
        {
            await PrepareSshAsync(ct);
            File.Delete(messages);
        }
        await RemoveAsync();
        using var finished = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var end = limit is { } time ? EndAsync(time, finished.Token) : Task.CompletedTask;
        try
        {
            var environment = place.Environment(recoveryKey);
            // The network of the server itself, so an address in a private network works as well.
            var (exit, output, error) = await Shell.RunAsync("docker", ["run", "--rm", "--name", Container, "--network", "host", "--volume", Path.Combine(folder, "cache") + ":/cache", "--volume", Ssh + ":/root/.ssh",
                .. environment.Keys.SelectMany(name => new[] { "--env", name }), .. container, Image, "--cache-dir", "/cache", "--retry-lock", "5m",
                .. place.IsSftp ? new[] { "--option", "sftp.args=-E /root/.ssh/messages" } : [], .. arguments], null, null, environment, ct);
            return (exit, output, place.IsSftp && File.Exists(messages) ? WithSsh(await File.ReadAllLinesAsync(messages, ct), error) : error);
        }
        finally
        {
            await finished.CancelAsync();
            await end;
            if (ct.IsCancellationRequested) await RemoveAsync();
        }
    }

    /// <summary>Removing the container ends the program, and what it said until then explains what is wrong.</summary>
    private static async Task EndAsync(TimeSpan limit, CancellationToken finished)
    {
        try { await Task.Delay(limit, finished); }
        catch (OperationCanceledException) { return; }
        await RemoveAsync();
    }

    private static Task RemoveAsync() => Shell.RunAsync("docker", ["rm", "--force", Container], null, null, null, CancellationToken.None);

    private async Task PrepareSshAsync(CancellationToken ct)
    {
        if (File.Exists(Path.Combine(Ssh, "id_ed25519.pub"))) return;
        Directory.CreateDirectory(Ssh, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.Delete(Path.Combine(Ssh, "new"));
        // The first connection decides which server is the right one. A key that changes later is refused.
        await NewFiles.WriteAsync(Path.Combine(Ssh, "config"), "Host *\n  StrictHostKeyChecking accept-new\n  BatchMode yes\n  ConnectTimeout 20\n  ServerAliveInterval 60\n", ct);
        await Shell.ReadAsync("docker", ["run", "--rm", "--network", "none", "--volume", Ssh + ":/root/.ssh", "--entrypoint", "ssh-keygen", Image,
            "-q", "-t", "ed25519", "-N", "", "-C", "packboat", "-f", "/root/.ssh/new"], ct: ct);
        // SSH doesn't use a key that others can read.
        File.SetUnixFileMode(Path.Combine(Ssh, "new"), UnixFileMode.UserRead | UnixFileMode.UserWrite);
        File.Move(Path.Combine(Ssh, "new"), Path.Combine(Ssh, "id_ed25519"), overwrite: true);
        File.Move(Path.Combine(Ssh, "new.pub"), Path.Combine(Ssh, "id_ed25519.pub"), overwrite: true);
    }
}
