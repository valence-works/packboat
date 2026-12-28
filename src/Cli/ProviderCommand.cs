namespace Packboat.Cli;

/// <summary>Changes how Packboat signs in at a provider of your own. Its secret expires, and the first one can have a mistake.</summary>
internal static class ProviderCommand
{
    public static async Task RunAsync(ProviderAnswers given, CancellationToken ct)
    {
        // The questions come before the lock, because getting a new secret can take a while and a backup shouldn't wait for that.
        var current = RequireOwn(Installation.Require()).Settings;
        var all = current.Fill(given);
        var another = (all.Address, all.ClientId) != (current["PACKBOAT_PROVIDER"], current["PACKBOAT_CLIENT_ID"]);
        if (another) await Console.Error.WriteLineAsync($"Your provider has to allow these two addresses there too:\n{Provider.Addresses(PublicAddress.From(current))}");
        var provider = await Provider.AskAsync(all, ct);

        var (only, installation) = await Installation.ChangeAsync(finished: true, ct);
        using var _ = only;
        // Somebody else can have changed it during the questions, and these answers would undo that.
        if (Known(RequireOwn(installation).Settings) != Known(current)) throw new CommandException("Somebody else just changed how Packboat signs people in. Check that, and run this again.");
        installation.Settings.Choose(SignInWith.Provider, provider);
        installation.Save();
        await new Compose(installation).StartAsync(ct);
        Console.WriteLine($"Packboat now signs people in {installation.Settings.Describe()}. To check it, sign in at {PublicAddress.From(installation.Settings).Url}");
        if (another) Console.WriteLine("If your provider gives people another ID now, the members of before are strangers. Entra does that for every application. To let an owner in, run: sudo packboat user invite <email>");
    }

    private static (ProviderAnswers, string) Known(Settings settings) => (settings.Fill(new(null, null, null, null)), settings["PACKBOAT_CLIENT_SECRET"]);

    private static Installation RequireOwn(Installation installation) => installation.Settings.SignInWith() is SignInWith.Provider ? installation
        : throw new CommandException($"This Packboat has no provider of your own. Signing in: {installation.Settings.Describe()}.");
}
