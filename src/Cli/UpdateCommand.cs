using System.Security.Cryptography;

namespace Packboat.Cli;

/// <summary>
/// Every release updates to itself. So the installed command only downloads the newest one and runs its update, and that one knows
/// which files and images belong to it.
/// </summary>
internal static class UpdateCommand
{
    private const string Releases = "https://github.com/valence-works/packboat/releases";

    /// <param name="goBack">Gives up an update that was interrupted.</param>
    /// <param name="yes">Goes back without asking.</param>
    public static async Task RunAsync(bool goBack, bool yes, CancellationToken ct)
    {
        var current = Installation.Require();
        var version = current.Settings["PACKBOAT_VERSION"];
        // Only a release itself knows how to finish its update. An update that was interrupted can also leave an older command here.
        if (!goBack && (current.Updating ? new Update(current).Started && version != Installation.Version : StatusCommand.Newer(version, Installation.Version)))
        {
            await HandOverAsync(version, current, ct);
            return;
        }
        if (goBack && !current.Updating) throw new CommandException("There is no unfinished update. To go back to an older release, restore a backup from before the update.");
        if (!current.Updating && !StatusCommand.Newer(Installation.Version, version))
        {
            await StartWhenOffAsync(ct);
            await Machine.InstallCommandAsync(ct);
            var newest = await StatusCommand.NewestAsync(ct) ?? throw new CommandException("Couldn't find the newest release. This server has to reach api.github.com");
            if (StatusCommand.Newer(newest, version)) await HandOverAsync(newest, current, ct);
            else Console.WriteLine($"Packboat {version} is the newest release.");
            return;
        }

        var (only, installation) = await Installation.ChangeAsync(finished: true, ct, updating: true);
        using var _ = only;
        if (installation.Updating)
        {
            await new Update(installation).ContinueAsync(goBack, yes, ct);
            return;
        }
        version = installation.Settings["PACKBOAT_VERSION"];
        if (!StatusCommand.Newer(Installation.Version, version)) return;
        await InstallCommand.RequireMachineAsync([], installation, ct, disk: 5);
        Console.WriteLine($"Updating Packboat from {version} to {Installation.Version}");
        var backup = new Backup(installation);
        if (backup.Place is null) Console.WriteLine("Warning: there are no backups. An update that doesn't start is undone, but nothing helps when this server breaks.");
        else
        {
            // This works also when the installed release doesn't.
            await new Compose(installation).StartAsync(ct, "keycloak-database");
            await backup.RunAsync(ct);
        }
        await new Update(installation).RunAsync(ct);
        Console.WriteLine($"\nPackboat {Installation.Version} works.");
    }

    /// <summary>An earlier attempt can have stopped while it turned everything off, also when only some of it was off. The rest needs the network, and the installed release doesn't.</summary>
    private static async Task StartWhenOffAsync(CancellationToken ct)
    {
        var (only, installation) = await Installation.ChangeAsync(finished: true, ct);
        using var _ = only;
        var compose = new Compose(installation);
        if ((await compose.StateAsync(ct)).All(service => service.State == "running")) return;
        try { await compose.StartAsync(ct); }
        // A newer release can be the solution.
        catch (CommandException error) { Console.WriteLine(error.Message); }
    }

    /// <summary>Lets the command of another release do its own update.</summary>
    private static async Task HandOverAsync(string version, Installation installation, CancellationToken ct)
    {
        var command = await DownloadAsync(version, installation.Folder, ct);
        // It stops by itself after Ctrl+C, because it may have to go back first.
        var worked = await Shell.ShowAsync(command, ["update"], installation.Folder, CancellationToken.None);
        // That command may have started yet another one, and cleaned up already.
        if (Path.GetDirectoryName(command) is { } folder && Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        if (!worked) throw new CommandException($"Packboat {version} was not installed.");
    }

    private static async Task<string> DownloadAsync(string version, string folder, CancellationToken ct)
    {
        Console.WriteLine($"Downloading Packboat {version}");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        var target = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "update", "command"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName, "packboat");
        try
        {
            var expected = (await http.GetStringAsync($"{Releases}/download/v{version}/packboat.sha256", ct)).Split(' ')[0];
            // It can be the program that runs now, and that can't be overwritten.
            File.Delete(target);
            await using (var file = File.Create(target))
            {
                await using var download = await http.GetStreamAsync($"{Releases}/download/v{version}/packboat", ct);
                await download.CopyToAsync(file, ct);
            }
            await using var written = File.OpenRead(target);
            if (!Convert.ToHexStringLower(await SHA256.HashDataAsync(written, ct)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new CommandException("The download is damaged. Run the same command again.");
        }
        catch (Exception error) when (error is HttpRequestException or IOException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new CommandException($"The download stopped: {error.Message}");
        }
        File.SetUnixFileMode(target, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return target;
    }
}
