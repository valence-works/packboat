namespace Packboat.Cli;

internal static class UserCommands
{
    public static async Task AddAsync(string value, string? givenName, CancellationToken ct)
    {
        var email = KeycloakAccounts.Email(value);
        var (reading, _, existing) = await OpenAsync(ct);
        using (reading)
            if (await existing.FindAsync(email, ct) is not null)
                throw new CommandException($"{email} can already sign in. For a new password, run: sudo packboat user reset {email}");
        // Other commands go on while somebody types.
        var name = Questions.Ask(givenName, "--name", "Name of this person:", Questions.Text);
        var (only, address, accounts) = await OpenAsync(ct);
        using var changing = only;
        var password = Secrets.OneTimePassword();
        await accounts.AddAsync(email, name, password, ct);
        ShowPassword(address, email, password);
        Console.WriteLine("They don't see anything yet. Invite them in Packboat, under Settings.");
    }

    public static async Task ResetAsync(string value, CancellationToken ct)
    {
        var email = KeycloakAccounts.Email(value);
        var (only, address, accounts) = await OpenAsync(ct);
        using var _ = only;
        var account = await accounts.FindAsync(email, ct) ?? throw new CommandException($"{email} has no account. To create one, run: sudo packboat user add {email}");
        var password = Secrets.OneTimePassword();
        Console.WriteLine("This takes about a minute. Nobody can sign in meanwhile, but whoever is signed in can go on.");
        try { await accounts.ResetAsync(account, password, ct); }
        catch (CommandException error)
        {
            throw new CommandException($"{error.Message}\nThe reset is not complete. {email} may be unable to sign in, and may still be signed in where they already were. Run this command again.");
        }
        ShowPassword(address, email, password);
    }

    /// <summary>For the first owner at a provider of your own, and for when no owner can sign in any more.</summary>
    public static async Task InviteAsync(string value, string? organization, CancellationToken ct)
    {
        var email = KeycloakAccounts.Email(value);
        var (only, installation) = await Installation.ChangeAsync(finished: true, ct);
        using var _ = only;
        if (installation.Settings.SignInWith() is SignInWith.Nobody) throw new CommandException(NoWebsite);
        await InviteAsync(installation, email, organization, ct);
    }

    public static async Task InviteAsync(Installation installation, string email, string? organization, CancellationToken ct)
    {
        var secret = (await new Compose(installation).ChangeDatabaseAsync("invite-owner", email, ct, organization)).Trim();
        await Console.Error.WriteLineAsync($"\nWith this link, {email} becomes an owner of {(organization is null ? "your organization" : $"the organization {organization}")}. It works once, within seven days. Sign in with that email address:");
        if (installation.Settings.SignInWith() is SignInWith.Keycloak) await Console.Error.WriteLineAsync($"Without an account they can't sign in. To make one, run: sudo packboat user add {email}");
        Console.WriteLine($"{PublicAddress.From(installation.Settings).Url}/#invite={secret}");
    }

    public static void ShowPassword(PublicAddress address, string email, string password) => Console.WriteLine($"""

        Sign in at {address.Url}
          Email:              {email}
          One-time password:  {password}
        The first sign-in asks for a new password and an authenticator app on a phone.
        """);

    /// <summary>Never during an update, because one that goes back would undo the change.</summary>
    private static async Task<(IDisposable Lock, PublicAddress Address, KeycloakAccounts Accounts)> OpenAsync(CancellationToken ct)
    {
        var (only, installation) = await Installation.ChangeAsync(finished: true, ct);
        if (installation.Settings.SignInWith() is SignInWith.Keycloak) return (only, PublicAddress.From(installation.Settings), new(new Compose(installation)));
        only.Dispose();
        throw new CommandException(installation.Settings.SignInWith() is SignInWith.Provider
            ? $"People sign in {installation.Settings.Describe()}, so change their account there. To make someone an owner of your organization, run: sudo packboat user invite <email>"
            : NoWebsite);
    }

    private const string NoWebsite = "This Packboat has no website, so nobody signs in. Programs use a key: sudo packboat key create";
}
