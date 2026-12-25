namespace Packboat.Cli;

internal sealed record InstallAnswers(string? Address, HttpsFrom? Https, string? Organization, string? Name, string? Email, BackupAnswers Backup);

internal static class InstallCommand
{
    public static async Task RunAsync(InstallAnswers given, CancellationToken ct)
    {
        Installation.RequireRoot();
        var installation = Installation.Current;
        if (installation.Finished) throw new CommandException($"Packboat is already installed. It runs at {PublicAddress.From(installation.Settings).Url}");
        if (installation.Settings.Has(Installation.Restoring)) throw new CommandException("A restore didn't finish here. Run this again: sudo packboat restore");
        using var only = await installation.LockAsync(ct);
        if (installation.Started) Console.WriteLine("Continuing an installation that didn't finish.\n");

        var https = given.Https ?? AskHttps();
        var address = Questions.Ask(given.Address, "--address", "Name for Packboat, such as packboat.example.com:", value => PublicAddress.Parse(value, https));
        await address.RequireNameAsync(ct);
        var organization = Questions.Ask(given.Organization, "--organization", "Name of your organization:", Questions.Text);
        var name = Questions.Ask(given.Name, "--name", "Your name:", Questions.Text);
        var email = Questions.Ask(given.Email, "--email", "Your email address:", SignIn.Email);

        await BackupCommand.AskPlaceAsync(installation, given.Backup, ct);

        // After an attempt that didn't finish, Packboat itself uses the ports.
        await RequireMachineAsync(installation.Started ? [] : address.Ports, installation, ct);

        if (installation.Started && File.Exists(Path.Combine(installation.Data("database"), "portal.db")))
            try { await new Compose(installation).ChangeDatabaseAsync("require-unused", null, ct); }
            catch (CommandException error)
            {
                throw new CommandException($"{error.Message}\nNothing was changed. If this Packboat worked before, add the line PACKBOAT_INSTALLED=yes to {installation.Folder}/.env.");
            }

        Console.WriteLine($"\nInstalling Packboat {Installation.Version} in {installation.Folder}");
        await installation.WriteAsync(address, await Machine.DockerGroupAsync(ct), ct);
        await installation.ProtectDataAsync(ct);
        var compose = new Compose(installation);
        await compose.StartAsync(ct);

        Console.WriteLine("\nCreating your account and organization");
        var signIn = new SignIn(compose);
        // Keycloak only reads its settings the first time, and an earlier attempt can have had another address.
        await signIn.MoveAsync(address, ct);
        var password = Secrets.OneTimePassword();
        if (await signIn.FindAsync(email, ct) is { } account) await signIn.ResetAsync(account, password, ct);
        else account = await signIn.AddAsync(email, name, password, ct);
        await compose.ChangeDatabaseAsync("create-organization", new { organization, subject = account, name, email }, ct);

        installation.Settings["PACKBOAT_INSTALLED"] = "yes";
        installation.Save();
        await Machine.InstallCommandAsync(ct);
        // Waiting for the certificate can take minutes, and nobody sees the password again.
        UserCommands.ShowPassword(address, email, password);
        await Front.ReportAsync(address, ct);
        await BackupCommand.StartAsync(installation, ct);
    }

    public static HttpsFrom AskHttps() => Questions.Ask(null, "--https", "Can people open this server from the internet? (yes/no)", value => value.Trim().ToLowerInvariant() switch
    {
        "y" or "yes" => HttpsFrom.Caddy,
        "n" or "no" => HttpsFrom.Proxy,
        _ => throw new CommandException("Enter yes or no. With no, something like Tailscale Serve has to supply HTTPS.")
    });

    public static async Task RequireMachineAsync(int[] ports, Installation installation, CancellationToken ct)
    {
        var machine = await Machine.InspectAsync(installation.Folder, ports, ct);
        if (machine.Problems().ToArray() is { Length: > 0 } problems)
            throw new CommandException("Packboat can't be installed yet:\n" + string.Concat(problems.Select(problem => $"  - {problem}\n")).TrimEnd());
        foreach (var warning in machine.Warnings()) Console.WriteLine("Warning: " + warning);
    }
}
