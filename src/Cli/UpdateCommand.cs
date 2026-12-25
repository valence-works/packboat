using System.Security.Cryptography;

namespace Packboat.Cli;

/// <summary>
/// Every release updates to itself. So the installed command only downloads the newest one and runs its update, and that one knows
/// which files and images belong to it.
/// </summary>
internal static class UpdateCommand
{
    private const string Releases = "https://github.com/valence-works/packboat/releases";

    public static async Task<int> RunAsync(CancellationToken ct)
    {
        var installed = Installation.Require();
        if (!installed.Updating && !Newer(Installation.Version, installed.Settings["PACKBOAT_VERSION"]))
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.Add("User-Agent", "packboat");
            var newest = await StatusCommand.NewestAsync(http, ct) ?? throw new CommandException($"Couldn't find the newest release. This server has to reach {Releases}");
            if (Newer(newest, installed.Settings["PACKBOAT_VERSION"]))
            {
                var command = await DownloadAsync(http, newest, installed.Folder, ct);
                // It stops by itself after Ctrl+C, because it may have to go back first.
                var worked = await Shell.ShowAsync(command, ["update"], installed.Folder, CancellationToken.None);
                Directory.Delete(Path.GetDirectoryName(command)!, recursive: true);
                return worked ? 0 : 1;
            }
            // An update that stopped at its very end left the old command here.
            if (Installation.Version == installed.Settings["PACKBOAT_VERSION"]) await Machine.InstallCommandAsync(ct);
            Console.WriteLine($"Packboat {installed.Settings["PACKBOAT_VERSION"]} is the newest release.");
            return 0;
        }

        var (only, installation) = await Installation.ChangeAsync(finished: true, ct, updating: true);
        using var _ = only;
        if (installation.Updating)
        {
            Console.WriteLine("An earlier update didn't finish.");
            await new Update(installation).GoBackAsync();
            Console.WriteLine("To try the update again, run: sudo packboat update");
            return 1;
        }
        var before = installation.Settings["PACKBOAT_VERSION"];
        if (!Newer(Installation.Version, before)) return 0;
        await InstallCommand.RequireMachineAsync([], installation, ct);
        Console.WriteLine($"Updating Packboat from {before} to {Installation.Version}");
        var backup = new Backup(installation);
        if (backup.Place is null) Console.WriteLine("Warning: there are no backups. An update that doesn't start is undone, but nothing helps when this server breaks.");
        else await backup.RunAsync(ct);
        await new Update(installation).RunAsync(ct);
        await BackupCommand.RefreshAsync(installation, ct);
        Console.WriteLine($"\nPackboat {Installation.Version} works.");
        return 0;
    }

    private static bool Newer(string available, string installed) => StatusCommand.Newer(available, installed);

    private static async Task<string> DownloadAsync(HttpClient http, string version, string folder, CancellationToken ct)
    {
        Console.WriteLine($"Downloading Packboat {version}");
        var target = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "update", "command"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName, "packboat");
        try
        {
            var expected = (await http.GetStringAsync($"{Releases}/download/v{version}/packboat.sha256", ct)).Split(' ')[0];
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
