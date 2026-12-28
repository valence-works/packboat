namespace Packboat.Cli;

internal static class AddressCommand
{
    /// <summary>Every step gives the same result when it runs again, so an interrupted change is finished by repeating it.</summary>
    public static async Task RunAsync(string name, HttpsFrom? https, CancellationToken ct)
    {
        var (only, installation) = await Installation.ChangeAsync(finished: true, ct);
        using var _ = only;
        var address = PublicAddress.Parse(name, https ?? PublicAddress.From(installation.Settings).Https);
        await address.RequireNameAsync(ct);
        var signIn = installation.Settings.SignInWith();
        var compose = new Compose(installation);
        var worker = new Worker(compose);
        try
        {
            await worker.StopAsync(ct);
            address.Save(installation.Settings);
            installation.Save();
        }
        catch
        {
            await worker.ResumeAsync();
            throw;
        }

        // From here on it can only go forward.
        Console.WriteLine($"Moving Packboat to {address.Url}");
        try
        {
            await compose.StopAsync(ct, "caddy", "portal");
            if (signIn is SignInWith.Keycloak)
            {
                await compose.StartAsync(ct, "keycloak");
                await new KeycloakAccounts(compose).MoveAsync(address, ct);
                await compose.ChangeDatabaseAsync("move-members", null, ct);
            }
            await compose.StartAsync(ct);
        }
        catch (CommandException error)
        {
            throw new CommandException($"{error.Message}\nPackboat is down until the move is finished. Solve this, then run the same command again.");
        }
        await Front.ReportAsync(address, ct);
        Console.WriteLine($"\nPackboat is now at {address.Url}." + signIn switch
        {
            SignInWith.Keycloak => " Everyone signs in again, with the same password and authenticator app.",
            SignInWith.Provider => $" Nobody can sign in until your provider allows these two addresses:\n{Provider.Addresses(address)}",
            _ => ""
        });
    }
}
