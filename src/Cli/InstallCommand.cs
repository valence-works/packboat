using System.Net;

namespace Packboat.Cli;

internal sealed record InstallAnswers(string? Address, HttpsFrom? Https, string? Organization, string? SignIn, ProviderAnswers Provider, string? Name, string? Email, BackupAnswers Backup);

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
        var signIn = AskSignIn(given.SignIn, given.Provider);
        if (signIn is SignInWith.Provider) await Console.Error.WriteLineAsync($"Register Packboat as a web application at your provider, and allow these two addresses:\n{Provider.Addresses(address)}");
        var provider = signIn is SignInWith.Provider ? await Provider.AskAsync(given.Provider, ct) : null;
        var name = signIn is SignInWith.Keycloak ? Questions.Ask(given.Name, "--name", "Your name:", Questions.Text) : null;
        var email = signIn is SignInWith.Nobody ? null : Questions.Ask(given.Email, "--email", "Your email address:", KeycloakAccounts.Email);

        // After an attempt that didn't finish, Packboat itself can use the ports.
        await RequireMachineAsync([.. address.Ports.Except(installation.Started ? PublicAddress.From(installation.Settings).Ports : [])], installation, ct);

        if (installation.Started && File.Exists(Path.Combine(installation.Data("database"), "portal.db"))) await RequireUnusedAsync(installation, ct);
        await BackupCommand.AskPlaceAsync(installation, given.Backup, ct);
        if (installation.Started) await StartOverAsync(installation, ct);

        Console.WriteLine($"\nInstalling Packboat {Installation.Version} in {installation.Folder}");
        installation.Settings.Choose(signIn, provider);
        await installation.WriteAsync(address, await Machine.DockerGroupAsync(ct), ct);
        await installation.ProtectDataAsync(ct);
        var compose = new Compose(installation);
        await compose.StartAsync(ct);

        Console.WriteLine("\nCreating your organization");
        if (signIn is SignInWith.Keycloak)
        {
            var password = Secrets.OneTimePassword();
            var account = await new KeycloakAccounts(compose).AddAsync(email!, name!, password, ct);
            await compose.ChangeDatabaseAsync("create-organization", new { organization, subject = account, name, email }, ct);
            // Nobody sees the password again. So this comes before the installation counts as finished, and before the certificate, which can take minutes.
            UserCommands.ShowPassword(address, email!, password);
        }
        else await compose.ChangeDatabaseAsync("create-organization", new { organization }, ct);
        installation.Settings["PACKBOAT_INSTALLED"] = "yes";
        installation.Save();
        // Their ID at the provider isn't known before they sign in. After this moment the invitation can be made again, and before it a repeated installation would be refused.
        if (signIn is SignInWith.Provider)
        {
            try { await UserCommands.InviteAsync(installation, email!, null, ct); }
            catch (Exception error) when (error is CommandException or OperationCanceledException) { Console.WriteLine($"\nWarning: Packboat works, but nobody can sign in yet. {error.Message}\nTo try that again, run: sudo ./packboat user invite {email}"); }
        }
        if (signIn is SignInWith.Nobody) Console.WriteLine($"\nPackboat has no website. Programs use its API at {address.Url}/api/v1. To make the first key, run: sudo packboat key create --name first-key");
        await BackupCommand.PrepareAsync(installation);
        await Front.ReportAsync(address, ct);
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

    /// <summary>It can't be changed later, so a contradiction is refused.</summary>
    internal static SignInWith AskSignIn(string? given, ProviderAnswers provider)
    {
        // A script from before there was a choice doesn't have this option.
        if (given is null && (provider.Any || Console.IsInputRedirected)) return provider.Any ? SignInWith.Provider : SignInWith.Keycloak;
        var choice = Questions.Ask(given, "--sign-in", "Who signs people in? Press Enter for an included Keycloak. Or enter provider for your own one, such as Microsoft Entra, or nobody for a Packboat without a website:",
            value => value.Trim().ToLowerInvariant() switch
            {
                "" or "keycloak" => SignInWith.Keycloak,
                "provider" => SignInWith.Provider,
                "nobody" => SignInWith.Nobody,
                _ => throw new CommandException("Enter keycloak, provider or nobody.")
            });
        return choice is SignInWith.Provider || !provider.Any ? choice : throw new CommandException("The options for a provider of your own only go with --sign-in provider.");
    }

    public static async Task RequireMachineAsync(IPEndPoint[] ports, Installation installation, CancellationToken ct, int disk = 20)
    {
        var machine = await Machine.InspectAsync(installation.Folder, ports, ct);
        if (machine.Problems(disk).ToArray() is { Length: > 0 } problems)
            throw new CommandException("This server isn't ready yet:\n" + string.Concat(problems.Select(problem => $"  - {problem}\n")).TrimEnd());
        foreach (var warning in machine.Warnings()) Console.WriteLine("Warning: " + warning);
    }
}
