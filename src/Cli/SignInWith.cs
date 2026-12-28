using System.Text.Json;

namespace Packboat.Cli;

/// <summary>Who signs people in. With <see cref="Nobody"/>, Packboat has no website and only keys give access.</summary>
internal enum SignInWith { Keycloak, Provider, Nobody }

internal sealed record ProviderAnswers(string? Address, string? ClientId, string? VerifiedEmailClaim, bool? ReadUserInfo, string? GroupsClaim = null, string? GroupsScope = null)
{
    public bool Any => Address is not null || ClientId is not null || VerifiedEmailClaim is not null || ReadUserInfo is not null || GroupsClaim is not null || GroupsScope is not null;
}

/// <summary>An OpenID Connect provider of your own, such as Microsoft Entra.</summary>
internal sealed record Provider(string Address, string ClientId, string Secret, string VerifiedEmailClaim, bool ReadUserInfo, string GroupsClaim = "groups", string GroupsScope = "")
{
    /// <summary>Entra doesn't have the standard claim.</summary>
    internal static string DefaultClaim(string address) => new Uri(address).Host == "login.microsoftonline.com" ? "xms_edov" : "email_verified";

    /// <summary>Asks for everything, and checks that a provider answers at this address. A typing mistake would otherwise only show when nobody can sign in.</summary>
    public static async Task<Provider> AskAsync(ProviderAnswers given, CancellationToken ct)
    {
        var url = Questions.Ask(given.Address, "--provider", "Address of the provider:", ParseAddress);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        await RequireAsync(http, url, ct);
        var client = Questions.Ask(given.ClientId, "--client-id", "Client ID:", value => Settings.Check("the client ID", Questions.Text(value)));
        var secret = Questions.Secret("PACKBOAT_CLIENT_SECRET", "Client secret:", value => Settings.Check("the client secret", value));
        return new(url, client, secret, Settings.Check("--verified-email-claim", given.VerifiedEmailClaim ?? DefaultClaim(url)), given.ReadUserInfo ?? false,
            Settings.Check("--groups-claim", given.GroupsClaim ?? "groups"), given.GroupsScope is { Length: > 0 } scope ? Settings.Check("--groups-scope", scope) : "");
    }

    /// <summary>Where the provider sends people back to.</summary>
    public static string Addresses(PublicAddress address) => $"  {address.Url}/signin-oidc\n  {address.Url}/signout-callback-oidc";

    internal static string ParseAddress(string value) => Uri.TryCreate(value.Trim(), UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps && url.Query.Length + url.Fragment.Length == 0
        ? Settings.Check("the address", value.Trim()) : throw new CommandException("The address of the provider has to start with https://");

    internal static async Task RequireAsync(HttpClient http, string address, CancellationToken ct)
    {
        var description = address.TrimEnd('/') + "/.well-known/openid-configuration";
        try
        {
            using var answer = JsonDocument.Parse(await http.GetStringAsync(description, ct));
            if (answer.RootElement.TryGetProperty("authorization_endpoint", out _)) return;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested) { }
        throw new CommandException($"There is no OpenID Connect provider at {address}. This server has to be able to read {description}");
    }
}

/// <summary>What .env says about signing in. An installation from before there was a choice has the included Keycloak.</summary>
internal static class SignInSettings
{
    // Docker Compose also reads this one. It leaves out the services that belong to another choice.
    private const string Choice = "COMPOSE_PROFILES";
    private static readonly string[] OfProvider = ["PACKBOAT_PROVIDER", "PACKBOAT_PROVIDER_METADATA", "PACKBOAT_CLIENT_ID", "PACKBOAT_VERIFIED_EMAIL_CLAIM", "PACKBOAT_READ_USER_INFO",
        "PACKBOAT_GROUPS_CLAIM", "PACKBOAT_GROUPS_SCOPE"];

    public static SignInWith SignInWith(this Settings settings) => settings.Find(Choice) switch
    {
        null or "keycloak" => Cli.SignInWith.Keycloak,
        "provider" => Cli.SignInWith.Provider,
        "nobody" => Cli.SignInWith.Nobody,
        var other => throw new CommandException($"The setting {Choice}={other} in .env is unknown. It has to be keycloak, provider or nobody.")
    };

    public static void Choose(this Settings settings, SignInWith choice, Provider? provider)
    {
        // An attempt that didn't finish can have chosen something else. The secret of a provider must not go to Keycloak.
        if (settings.Has("PACKBOAT_PROVIDER")) settings.Remove("PACKBOAT_CLIENT_SECRET");
        foreach (var name in OfProvider.Append("PACKBOAT_WEBSITE")) settings.Remove(name);
        settings[Choice] = choice.ToString().ToLowerInvariant();
        settings["PACKBOAT_WEBSITE"] = choice is Cli.SignInWith.Nobody ? "false" : "true";
        if (provider is null) return;
        settings["PACKBOAT_PROVIDER"] = provider.Address;
        // The portal reads what belongs to the provider from its public address.
        settings["PACKBOAT_PROVIDER_METADATA"] = "";
        settings["PACKBOAT_CLIENT_ID"] = provider.ClientId;
        settings["PACKBOAT_CLIENT_SECRET"] = provider.Secret;
        settings["PACKBOAT_VERIFIED_EMAIL_CLAIM"] = provider.VerifiedEmailClaim;
        settings["PACKBOAT_READ_USER_INFO"] = provider.ReadUserInfo ? "true" : "false";
        settings["PACKBOAT_GROUPS_CLAIM"] = provider.GroupsClaim;
        settings["PACKBOAT_GROUPS_SCOPE"] = provider.GroupsScope;
    }

    /// <summary>The settings of the provider now, for what somebody doesn't change.</summary>
    public static ProviderAnswers Fill(this Settings settings, ProviderAnswers given)
    {
        var claim = settings["PACKBOAT_VERIFIED_EMAIL_CLAIM"];
        // Another provider can have another normal claim, but somebody chose this one.
        if (claim == Provider.DefaultClaim(settings["PACKBOAT_PROVIDER"])) claim = null;
        return new(given.Address ?? settings["PACKBOAT_PROVIDER"], given.ClientId ?? settings["PACKBOAT_CLIENT_ID"], given.VerifiedEmailClaim ?? claim,
            given.ReadUserInfo ?? settings["PACKBOAT_READ_USER_INFO"] == "true", given.GroupsClaim ?? settings.Find("PACKBOAT_GROUPS_CLAIM"), given.GroupsScope ?? settings.Find("PACKBOAT_GROUPS_SCOPE"));
    }

    public static string Describe(this Settings settings) => settings.SignInWith() switch
    {
        Cli.SignInWith.Keycloak => "with the included Keycloak",
        Cli.SignInWith.Provider => $"with {settings["PACKBOAT_PROVIDER"]}",
        _ => "nobody, because this Packboat has no website"
    };
}
