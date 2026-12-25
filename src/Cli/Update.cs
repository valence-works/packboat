namespace Packboat.Cli;

/// <summary>
/// Replaces a release by this one, with a way back. A new release can change the databases, and an older one can't read those any more.
/// So while everything is off, it copies them. The copy exists exactly as long as the new release isn't known to work.
/// </summary>
internal sealed class Update(Installation installation)
{
    /// <summary>What a release can change: the databases, and Pulumi's record that belongs to them.</summary>
    private static readonly string[] Data = ["database", "keycloak", "pulumi"];
    private const UnixFileMode OnlyRoot = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private readonly Compose compose = new(installation);
    private string Folder => Path.Combine(installation.Folder, "update");
    private Installation Before => new(installation.BeforeUpdate);
    private string VersionBefore => Before.Settings["PACKBOAT_VERSION"];

    public async Task RunAsync(CancellationToken ct)
    {
        var address = PublicAddress.From(installation.Settings);
        // The website stays up while the images are downloaded.
        await DownloadImagesAsync(address, ct);
        var worked = await address.ProblemAsync(ct) is null;
        try
        {
            await new Worker(compose).StopAsync(ct);
            await compose.StopAsync(ct);
            await KeepAsync(ct);
            await StartAsync(worked, ct);
        }
        catch (Exception error)
        {
            Console.WriteLine($"\n{(error is OperationCanceledException ? "The update was stopped." : error.Message)}");
            if (installation.Updating) await GoBackAsync();
            else await compose.StartAsync(CancellationToken.None);
            throw new CommandException("The update didn't work. Nothing is lost.");
        }
        await FinishAsync();
    }

    /// <summary>
    /// Continues an update that was interrupted. The new release may already have run for a while, so going back could lose work, and
    /// only a person can decide that.
    /// </summary>
    public async Task ContinueAsync(bool goBack, CancellationToken ct)
    {
        // The release in .env is the first thing that changes in an update, and the last thing when going back.
        var version = installation.Settings["PACKBOAT_VERSION"];
        if (!goBack && version == Installation.Version && version != VersionBefore)
        {
            Console.WriteLine($"Finishing the update to Packboat {version}");
            try { await StartAsync(checkAddress: false, ct); }
            catch (CommandException error)
            {
                throw new CommandException($"{error.Message}\nTo go back to Packboat {VersionBefore} as it was at {Directory.GetLastWriteTimeUtc(installation.BeforeUpdate):yyyy-MM-dd HH:mm} UTC, " +
                    "run: sudo packboat update --go-back\nWhat changed in Packboat after that moment is lost then.");
            }
            await FinishAsync();
            return;
        }
        await GoBackAsync();
        if (!goBack) Console.WriteLine("To try the update again, run: sudo packboat update");
    }

    /// <summary>The worker comes last. It can change Azure, and that can't be undone.</summary>
    private async Task StartAsync(bool checkAddress, CancellationToken ct)
    {
        var address = PublicAddress.From(installation.Settings);
        await installation.WriteAsync(address, await Machine.DockerGroupAsync(ct), ct);
        await installation.ProtectDataAsync(ct);
        await compose.StartAsync(ct, [.. Compose.Services.Where(name => name != "worker")]);
        if (checkAddress && await address.WaitAsync(ct) is { } problem) throw new CommandException($"{address.Url} doesn't work any more: {problem}");
        await compose.StartAsync(ct);
    }

    private async Task FinishAsync()
    {
        var old = VersionBefore;
        await ForgetAsync();
        await BackupCommand.RefreshAsync(installation, CancellationToken.None);
        // About a gigabyte. The next update downloads its own.
        await Shell.RunAsync("docker", ["image", "rm", .. new[] { "portal", "worker", "runner" }.Select(name => $"{Installation.Images}/packboat-{name}:{old}")], null, null, null, CancellationToken.None);
    }

    /// <summary>Brings back the release from before the update, with its data. It can run again when it was interrupted.</summary>
    private async Task GoBackAsync()
    {
        var ct = CancellationToken.None;
        var before = Before;
        Console.WriteLine($"Going back to Packboat {VersionBefore}");
        try
        {
            // First the files, because Docker Compose can't do anything with one that is half written.
            foreach (var name in Files)
            {
                var file = Path.Combine(installation.Folder, name);
                await CopyAsync(Path.Combine(before.Folder, name), file + ".new", ct);
                File.Move(file + ".new", file, overwrite: true);
            }
            await compose.RunAsync(ct, null, "down", "--remove-orphans");
            foreach (var folder in Directory.GetDirectories(before.Data("")))
            {
                var data = installation.Data(Path.GetFileName(folder));
                if (Directory.Exists(data)) Directory.Delete(data, recursive: true);
                await CopyAsync(folder, data, ct);
            }
            await compose.StartAsync(ct);
        }
        catch (Exception error) when (error is CommandException or IOException or UnauthorizedAccessException)
        {
            throw new CommandException($"{error.Message}\nPackboat is down until this is solved. Then run: sudo packboat update");
        }
        var version = VersionBefore;
        await ForgetAsync();
        Console.WriteLine($"Packboat {version} works again, as it was before the update.");
    }

    private static IEnumerable<string> Files => Installation.Files.Append(Installation.SettingsFile);

    private async Task KeepAsync(CancellationToken ct)
    {
        var copy = new Installation(Path.Combine(Folder, "copying"));
        if (Directory.Exists(copy.Folder)) Directory.Delete(copy.Folder, recursive: true);
        Directory.CreateDirectory(copy.Folder, OnlyRoot);
        copy.CreateDataFolder();
        foreach (var name in Data) await CopyAsync(installation.Data(name), copy.Data(name), ct);
        foreach (var name in Files) await CopyAsync(Path.Combine(installation.Folder, name), Path.Combine(copy.Folder, name), ct);
        await SyncAsync();
        // Under its own name it is complete, and from then on the data may change.
        Directory.Move(copy.Folder, installation.BeforeUpdate);
        await SyncAsync();
    }

    private static Task<string> CopyAsync(string from, string to, CancellationToken ct) => Shell.ReadAsync("cp", ["-a", from, to], ct: ct);

    /// <summary>Waits until everything is on the disk, because the next step relies on it after a power cut.</summary>
    private static Task SyncAsync() => Shell.ReadAsync("sync", []);

    /// <summary>Another name first, because a copy that is half deleted must never be used.</summary>
    private async Task ForgetAsync()
    {
        await SyncAsync();
        var done = Path.Combine(Folder, "done");
        if (Directory.Exists(done)) Directory.Delete(done, recursive: true);
        Directory.Move(installation.BeforeUpdate, done);
        Directory.Delete(done, recursive: true);
    }

    /// <summary>Docker Compose reads the images from a folder with the new files, so nothing in the installation changes yet.</summary>
    private async Task DownloadImagesAsync(PublicAddress address, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder, OnlyRoot);
        var next = new Installation(Path.Combine(Folder, "next"), Settings.Parse(installation.Settings.ToString()));
        await next.WriteAsync(address, await Machine.DockerGroupAsync(ct), ct);
        try { if (!await Shell.ShowAsync("docker", ["compose", "pull", "--policy", "missing"], next.Folder, ct)) throw new CommandException("The images of the new release couldn't be downloaded. Nothing was changed."); }
        finally { Directory.Delete(next.Folder, recursive: true); }
    }
}
