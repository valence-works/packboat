using System.Reflection;

namespace Packboat.Cli;

/// <summary>The folder on the server that holds everything of Packboat: its settings, the Compose file and the data.</summary>
internal sealed class Installation
{
    public const string Images = "ghcr.io/valence-works";
    /// <summary>The user inside Packboat's own images.</summary>
    private const string AppUser = "1654:1654";
    private static readonly string[] AppFolders = ["database", "artifacts", "pulumi", "portal", "worker", "runner"];
    private static readonly string[] OtherFolders = ["caddy", "keycloak"];

    public static string Version { get; } = typeof(Installation).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    private static string Home => Environment.GetEnvironmentVariable(HomeVariable) ?? "/opt/packboat";

    public const string HomeVariable = "PACKBOAT_HOME";
    public const string SettingsFile = ".env", OverrideFile = "compose.override.yaml", LockFile = ".lock";
    /// <summary>In .env while a restore is going on. It says that the data here can be thrown away.</summary>
    public const string Restoring = "PACKBOAT_RESTORING";

    private readonly string file;

    public Installation(string folder, Settings? settings = null)
    {
        Folder = folder;
        file = Path.Combine(folder, SettingsFile);
        Settings = settings ?? (File.Exists(file) ? Settings.Parse(File.ReadAllText(file)) : new());
    }

    public string Folder { get; }
    public Settings Settings { get; }
    public bool Started => Settings.Has("PACKBOAT_VERSION");
    /// <summary>Whether there is data without the passwords and keys that belong to it. Nothing may write there.</summary>
    public bool Orphaned => !Started && Directory.Exists(Data(""));
    public bool Finished => Settings.Has("PACKBOAT_INSTALLED");
    /// <summary>The copy that an update makes. While it exists, nobody knows whether the data here is complete.</summary>
    public string BeforeUpdate => Path.Combine(Folder, "update", "before");
    public bool Updating => Directory.Exists(BeforeUpdate);
    /// <summary>Whether another command is changing this server now, such as the hourly backup.</summary>
    public bool Busy
    {
        get
        {
            try { using var _ = new FileStream(Path.Combine(Folder, LockFile), FileMode.Open, FileAccess.Read, FileShare.Read); }
            catch (FileNotFoundException) { return false; }
            catch (IOException) { return true; }
            return false;
        }
    }
    public string Data(string name) => Path.Combine(Folder, "data", name);

    /// <summary>Opens a working installation, for a command that changes nothing in .env.</summary>
    public static Installation Require()
    {
        RequireRoot();
        return RequireFinished(new(Home));
    }

    /// <summary>Opens the installation for a command that changes it. Other commands wait until this one is done, and only then read .env.</summary>
    public static async Task<(IDisposable Lock, Installation Installation)> ChangeAsync(bool finished, CancellationToken ct, bool updating = false)
    {
        RequireRoot();
        if (finished) RequireFinished(new(Home));
        var only = await LockAsync(Home, ct);
        try
        {
            var installation = finished ? RequireFinished(new(Home)) : new(Home);
            return updating || !installation.Updating ? (only, installation) : throw new CommandException("An update didn't finish. Run this first: sudo packboat update");
        }
        catch
        {
            only.Dispose();
            throw;
        }
    }

    private static Installation RequireFinished(Installation installation) => installation.Finished ? installation
        : throw new CommandException("Packboat is not installed on this server. Run: sudo packboat install");

    private static void RequireRoot()
    {
        if (!Environment.IsPrivilegedProcess) throw new CommandException("This command changes the server, so run it with sudo.");
    }

    /// <summary>Creates what an installation needs. Passwords and keys that exist stay the same.</summary>
    public async Task WriteAsync(PublicAddress address, string dockerGroup, CancellationToken ct)
    {
        address.Save(Settings);
        Settings["PACKBOAT_VERSION"] = Version;
        Settings["PACKBOAT_IMAGES"] = Images;
        Settings["PACKBOAT_DOCKER_GROUP"] = dockerGroup;
        Settings.Add("PACKBOAT_WORKSPACE_KEY", Secrets.Key);
        // An installation from before there was a choice.
        if (!Settings.Has("PACKBOAT_WEBSITE")) Settings.Choose(Settings.SignInWith(), null);
        // Also the ones for Keycloak when it isn't used, because Docker Compose warns about every name that it can't find.
        foreach (var secret in new[] { "CLIENT_SECRET", "RUNNER_TOKEN", "PULUMI_PASSPHRASE", "KEYCLOAK_DATABASE_PASSWORD", "KEYCLOAK_ADMIN_SECRET" })
            Settings.Add("PACKBOAT_" + secret, Secrets.Random);

        NewFiles.CreateFolder(Folder);
        Save();
        foreach (var name in Files)
        {
            // In one step, so an interruption never leaves half a file.
            var target = Path.Combine(Folder, name);
            await NewFiles.WriteAsync(target + ".new", Read(name), ct);
            File.Move(target + ".new", target, overwrite: true);
        }
        CreateDataFolder();
        foreach (var name in AppFolders.Concat(OtherFolders)) Directory.CreateDirectory(Data(name));
        Backup.CreateFolders(Folder);
    }

    /// <summary>Waits until no other packboat command changes this installation. A command that stops always lets go.</summary>
    internal static async Task<IDisposable> LockAsync(string folder, CancellationToken ct)
    {
        NewFiles.CreateFolder(folder);
        for (var waited = false; ; waited = true)
        {
            try { return new FileStream(Path.Combine(folder, LockFile), new FileStreamOptions
                { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }); }
            catch (IOException)
            {
                if (!waited) Console.Error.WriteLine("Waiting for another packboat command to finish.");
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
        }
    }

    public void CreateDataFolder() => Directory.CreateDirectory(Data(""), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

    /// <summary>Only the programs in Packboat's own images can open these folders.</summary>
    public async Task ProtectDataAsync(CancellationToken ct)
    {
        await Shell.ReadAsync("chown", ["-R", AppUser, .. AppFolders.Select(Data)], ct: ct);
        foreach (var name in AppFolders)
            File.SetUnixFileMode(Data(name), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public void Save() => WriteSecret(file, Settings.ToString());

    /// <summary>Replaces a file in one step, so a full disk or a power cut never leaves half of it with the only copy of a key.</summary>
    public static void WriteSecret(string file, string text)
    {
        var temporary = file + ".new";
        File.Delete(temporary);
        using (var stream = new FileStream(temporary, new FileStreamOptions
            { Mode = FileMode.CreateNew, Access = FileAccess.Write, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(text));
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, file, overwrite: true);
    }

    internal static readonly string[] Files = ["compose.yaml", "Caddyfile", "realm.json"];

    internal static string Read(string name)
    {
        using var reader = new StreamReader(typeof(Installation).Assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }
}
