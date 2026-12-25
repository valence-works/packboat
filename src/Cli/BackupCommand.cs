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
        // Every time, so running it by hand also repairs a schedule that is missing.
        if (backup.Place is not null) await ScheduleAsync(ct);
        await backup.RunAsync(ct);
    }

    /// <summary>Asks at the start of an installation, so a mistake shows before anything is installed.</summary>
    public static async Task AskPlaceAsync(Installation installation, BackupAnswers given, CancellationToken ct)
    {
        while (true)
        {
            var address = Questions.Ask(given.To, "--backup-to", $"Where do backups go? {BackupPlace.Forms}, or none:", Questions.Text);
            if (address == "none") return;
            try
            {
                await new Backup(installation).UseAsync(BackupPlace.Ask(address, given.User), ct);
                return;
            }
            catch (CommandException error) when (given.To is null) { Console.WriteLine(error.Message); }
        }
    }

    /// <summary>What has to be there from the start: the command under its own name, the hourly backup and the recovery sheet.</summary>
    public static async Task PrepareAsync(Installation installation, CancellationToken ct)
    {
        await Machine.InstallCommandAsync(ct);
        var backup = new Backup(installation);
        if (backup.Place is null)
        {
            Console.WriteLine("\nWarning: there are no backups. If this server breaks, everything in Packboat is gone. Choose a place with: sudo packboat backup --to <place>");
            return;
        }
        await ScheduleAsync(ct);
        Console.WriteLine(backup.RecoverySheet);
    }

    /// <summary>After an update, the command and the schedule belong to the new release.</summary>
    public static async Task RefreshAsync(Installation installation, CancellationToken ct)
    {
        await Machine.InstallCommandAsync(ct);
        if (new Backup(installation).Place is not null) await ScheduleAsync(ct);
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
            Console.WriteLine($"Warning: there is no backup yet. {error.Message}\nPackboat works, and tries again every hour. To try it now, run: sudo packboat backup");
        }
    }

    private static async Task ScheduleAsync(CancellationToken ct)
    {
        if (!Directory.Exists("/run/systemd/system"))
        {
            Console.WriteLine("Warning: this server has no systemd, so backups don't happen by themselves. Run \"packboat backup\" every hour, for example with cron.");
            return;
        }
        foreach (var name in new[] { "packboat-backup.service", Timer }) await File.WriteAllTextAsync("/etc/systemd/system/" + name, Installation.Read(name), ct);
        await Shell.ReadAsync("systemctl", ["daemon-reload"], ct: ct);
        await Shell.ReadAsync("systemctl", ["enable", "--now", Timer], ct: ct);
    }
}
