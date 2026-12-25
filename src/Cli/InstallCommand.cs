using System.Net;

namespace Packboat.Cli;

internal sealed record InstallAnswers(string? Address, HttpsFrom? Https, string? Organization, string? Name, string? Email, BackupAnswers Backup);

internal static class InstallCommand
{
    public static async Task RunAsync(InstallAnswers given, CancellationToken ct)
    {
        var (only, installation) = await Installation.ChangeAsync(finished: false, ct);
        using var _ = only;
        if (installation.Finished) throw new CommandException($"Packboat is already installed. It runs at {PublicAddress.From(installation.Settings).Url}");
        if (installation.Settings.Has(Installation.Restoring)) throw new CommandException("A restore didn't finish here. Run this again: sudo packboat restore");
        if (installation.Orphaned) throw new CommandException(OrphanedMessage(installation));
        if (installation.Started) Console.WriteLine("Continuing an installation that didn't finish.\n");

        var https = given.Https ?? AskHttps();
        var address = Questions.Ask(given.Address, "--address", "Name for Packboat, such as packboat.example.com:", value => PublicAddress.Parse(value, https));
        await address.RequireNameAsync(ct);
        var organization = Questions.Ask(given.Organization, "--organization", "Name of your organization:", Questions.Text);
        var name = Questions.Ask(given.Name, "--name", "Your name:", Questions.Text);
        var email = Questions.Ask(given.Email, "--email", "Your email address:", SignIn.Email);

        await BackupCommand.AskPlaceAsync(installation, given.Backup, ct);

        // After an attempt that didn't finish, Packboat itself can use the ports.
        await RequireMachineAsync([.. address.Ports.Except(installation.Started ? PublicAddress.From(installation.Settings).Ports : [])], installation, ct);

        if (installation.Started && File.Exists(Path.Combine(installation.Data("database"), "portal.db"))) await RequireUnusedAsync(installation, ct);
        if (installation.Started) await StartOverAsync(installation, ct);

        Console.WriteLine($"\nInstalling Packboat {Installation.Version} in {installation.Folder}");
        await installation.WriteAsync(address, await Machine.DockerGroupAsync(ct), ct);
        await installation.ProtectDataAsync(ct);
        var compose = new Compose(installation);
        await compose.StartAsync(ct);

        Console.WriteLine("\nCreating your account and organization");
        var signIn = new SignIn(compose);
        var password = Secrets.OneTimePassword();
        var account = await signIn.AddAsync(email, name, password, ct);
        await compose.ChangeDatabaseAsync("create-organization", new { organization, subject = account, name, email }, ct);

        // Nobody sees the password again. So this comes before the installation counts as finished, and before the certificate, which can take minutes.
        UserCommands.ShowPassword(address, email, password);
        installation.Settings["PACKBOAT_INSTALLED"] = "yes";
        installation.Save();
        await BackupCommand.PrepareAsync(installation, ct);
        try { await Front.ReportAsync(address, ct); }
        catch (OperationCanceledException) { throw new CommandException("Packboat is installed. To check its address again, run: sudo packboat status"); }
        await BackupCommand.FirstAsync(installation, ct);
    }

    /// <summary>
    /// A Packboat that is in use keeps running while it is asked. Only then does everything that can save something stop, and the question is repeated,
    /// because whatever someone saved in between would be lost.
    /// </summary>
    private static async Task RequireUnusedAsync(Installation installation, CancellationToken ct)
    {
        var compose = new Compose(installation);
        try
        {
            await compose.ChangeDatabaseAsync("require-unused", null, ct);
            await compose.StopAsync(ct, "portal", "worker");
            await compose.ChangeDatabaseAsync("require-unused", null, ct);
        }
        catch (CommandException error)
        {
            throw new CommandException($"{error.Message}\nNothing was deleted. If this Packboat worked before, add the line PACKBOAT_INSTALLED=yes to {installation.Folder}/.env, " +
                $"and run: sudo docker compose --project-directory {installation.Folder} up --detach");
        }
    }

    public static string OrphanedMessage(Installation installation) => $"There is data of a Packboat in {installation.Data("")}, but its passwords and keys in {installation.Folder}/.env are gone. " +
        "Nothing was changed. If you have a backup, move that folder away and run: sudo packboat restore";

    /// <summary>
    /// Removes the databases of an attempt that didn't finish. One that was interrupted while it was made can stay broken, and nothing in them is needed.
    /// </summary>
    private static async Task StartOverAsync(Installation installation, CancellationToken ct)
    {
        if (File.Exists(Path.Combine(installation.Folder, "compose.yaml"))) await new Compose(installation).RunAsync(ct, null, "down", "--remove-orphans");
        foreach (var name in new[] { "database", "keycloak" })
            if (Directory.Exists(installation.Data(name))) Directory.Delete(installation.Data(name), recursive: true);
    }

    private static HttpsFrom AskHttps() => Questions.Ask(null, "--https", "Can people open this server from the internet? (yes/no)", value => value.Trim().ToLowerInvariant() switch
    {
        "y" or "yes" => HttpsFrom.Caddy,
        "n" or "no" => HttpsFrom.Proxy,
        _ => throw new CommandException("Enter yes or no. With no, something like Tailscale Serve has to supply HTTPS.")
    });

    public static async Task RequireMachineAsync(IPEndPoint[] ports, Installation installation, CancellationToken ct, int disk = 20)
    {
        var machine = await Machine.InspectAsync(installation.Folder, ports, ct);
        if (machine.Problems(disk).ToArray() is { Length: > 0 } problems)
            throw new CommandException("This server isn't ready yet:\n" + string.Concat(problems.Select(problem => $"  - {problem}\n")).TrimEnd());
        foreach (var warning in machine.Warnings()) Console.WriteLine("Warning: " + warning);
    }
}
