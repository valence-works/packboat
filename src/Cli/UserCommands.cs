namespace Packboat.Cli;

internal static class UserCommands
{
    public static async Task AddAsync(string value, string? givenName, CancellationToken ct)
    {
        var email = SignIn.Email(value);
        var (reading, _, accounts) = await OpenAsync(ct);
        using (reading)
            if (await accounts.FindAsync(email, ct) is not null)
                throw new CommandException($"{email} can already sign in. For a new password, run: sudo packboat user reset {email}");
        // Other commands go on while somebody types.
        var name = Questions.Ask(givenName, "--name", "Name of this person:", Questions.Text);
        var (only, address, signIn) = await OpenAsync(ct);
        using var changing = only;
        var password = Secrets.OneTimePassword();
        await signIn.AddAsync(email, name, password, ct);
        ShowPassword(address, email, password);
        Console.WriteLine("They don't see anything yet. Invite them in Packboat, under Settings.");
    }

    public static async Task ResetAsync(string value, CancellationToken ct)
    {
        var email = SignIn.Email(value);
        var (only, address, signIn) = await OpenAsync(ct);
        using var _ = only;
        var account = await signIn.FindAsync(email, ct) ?? throw new CommandException($"{email} has no account. To create one, run: sudo packboat user add {email}");
        var password = Secrets.OneTimePassword();
        Console.WriteLine("This takes about a minute. Nobody can sign in meanwhile, but whoever is signed in can go on.");
        try
        {
            await signIn.ResetAsync(account, password, ct);
            await new Compose(Installation.Require()).ChangeDatabaseAsync("end-sessions", account, ct);
        }
        catch (CommandException error)
        {
            throw new CommandException($"{error.Message}\nThe reset is not complete. {email} may be unable to sign in, and stays signed in where they already were. Run this command again.");
        }
        ShowPassword(address, email, password);
    }

    public static void ShowPassword(PublicAddress address, string email, string password) => Console.WriteLine($"""

        Sign in at {address.Url}
          Email:              {email}
          One-time password:  {password}
        The first sign-in asks for a new password and an authenticator app on a phone.
        """);

    /// <summary>Never during an update, because one that goes back would undo the change.</summary>
    private static async Task<(IDisposable Lock, PublicAddress Address, SignIn SignIn)> OpenAsync(CancellationToken ct)
    {
        var (only, installation) = await Installation.ChangeAsync(finished: true, ct);
        return (only, PublicAddress.From(installation.Settings), new(new Compose(installation)));
    }
}
