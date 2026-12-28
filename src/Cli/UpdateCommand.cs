namespace Packboat.Cli;

/// <summary>
/// Every release updates to itself. So the installed command only downloads the newest one and runs its update, and that one knows
/// which files and images belong to it.
/// </summary>
internal static class UpdateCommand
{
    /// <param name="goBack">Gives up an update that was interrupted.</param>
    /// <param name="yes">Goes back without asking.</param>
    public static async Task RunAsync(bool goBack, bool yes, CancellationToken ct)
    {
        var current = Installation.Require();
        var version = current.Settings["PACKBOAT_VERSION"];
        // Only a release itself knows how to finish its update. An update that was interrupted can also leave an older command here.
        if (!goBack && BelongsToAnother(current))
        {
            await HandOverAsync(version, current, ct);
            return;
        }
        if (goBack) RequireUnfinished(current);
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
        // Another command can have changed that while this one waited.
        if (goBack) RequireUnfinished(installation);
        else if (BelongsToAnother(installation)) throw new CommandException("Another update ran meanwhile. Run the same command again.");
        if (installation.Updating)
        {
            await new Update(installation).ContinueAsync(goBack, yes, ct);
            return;
        }
        version = installation.Settings["PACKBOAT_VERSION"];
        if (!StatusCommand.Newer(Installation.Version, version)) return;
        new Update(installation).RemoveUnfinishedCopy();
        await InstallCommand.RequireMachineAsync([], installation, ct, disk: 5);
        Console.WriteLine($"Updating Packboat from {version} to {Installation.Version}");
        var backup = new Backup(installation);
        if (backup.Place is null) Console.WriteLine("Warning: there are no backups. An update that doesn't start is undone, but nothing helps when this server breaks.");
        else
        {
            // This works also when the installed release doesn't.
            if (installation.Settings.SignInWith() is SignInWith.Keycloak) await new Compose(installation).StartAsync(ct, "keycloak-database");
            await backup.RunAsync(ct);
        }
        await new Update(installation).RunAsync(ct);
        Console.WriteLine($"\nPackboat {Installation.Version} works.");
    }

    private static void RequireUnfinished(Installation installation)
    {
        if (!installation.Updating) throw new CommandException("There is no unfinished update. To go back to an older release, restore a backup from before the update.");
    }

    private static bool BelongsToAnother(Installation installation)
    {
        var version = installation.Settings["PACKBOAT_VERSION"];
        return installation.Updating ? new Update(installation).Started && version != Installation.Version : StatusCommand.Newer(version, Installation.Version);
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
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        var download = new ReleaseDownload(http, installation.Folder);
        var command = await download.GetAsync(version, ct);
        // It stops by itself after Ctrl+C, because it may have to go back first.
        var worked = await Shell.ShowAsync(command, ["update"], installation.Folder, CancellationToken.None, alone: false);
        if (!worked) throw new CommandException($"Packboat {version} was not installed.");
        download.Clear();
    }
}
