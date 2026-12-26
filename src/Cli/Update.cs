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
            else
            {
                // First, because it can fill the disk. The next attempt also removes it.
                try { RemoveUnfinishedCopy(); }
                catch (Exception problem) when (problem is IOException or UnauthorizedAccessException) { }
                await compose.StartAsync(CancellationToken.None);
            }
            throw new CommandException("The update didn't work. Nothing is lost.");
        }
        await FinishAsync();
    }

    /// <summary>
    /// Continues an update that was interrupted. The new release may already have run for days, so going back could lose work, and
    /// only a person can decide that.
    /// </summary>
    /// <param name="yes">Whether that person already agreed to lose it.</param>
    public async Task ContinueAsync(bool goBack, bool yes, CancellationToken ct)
    {
        if (!Started)
        {
            await GoBackAsync();
            if (!goBack) Console.WriteLine("To try the update again, run: sudo packboat update");
            return;
        }
        var version = installation.Settings["PACKBOAT_VERSION"];
        // This folder doesn't change any more after the copy.
        var copied = $"{Directory.GetLastWriteTimeUtc(Before.Data("")):yyyy-MM-dd HH:mm} UTC";
        if (goBack)
        {
            if (!yes && !Questions.Ask(null, "--yes", $"Packboat {VersionBefore} comes back as it was at {copied}. What changed in Packboat after that moment is lost. Go back? (yes)", answer => answer.Trim())
                .Equals("yes", StringComparison.OrdinalIgnoreCase)) throw new CommandException("Nothing was changed.");
            await GoBackAsync();
            return;
        }
        Console.WriteLine($"Finishing the update to Packboat {version}");
        try { await StartAsync(checkAddress: true, ct); }
        catch (CommandException error)
        {
            throw new CommandException($"{error.Message}\nSolve this and run the same command again. Or go back to Packboat {VersionBefore} as it was at {copied}: sudo packboat update --go-back\n" +
                "What changed in Packboat after that moment is lost then.");
        }
        await FinishAsync();
    }

    /// <summary>
    /// Whether the new release may have run. The version in .env changes right before it starts, and going back restores that version
    /// before it touches any data. Once somebody gave it up, it only goes back.
    /// </summary>
    public bool Started => installation.Settings["PACKBOAT_VERSION"] != VersionBefore && !File.Exists(GivenUp);

    /// <summary>Remembers the decision to go back, so an interruption doesn't start the new release again.</summary>
    public void GiveUp() => File.WriteAllText(GivenUp, "");
    private string GivenUp => Path.Combine(installation.BeforeUpdate, "given-up");

    /// <summary>A copy that was interrupted is worthless, and can take the space that the next attempt needs.</summary>
    public void RemoveUnfinishedCopy()
    {
        if (Directory.Exists(Copying)) Directory.Delete(Copying, recursive: true);
    }
    private string Copying => Path.Combine(Folder, "copying");

    /// <summary>
    /// The worker comes after everything it needs, because it can change Azure and that can't be undone. Caddy comes last. Until then
    /// nobody can save something that going back would throw away.
    /// </summary>
    private async Task StartAsync(bool checkAddress, CancellationToken ct)
    {
        var address = PublicAddress.From(installation.Settings);
        await installation.WriteAsync(address, await Machine.DockerGroupAsync(ct), ct);
        await installation.ProtectDataAsync(ct);
        await compose.StartAsync(ct, [.. Compose.Services.Except(["worker", "caddy"])]);
        await File.WriteAllTextAsync(WorkerStarted, "", ct);
        await compose.StartAsync(ct, "worker");
        ct.ThrowIfCancellationRequested();
        // Ctrl+C has no effect from here on, because people can already use it. An address that doesn't work is still undone: then nobody could.
        await compose.StartAsync(CancellationToken.None);
        if (checkAddress && await address.WaitAsync(CancellationToken.None) is { } problem) throw new CommandException($"{address.Url} doesn't work: {problem}");
    }

    /// <summary>A file that says that the new worker may have changed something in Azure.</summary>
    private string WorkerStarted => Path.Combine(installation.BeforeUpdate, "worker-started");

    private async Task FinishAsync()
    {
        var old = VersionBefore;
        await ForgetAsync();
        await BackupCommand.SetUpAfterUpdateAsync(installation);
        // About a gigabyte. The next update downloads its own.
        await Shell.RunAsync("docker", ["image", "rm", .. new[] { "portal", "worker", "runner" }.Select(name => $"{Installation.Images}/packboat-{name}:{old}")], null, null, null, CancellationToken.None);
    }

    /// <summary>Brings back the release from before the update, with its data. It can run again when it was interrupted.</summary>
    private async Task GoBackAsync()
    {
        var ct = CancellationToken.None;
        var before = Before;
        var version = VersionBefore;
        var workerStarted = File.Exists(WorkerStarted);
        Console.WriteLine($"Going back to Packboat {version}");
        try
        {
            GiveUp();
            if (workerStarted)
            {
                // A new release that is broken may not be able to say what it is doing.
                try { await new Worker(compose).StopAsync(ct); }
                catch (CommandException error) { Console.WriteLine(error.Message); }
            }
            // First these files, because Docker Compose can't do anything with one that is half written.
            foreach (var name in Installation.Files) await PutBackAsync(name);
            await compose.RunAsync(ct, null, "down", "--remove-orphans");
            // From here on the data is incomplete, and the old version in this file says that it has to be put back.
            await PutBackAsync(Installation.SettingsFile);
            await SyncAsync();
            foreach (var folder in Directory.GetDirectories(before.Data("")))
            {
                var data = installation.Data(Path.GetFileName(folder));
                if (Directory.Exists(data)) Directory.Delete(data, recursive: true);
                await CopyAsync(folder, data, ct);
            }
            // The new worker may have done this work, or half of it. Doing it again could undo what happened since.
            if (workerStarted) await compose.ChangeDatabaseAsync("stop-unfinished-work", null, ct);
            // Before the old release starts, because putting the copy back once more would lose what people do in it.
            await ForgetAsync();
        }
        catch (Exception error) when (error is CommandException or IOException or UnauthorizedAccessException)
        {
            throw new CommandException($"{error.Message}\nPackboat is down until this is solved. Then run: sudo packboat update");
        }
        var restored = Installation.Require();
        await new Compose(restored).StartAsync(ct);
        Console.WriteLine($"Packboat {version} works again, as it was before the update.");
        if (workerStarted) await AzureCommand.ReportUnknownAsync(restored, ct);

        async Task PutBackAsync(string name)
        {
            var file = Path.Combine(installation.Folder, name);
            await CopyAsync(Path.Combine(before.Folder, name), file + ".new", ct);
            File.Move(file + ".new", file, overwrite: true);
        }
    }

    private static IEnumerable<string> Files => Installation.Files.Append(Installation.SettingsFile);

    private async Task KeepAsync(CancellationToken ct)
    {
        RemoveUnfinishedCopy();
        var copy = new Installation(Copying);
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
        try { if (!await Shell.ShowAsync("docker", ["compose", "pull", .. Shell.Quiet("--quiet"), "--policy", "missing"], next.Folder, ct)) throw new CommandException("The images of the new release couldn't be downloaded. Nothing was changed."); }
        finally { Directory.Delete(next.Folder, recursive: true); }
    }
}
