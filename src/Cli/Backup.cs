using System.Text.Json;

namespace Packboat.Cli;

/// <summary>What the portal shows about the backup. It has no secrets.</summary>
/// <param name="Damaged">Whether the last check found that something is missing.</param>
internal sealed record BackupStatus(string Place, DateTime? LastUtc, DateTime? CleanedUtc, bool Damaged = false)
{
    public bool Late => LastUtc is null || LastUtc < DateTime.UtcNow.AddDays(-1);
}

/// <summary>Makes the backups of an installation.</summary>
internal sealed class Backup(Installation installation)
{
    private const UnixFileMode OnlyRoot = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private readonly Compose compose = new(installation);

    private string Folder => FolderIn(installation.Folder);
    private string Copy => Path.Combine(Folder, "copy");
    private string StatusFile => Path.Combine(Folder, "status", "status.json");

    public BackupPlace? Place => BackupPlace.From(installation.Settings);
    public string RecoverySheet => Place!.RecoverySheet(installation.Settings["PACKBOAT_BACKUP_KEY"]);
    public BackupStatus? Status => File.Exists(StatusFile) ? JsonSerializer.Deserialize<BackupStatus>(File.ReadAllText(StatusFile), JsonSerializerOptions.Web) : null;

    public static string FolderIn(string installation) => Path.Combine(installation, "backup");

    public static void CreateFolders(string installation)
    {
        Directory.CreateDirectory(FolderIn(installation), OnlyRoot);
        // The portal reads this one, whatever the server allows for new files.
        File.SetUnixFileMode(Directory.CreateDirectory(Path.Combine(FolderIn(installation), "status")).FullName, OnlyRoot | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    /// <summary>Checks the place before saving it, so a typing mistake never replaces a place that works.</summary>
    public async Task UseAsync(BackupPlace place, CancellationToken ct)
    {
        Console.WriteLine($"Checking {place.Address}");
        CreateFolders(installation.Folder);
        // First of all, because an attempt that stops halfway can already have used it.
        installation.Settings.Add("PACKBOAT_BACKUP_KEY", Secrets.Random);
        installation.Save();
        await new Restic(Folder, place, installation.Settings["PACKBOAT_BACKUP_KEY"]).PrepareAsync(ct);
        place.Save(installation.Settings);
        installation.Save();
        if (Status?.Place != place.Address) WriteStatus(new(place.Address, null, null));
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var place = Place ?? throw new CommandException($"There is no place for backups yet. Choose one with: sudo packboat backup --to <place>\nA place is {BackupPlace.Forms}");
        var restic = new Restic(Folder, place, installation.Settings["PACKBOAT_BACKUP_KEY"]);
        await CopyAsync(ct);
        // Packages, plans and logs never change after they are written. They are read after the database was copied, so everything it refers to is there.
        await restic.SaveAsync(installation.Settings["PACKBOAT_VERSION"], new Dictionary<string, string>
            { ["copy"] = Copy, ["artifacts"] = installation.Data("artifacts"), ["portal"] = installation.Data("portal") }, ct);
        var status = new BackupStatus(place.Address, DateTime.UtcNow, Status?.CleanedUtc, Status?.Damaged ?? false);
        WriteStatus(status);

        if (status.CleanedUtc > DateTime.UtcNow.AddDays(-1)) await restic.ForgetOldAsync(ct);
        else
        {
            try { await restic.CleanAsync(ct); }
            catch (CommandException)
            {
                WriteStatus(status with { Damaged = true });
                throw;
            }
            WriteStatus(status with { CleanedUtc = DateTime.UtcNow, Damaged = false });
        }
        if (installation.Settings.Find("PACKBOAT_BACKUP_NOTIFY") is { } address) await NotifyAsync(address, ct);
        Console.WriteLine($"Backed up to {place.Address}");
    }

    /// <summary>
    /// Copies what changes: the two databases, Pulumi's record of what exists in Azure, and the settings. They have to fit together,
    /// so the worker is off meanwhile. The website stays up, and an image that is being built is not interrupted.
    /// </summary>
    private async Task CopyAsync(CancellationToken ct)
    {
        try
        {
            await StopWorkerAsync(ct);
            if (Directory.Exists(Copy)) Directory.Delete(Copy, recursive: true);
            Directory.CreateDirectory(Copy, OnlyRoot);
            await compose.ChangeDatabaseAsync("copy-database", null, ct);
            File.Move(Path.Combine(installation.Data("database"), "copy.db"), Path.Combine(Copy, "portal.db"));
            await Shell.ReadAsync("cp", ["-a", installation.Data("pulumi"), Path.Combine(Copy, "pulumi")], ct: ct);
            await File.WriteAllTextAsync(Path.Combine(Copy, "keycloak.sql"), await compose.RunAsync(ct, null, "exec", "-T", "keycloak-database", "pg_dump", "-U", "keycloak", "keycloak"), ct);
            foreach (var name in new[] { Installation.SettingsFile, Installation.OverrideFile, AzureConnections.FileName })
                if (File.Exists(Path.Combine(installation.Folder, name))) File.Copy(Path.Combine(installation.Folder, name), Path.Combine(Copy, name));
        }
        finally { await compose.ResumeAsync("worker"); }
    }

    /// <summary>A deployment that is going on finishes first. Nothing is lost when one starts at the wrong moment, but it would take longer.</summary>
    private async Task StopWorkerAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMinutes(90);
        for (var said = false; ; said = true)
        {
            if (!await IsDeployingAsync(ct))
            {
                await compose.StopAsync(ct, "worker");
                if (!await IsDeployingAsync(ct)) return;
                await compose.ResumeAsync("worker");
            }
            if (DateTime.UtcNow > deadline) throw new CommandException("A deployment has been going on for more than 90 minutes, so there is no backup now.");
            if (!said) Console.WriteLine("Waiting for a deployment to finish.");
            await Task.Delay(TimeSpan.FromSeconds(15), ct);
        }
    }

    private async Task<bool> IsDeployingAsync(CancellationToken ct) => (await compose.ChangeDatabaseAsync("is-deploying", null, ct)).Trim() == "yes";

    /// <summary>A monitoring service then warns when backups stop, also when this whole server is gone.</summary>
    private static async Task NotifyAsync(string address, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        try { (await http.GetAsync(address, ct)).EnsureSuccessStatusCode(); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            Console.WriteLine("Warning: the backup worked, but the monitoring address didn't answer.");
        }
    }

    private void WriteStatus(BackupStatus status)
    {
        File.WriteAllText(StatusFile + ".new", JsonSerializer.Serialize(status, JsonSerializerOptions.Web));
        File.SetUnixFileMode(StatusFile + ".new", UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
        File.Move(StatusFile + ".new", StatusFile, overwrite: true);
    }
}
