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
    private string Before => installation.BeforeUpdate;

    public async Task RunAsync(CancellationToken ct)
    {
        var address = PublicAddress.From(installation.Settings);
        var before = installation.Settings["PACKBOAT_VERSION"];
        var group = await Machine.DockerGroupAsync(ct);
        // The website stays up while the images are downloaded.
        await DownloadImagesAsync(address, group, ct);
        var worked = await address.ProblemAsync(ct) is null;
        try
        {
            await new Worker(compose).StopAsync(ct);
            await compose.StopAsync(ct);
            await KeepAsync(ct);
            await installation.WriteAsync(address, group, ct);
            await installation.ProtectDataAsync(ct);
            await compose.StartAsync(ct);
            if (worked && await address.WaitAsync(ct) is { } problem) throw new CommandException($"{address.Url} doesn't work any more: {problem}");
        }
        catch (Exception error)
        {
            Console.WriteLine($"\n{(error is OperationCanceledException ? "The update was stopped." : error.Message)}");
            if (installation.Updating) await GoBackAsync();
            else await compose.StartAsync(CancellationToken.None);
            throw new CommandException("The update didn't work. Nothing is lost.");
        }
        Forget();
        // About a gigabyte. The next update downloads its own.
        await Shell.RunAsync("docker", ["image", "rm", .. new[] { "portal", "worker", "runner" }.Select(name => $"{Installation.Images}/packboat-{name}:{before}")], null, null, null, ct);
    }

    /// <summary>Brings back the release from before the update, with its data. It can run again when it was interrupted.</summary>
    public async Task GoBackAsync()
    {
        var ct = CancellationToken.None;
        var before = new Installation(Before);
        Console.WriteLine($"Going back to Packboat {before.Settings["PACKBOAT_VERSION"]}");
        try
        {
            await compose.RunAsync(ct, null, "down", "--remove-orphans");
            foreach (var name in Data)
            {
                if (Directory.Exists(installation.Data(name))) Directory.Delete(installation.Data(name), recursive: true);
                await CopyAsync(before.Data(name), installation.Data(name), ct);
            }
            foreach (var name in Files)
            {
                var file = Path.Combine(installation.Folder, name);
                await CopyAsync(Path.Combine(Before, name), file + ".new", ct);
                File.Move(file + ".new", file, overwrite: true);
            }
            await compose.StartAsync(ct);
        }
        catch (CommandException error)
        {
            throw new CommandException($"{error.Message}\nPackboat is down until this is solved. Then run: sudo packboat update");
        }
        Forget();
        Console.WriteLine($"Packboat {before.Settings["PACKBOAT_VERSION"]} works again, as it was before the update.");
    }

    private static IEnumerable<string> Files => Installation.Files.Append(Installation.SettingsFile);

    private async Task KeepAsync(CancellationToken ct)
    {
        var copy = new Installation(Path.Combine(Folder, "copying"));
        if (Directory.Exists(copy.Folder)) Directory.Delete(copy.Folder, recursive: true);
        Directory.CreateDirectory(copy.Folder, OnlyRoot);
        copy.CreateDataFolder();
        foreach (var name in Data) await CopyAsync(installation.Data(name), copy.Data(name), ct);
        foreach (var name in Files) File.Copy(Path.Combine(installation.Folder, name), Path.Combine(copy.Folder, name));
        await Shell.ReadAsync("sync", [], ct: ct);
        // Under its own name it is complete, and from then on the data may change.
        Directory.Move(copy.Folder, Before);
    }

    private static Task<string> CopyAsync(string from, string to, CancellationToken ct) => Shell.ReadAsync("cp", ["-a", from, to], ct: ct);

    /// <summary>Another name first, because a copy that is half deleted must never be used.</summary>
    private void Forget()
    {
        var done = Path.Combine(Folder, "done");
        if (Directory.Exists(done)) Directory.Delete(done, recursive: true);
        Directory.Move(Before, done);
        Directory.Delete(done, recursive: true);
    }

    /// <summary>Docker Compose reads the images from a folder with the new files, so nothing in the installation changes yet.</summary>
    private async Task DownloadImagesAsync(PublicAddress address, string group, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder, OnlyRoot);
        var next = new Installation(Path.Combine(Folder, "next"), Settings.Parse(installation.Settings.ToString()));
        await next.WriteAsync(address, group, ct);
        try { if (!await Shell.ShowAsync("docker", ["compose", "pull", "--policy", "missing"], next.Folder, ct)) throw new CommandException("The images of the new release couldn't be downloaded. Nothing was changed."); }
        finally { Directory.Delete(next.Folder, recursive: true); }
    }
}
