namespace Packboat.Cli;

internal sealed record BackupAnswers(string? To, string? User, string? Notify = null);

internal static class BackupCommand
{
    private const string Timer = "packboat-backup.timer";

    public static async Task RunAsync(BackupAnswers given, bool sheet, CancellationToken ct)
    {
        if (sheet)
        {
            var current = new Backup(Installation.Require());
            Console.WriteLine(current.Place is null ? "There are no backups yet." : current.RecoverySheet);
            return;
        }
        if (given.Notify is not null && (!Uri.TryCreate(given.Notify, UriKind.Absolute, out var notify) || notify.Scheme != Uri.UriSchemeHttps))
            throw new CommandException("The address for --notify has to start with https://");
        var (only, installation) = await Installation.ChangeAsync(finished: true, ct);
        using var _ = only;
        var backup = new Backup(installation);
        if (given.Notify is not null)
        {
            installation.Settings["PACKBOAT_BACKUP_NOTIFY"] = given.Notify;
            installation.Save();
        }
        if (given.To is not null)
        {
            await backup.UseAsync(BackupPlace.Ask(given.To, given.User), ct);
            Console.WriteLine(backup.RecoverySheet);
        }
        // Every time, so running it by hand also repairs what is missing. The backup itself matters more than that.
        Exception? problem = null;
        if (backup.Place is not null)
            try { await SetUpAsync(installation, ct); }
            catch (Exception error) when (IsProblem(error)) { problem = error; }
        await backup.RunAsync(ct);
        if (problem is not null) throw new CommandException($"This backup worked, but the hourly ones are not set up. {problem.Message}");
    }

    /// <summary>Asks at the start of an installation, so a mistake shows before anything is installed.</summary>
    public static async Task AskPlaceAsync(Installation installation, BackupAnswers given, CancellationToken ct)
    {
        while (true)
        {
            var address = Questions.Ask(given.To, "--backup-to", $"Where do backups go? {BackupPlace.Forms}, or none:", Questions.Text);
            if (address == "none")
            {
                // An attempt that didn't finish can have chosen a place.
                if (new Backup(installation) is { Place: not null } earlier) earlier.Forget();
                return;
            }
            try
            {
                await new Backup(installation).UseAsync(BackupPlace.Ask(address, given.User), ct);
                return;
            }
            catch (CommandException error) when (given.To is null) { Console.WriteLine(error.Message); }
        }
    }

    /// <summary>What has to be there from the start: the command under its own name, the hourly backup and the recovery sheet.</summary>
    public static async Task PrepareAsync(Installation installation)
    {
        var backup = new Backup(installation);
        // Also after Ctrl+C at the end of an installation, because without this no backup is ever made.
        try { await SetUpAsync(installation, CancellationToken.None); }
        catch (Exception error) when (IsProblem(error))
        {
            // Packboat itself is ready by now, and starting over would throw away what someone already did in it.
            Console.WriteLine($"\nWarning: Packboat works, but {(backup.Place is null ? "its command is" : "the hourly backups are")} not set up. {error.Message}\nTo repair that, run: " +
                (backup.Place is null ? "sudo install packboat /usr/local/bin/" : "sudo ./packboat backup"));
        }
        if (backup.Place is null)
        {
            Console.WriteLine("\nWarning: there are no backups. If this server breaks, everything in Packboat is gone. Choose a place with: sudo packboat backup --to <place>");
            return;
        }
        Console.WriteLine(backup.RecoverySheet);
    }

    /// <summary>Makes the first backup right away, because a backup that was never made is only a plan. The installation itself is ready, so a failure is not an error.</summary>
    public static async Task FirstAsync(Installation installation, CancellationToken ct)
    {
        var backup = new Backup(installation);
        if (backup.Place is null) return;
        Console.WriteLine("\nMaking the first backup");
        try { await backup.RunAsync(ct); }
        catch (Exception error) when (error is CommandException or OperationCanceledException)
        {
            Console.WriteLine($"Warning: there is no backup yet. {error.Message}\nPackboat works. To try that again now, run: sudo ./packboat backup");
        }
    }

    /// <summary>Puts the command and the schedule of this release in place, also after an update.</summary>
    public static async Task SetUpAsync(Installation installation, CancellationToken ct)
    {
        // Another release doesn't replace the command of this installation.
        if (installation.Settings["PACKBOAT_VERSION"] == Installation.Version) await Machine.InstallCommandAsync(ct);
        if (new Backup(installation).Place is not null) await ScheduleAsync(ct);
    }

    /// <summary>The new release works by then, so a failure here is not a failed update.</summary>
    public static async Task SetUpAfterUpdateAsync(Installation installation)
    {
        try { await SetUpAsync(installation, CancellationToken.None); }
        catch (Exception error) when (IsProblem(error))
        {
            Console.WriteLine($"\nWarning: the new release works, but not everything around it is set up. {error.Message}\nTo repair that, run: sudo packboat update" +
                (new Backup(installation).Place is null ? "" : "\nAnd then: sudo packboat backup"));
        }
    }

    private static bool IsProblem(Exception error) => error is CommandException or IOException or UnauthorizedAccessException;

    private static async Task ScheduleAsync(CancellationToken ct)
    {
        if (!Directory.Exists("/run/systemd/system"))
        {
            Console.WriteLine("Warning: this server has no systemd, so backups don't happen by themselves. Run \"packboat backup\" every hour, for example with cron.");
            return;
        }
        foreach (var name in new[] { "packboat-backup.service", Timer }) await NewFiles.WriteAsync("/etc/systemd/system/" + name, Installation.Read(name), ct);
        await Shell.ReadAsync("systemctl", ["daemon-reload"], ct: ct);
        await Shell.ReadAsync("systemctl", ["enable", "--now", Timer], ct: ct);
    }
}
