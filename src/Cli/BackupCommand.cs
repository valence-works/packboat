namespace Packboat.Cli;

internal sealed record BackupAnswers(string? To, string? User, string? Notify = null);

internal static class BackupCommand
{
    private const string Timer = "packboat-backup.timer";

    public static async Task RunAsync(BackupAnswers given, bool sheet, CancellationToken ct)
    {
        var installation = Installation.Require();
        var backup = new Backup(installation);
        if (sheet)
        {
            Console.WriteLine(backup.Place is null ? "There are no backups yet." : backup.RecoverySheet);
            return;
        }
        using var only = await installation.LockAsync(ct);
        if (given.Notify is not null && (!Uri.TryCreate(given.Notify, UriKind.Absolute, out var notify) || notify.Scheme != Uri.UriSchemeHttps))
            throw new CommandException("The address for --notify has to start with https://");
        if (given.To is not null) await backup.UseAsync(BackupPlace.Ask(given.To, given.User), ct);
        if (given.Notify is not null)
        {
            installation.Settings["PACKBOAT_BACKUP_NOTIFY"] = given.Notify;
            installation.Save();
        }
        await backup.RunAsync(ct);
        if (given.To is null) return;
        await ScheduleAsync(ct);
        Console.WriteLine(backup.RecoverySheet);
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

    /// <summary>Makes the first backup right away, because a backup that was never made is only a plan.</summary>
    public static async Task StartAsync(Installation installation, CancellationToken ct)
    {
        var backup = new Backup(installation);
        Console.WriteLine();
        if (backup.Place is null)
        {
            Console.WriteLine("Warning: there are no backups. If this server breaks, everything in Packboat is gone. Choose a place with: sudo packboat backup --to <place>");
            return;
        }
        await backup.RunAsync(ct);
        await ScheduleAsync(ct);
        Console.WriteLine(backup.RecoverySheet);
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
