namespace Packboat.Cli;

internal sealed record RestoreAnswers(string? From, string? User, string? Backup, string? Address, HttpsFrom? Https, bool OldServerIsOff);

/// <summary>Brings an installation back on an empty server. An attempt that stops halfway starts over.</summary>
internal static class RestoreCommand
{
    public static async Task RunAsync(RestoreAnswers given, CancellationToken ct)
    {
        var (only, target) = await Installation.ChangeAsync(finished: false, ct);
        using var _ = only;
        if (target.Orphaned) throw new CommandException(InstallCommand.OrphanedMessage(target));
        if (target.Started && !target.Settings.Has(Installation.Restoring))
            throw new CommandException($"There is already a Packboat in {target.Folder}. Restore on an empty server, so nothing gets lost.\nIf a restore was cut short at its very end, everything is back already. Then run: {Start(target)}");
        await InstallCommand.RequireMachineAsync([], target, ct);

        var place = BackupPlace.Ask(Questions.Ask(given.From, "--from", $"Where are the backups? {BackupPlace.Forms}:", Questions.Text), given.User);
        var key = Questions.Secret("PACKBOAT_RECOVERY_KEY", "Recovery key:");
        Backup.CreateFolders(target.Folder);
        var restic = new Restic(Backup.FolderIn(target.Folder), place, key);
        var backups = await restic.ListAsync(ct);
        var backup = Choose(backups, given.Backup);
        Console.WriteLine($"\nRestoring the backup {backup.Id[..8]} of {backup.Time.UtcDateTime:yyyy-MM-dd HH:mm} UTC, made by Packboat {backup.Version}. What changed in Packboat after it is not in it.");
        if (backup.Version != Installation.Version)
            throw new CommandException($"Restore it with the command of that release: https://github.com/valence-works/packboat/releases/tag/v{backup.Version}\nThis is {Installation.Version}. You can update afterwards.");
        if (!given.OldServerIsOff)
            Questions.Ask<bool>(null, "--old-server-is-off", "Two Packboats that manage the same applications work against each other. Is the old server off for good? (yes)",
                answer => answer.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase) ? true : throw new CommandException("Turn it off first, then enter yes."));

        var installation = await FetchAsync(target, restic, backup, ct);
        var old = PublicAddress.From(installation.Settings);
        var address = given.Address is null ? old with { Https = given.Https ?? old.Https } : PublicAddress.Parse(given.Address, given.Https ?? old.Https);
        await address.RequireNameAsync(ct);
        // The recovery sheet can be newer than the settings in the backup.
        place.Save(installation.Settings);
        installation.Settings["PACKBOAT_BACKUP_KEY"] = key;
        await InstallCommand.RequireMachineAsync(address.Ports, installation, ct);
        await installation.WriteAsync(address, await Machine.DockerGroupAsync(ct), ct);
        await installation.ProtectDataAsync(ct);

        var compose = new Compose(installation);
        var signIn = installation.Settings.SignInWith();
        if (signIn is SignInWith.Keycloak)
        {
            await compose.StartAsync(ct, "keycloak-database");
            var accounts = Path.Combine(Fetched(target), "copy", "keycloak.sql");
            await compose.RunAsync(ct, await File.ReadAllTextAsync(accounts, ct), "exec", "-T", "keycloak-database", "psql", "--quiet", "--set", "ON_ERROR_STOP=1", "--output", "/dev/null", "-U", "keycloak", "keycloak");
            await compose.StartAsync(ct, "keycloak");
            await new KeycloakAccounts(compose).MoveAsync(address, ct);
            await compose.ChangeDatabaseAsync("move-members", null, ct);
        }
        await compose.ChangeDatabaseAsync("stop-unfinished-work", null, ct);
        // Caddy comes last. Until then nobody can save something that a repeated restore would throw away.
        await compose.StartAsync(ct, "runner", "portal", "worker");
        Directory.Delete(Fetched(target), recursive: true);
        await BackupCommand.PrepareAsync(installation);

        // From here on, restoring again is refused.
        installation.Settings.Remove(Installation.Restoring);
        installation.Settings["PACKBOAT_INSTALLED"] = "yes";
        installation.Save();
        try { await compose.StartAsync(ct); }
        catch (Exception error) when (error is CommandException or OperationCanceledException)
        {
            throw new CommandException($"{error.Message}\nEverything is restored, so don't restore again. To open Packboat, run: {Start(installation)}");
        }
        await Front.ReportAsync(address, ct);
        Console.WriteLine($"\nPackboat is back at {address.Url}." + signIn switch
        {
            SignInWith.Keycloak => " Everyone signs in with the same password and authenticator app.",
            SignInWith.Provider when address.Name != old.Name => $" Nobody can sign in until your provider allows these two addresses:\n{Provider.Addresses(address)}\n{Renewed}",
            SignInWith.Provider => $" Everyone signs in like before. {Renewed}",
            _ => ""
        });
        Console.WriteLine("Images that were built but not published are not in a backup. Build those again.");
        await KeyCommands.ReportRestoredAsync(installation, ct);
        await AzureCommand.ReportUnknownAsync(installation, ct);
        await BackupCommand.FirstAsync(installation, ct);
    }

    internal static Snapshot Choose(Snapshot[] backups, string? id) =>
        backups.LastOrDefault(backup => id is null || backup.Id.StartsWith(id, StringComparison.Ordinal))
        ?? throw new CommandException(id is null ? "There are no backups there." : $"There is no backup {id}. These are the newest:\n" +
            string.Join('\n', backups.TakeLast(20).Select(backup => $"  {backup.Id[..8]}  {backup.Time.UtcDateTime:yyyy-MM-dd HH:mm} UTC")));

    /// <summary>Downloads everything first, and then puts it in place.</summary>
    private static async Task<Installation> FetchAsync(Installation target, Restic restic, Snapshot backup, CancellationToken ct)
    {
        var fetched = Fetched(target);
        if (Directory.Exists(fetched)) Directory.Delete(fetched, recursive: true);
        Directory.CreateDirectory(fetched, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Console.WriteLine("Downloading the backup");
        await restic.RestoreAsync(backup.Id, fetched, ct);
        var copy = Path.Combine(fetched, "copy");

        Require(Installation.SettingsFile);
        var settings = Settings.Parse(await File.ReadAllTextAsync(Path.Combine(copy, Installation.SettingsFile), ct));
        foreach (var name in new[] { "portal.db", "pulumi" }) Require(name);
        if (settings.SignInWith() is SignInWith.Keycloak) Require("keycloak.sql");

        // What an earlier attempt left behind is a half restored copy of the same data.
        if (target.Settings.Has(Installation.Restoring))
        {
            if (File.Exists(Path.Combine(target.Folder, "compose.yaml"))) await new Compose(target).RunAsync(ct, null, "down", "--remove-orphans");
            if (Directory.Exists(target.Data(""))) Directory.Delete(target.Data(""), recursive: true);
            foreach (var name in new[] { Installation.OverrideFile, AzureConnections.FileName }) File.Delete(Path.Combine(target.Folder, name));
        }
        settings.Remove("PACKBOAT_INSTALLED");
        settings[Installation.Restoring] = "yes";
        var installation = new Installation(target.Folder, settings);
        installation.Save();

        installation.CreateDataFolder();
        Directory.CreateDirectory(installation.Data("database"));
        File.Move(Path.Combine(copy, "portal.db"), Path.Combine(installation.Data("database"), "portal.db"));
        Directory.Move(Path.Combine(copy, "pulumi"), installation.Data("pulumi"));
        foreach (var name in new[] { "artifacts", "portal" }) Directory.Move(Path.Combine(fetched, name), installation.Data(name));
        foreach (var name in new[] { Installation.OverrideFile, AzureConnections.FileName })
            if (File.Exists(Path.Combine(copy, name))) File.Move(Path.Combine(copy, name), Path.Combine(target.Folder, name), overwrite: true);
        return installation;

        void Require(string name)
        {
            if (!Path.Exists(Path.Combine(copy, name))) throw new CommandException($"This backup is not complete: {name} is missing. Choose another one with --backup.");
        }
    }

    private static string Start(Installation installation) => $"sudo docker compose --project-directory {installation.Folder} up --detach";

    private static string Fetched(Installation target) => Path.Combine(Backup.FolderIn(target.Folder), "restored");

    private const string Renewed = "If you renewed the client secret after this backup, run: sudo packboat provider";
}
