namespace Packboat.Cli;

/// <summary>Changes how Packboat signs in at a provider of your own. Its secret expires, and the first one can have a mistake.</summary>
internal static class ProviderCommand
{
    public static async Task RunAsync(ProviderAnswers given, CancellationToken ct)
    {
        // The questions come before the lock, because getting a new secret can take a while and a backup shouldn't wait for that.
        var current = RequireOwn(Installation.Require()).Settings;
        var before = current["PACKBOAT_PROVIDER"];
        var provider = await Provider.AskAsync(current.Fill(given), ct);

        var (only, installation) = await Installation.ChangeAsync(finished: true, ct);
        using var _ = only;
        RequireOwn(installation).Settings.Choose(SignInWith.Provider, provider);
        installation.Save();
        await new Compose(installation).StartAsync(ct);
        Console.WriteLine($"Packboat now signs people in {installation.Settings.Describe()}. To check it, sign in at {PublicAddress.From(installation.Settings).Url}");
        if (provider.Address != before) Console.WriteLine("Members of before are strangers there. To let an owner in, run: sudo packboat user invite <email>");
    }

    private static Installation RequireOwn(Installation installation) => installation.Settings.SignInWith() is SignInWith.Provider ? installation
        : throw new CommandException($"This Packboat has no provider of your own. Signing in: {installation.Settings.Describe()}.");
}
