using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Packboat.Cli;
using Packboat.Tests.Support;
using CliSettings = Packboat.Cli.Settings;

namespace Packboat.Tests.Cli;

public sealed partial class InstallationFileTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("packboat-cli-");
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public void Dispose() => folder.Delete(recursive: true);

    [Fact]
    public async Task Every_setting_in_the_Compose_file_is_filled_in()
    {
        var installation = await InstallAsync("packboat.example.com");
        var needed = Variable().Matches(Packboat.Cli.Installation.Read("compose.yaml")).Select(match => match.Groups[1].Value).Distinct().Order();
        Assert.All(needed, name => Assert.True(installation.Settings.Has(name), name));
    }

    [Theory]
    [InlineData(SignInWith.Keycloak, "caddy keycloak keycloak-database portal runner worker", "https://packboat.example.com/identity/realms/packboat", "http://keycloak:8080/identity/realms/packboat/.well-known/openid-configuration", "true")]
    [InlineData(SignInWith.Provider, "caddy portal runner worker", "https://login.microsoftonline.com/tenant/v2.0", "", "true")]
    [InlineData(SignInWith.Nobody, "caddy portal runner worker", null, null, "false")]
    public async Task Docker_Compose_starts_only_what_belongs_to_the_way_of_signing_in(object choice, string services, string? authority, string? metadata, string website)
    {
        var settings = new CliSettings();
        // An attempt before this one chose something else.
        settings.Choose(SignInWith.Provider, new("https://typo.example.com", "typo", "typo", "typo", true));
        settings.Choose((SignInWith)choice, (SignInWith)choice is SignInWith.Provider ? new("https://login.microsoftonline.com/tenant/v2.0", "client", "se~cret", "xms_edov", false, "https://acme.example/groups") : null);
        var installation = await InstallAsync("packboat.example.com", settings);

        var compose = JsonDocument.Parse(await Shell.ReadAsync("docker", ["compose", "config", "--format", "json"], folder.FullName, ct: Stop)).RootElement;

        var found = compose.GetProperty("services").EnumerateObject().Select(service => service.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(services.Split(' '), found);
        Assert.Equal(found, new Compose(installation).Services.Order(StringComparer.Ordinal));
        var portal = compose.GetProperty("services").GetProperty("portal").GetProperty("environment");
        Assert.Equal(website, portal.GetProperty("Portal__Website").GetString());
        if (authority is null) return;
        Assert.Equal((authority, metadata), (portal.GetProperty("Identity__Authority").GetString(), portal.GetProperty("Identity__MetadataAddress").GetString()));
        Assert.Equal(((SignInWith)choice is SignInWith.Provider ? "https://acme.example/groups" : "groups", ""), (portal.GetProperty("Identity__GroupsClaim").GetString(), portal.GetProperty("Identity__GroupsScope").GetString()));
        Assert.Equal((SignInWith)choice is SignInWith.Provider ? ("client", "se~cret", "xms_edov") : ("packboat", installation.Settings["PACKBOAT_CLIENT_SECRET"], "email_verified"),
            (portal.GetProperty("Identity__ClientId").GetString(), portal.GetProperty("Identity__ClientSecret").GetString(), portal.GetProperty("Identity__VerifiedEmailClaim").GetString()));
    }

    [Theory]
    [InlineData(null, null, SignInWith.Keycloak)]
    [InlineData("nobody", null, SignInWith.Nobody)]
    [InlineData(null, "https://id.example", SignInWith.Provider)]
    [InlineData("provider", "https://id.example", SignInWith.Provider)]
    [InlineData("keycloak", "https://id.example", null)]
    [InlineData("nobody", "https://id.example", null)]
    [InlineData("7", null, null)]
    public void A_way_of_signing_in_is_chosen_without_a_contradiction(string? given, string? provider, object? expected)
    {
        SignInWith Choose() => InstallCommand.AskSignIn(given, new(provider, null, null, null));
        if (expected is null) Assert.Throws<CommandException>(() => Choose());
        else Assert.Equal(expected, Choose());
    }

    [Fact]
    public void Renewing_the_secret_keeps_the_other_settings_of_the_provider()
    {
        var settings = new CliSettings();
        settings.Choose(SignInWith.Provider, new("https://id.example", "client", "old", "xms_edov", true, "roles", "directory"));
        Assert.Equal(new("https://id.example", "client", "xms_edov", true, "roles", "directory"), settings.Fill(new(null, null, null, null)));
        Assert.Equal(new("https://id.example", "other", "xms_edov", false, "groups", ""), settings.Fill(new(null, "other", null, false, "groups", "")));
        Assert.Equal("xms_edov", settings.Fill(new("https://other.example", null, null, null)).VerifiedEmailClaim);
        settings.Choose(SignInWith.Provider, new("https://id.example", "client", "old", "email_verified", true));
        Assert.Null(settings.Fill(new("https://login.microsoftonline.com/t/v2.0", null, null, null)).VerifiedEmailClaim);
        settings.Choose(SignInWith.Keycloak, null);
        Assert.False(settings.Has("PACKBOAT_CLIENT_SECRET"), "Keycloak must not get the secret of the provider.");
    }

    [Fact]
    public async Task An_installation_from_before_there_was_a_choice_keeps_its_Keycloak()
    {
        var old = new CliSettings { ["PACKBOAT_VERSION"] = "0.1.3", ["PACKBOAT_CLIENT_SECRET"] = "existing" };
        Assert.Equal(SignInWith.Keycloak, old.SignInWith());
        var updated = await InstallAsync("packboat.example.com", old);
        Assert.Equal((SignInWith.Keycloak, "existing"), (updated.Settings.SignInWith(), updated.Settings["PACKBOAT_CLIENT_SECRET"]));
        Assert.Contains("keycloak-database", new Compose(updated).Services);
    }

    [Theory]
    [InlineData("""{"authorization_endpoint":"https://id.example/authorize"}""", true)]
    [InlineData("""{"error":"no such tenant"}""", false)]
    [InlineData("<html>A website</html>", false)]
    public async Task A_mistake_in_the_address_of_a_provider_shows_before_anything_is_installed(string answer, bool works)
    {
        using var http = new HttpClient(new RoutingHandler(request => request.RequestUri!.AbsoluteUri == "https://id.example/tenant/.well-known/openid-configuration"
            ? new() { Content = new StringContent(answer) } : new(HttpStatusCode.NotFound)));
        var error = await Record.ExceptionAsync(() => Provider.RequireAsync(http, "https://id.example/tenant/", Stop));
        Assert.Equal(works, error is null);
        if (!works) Assert.Contains("https://id.example/tenant/.well-known/openid-configuration", Assert.IsType<CommandException>(error).Message);
    }

    [Fact]
    public async Task Repeating_an_installation_keeps_its_passwords_and_keys()
    {
        var first = await InstallAsync("packboat.example.com");
        var second = await InstallAsync("ship.example.com");
        Assert.Equal(["PACKBOAT_ADDRESS", "PACKBOAT_SITE"], second.Settings.Except(first.Settings).Select(setting => setting.Key));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(folder.FullName, ".env")));
    }

    [Fact]
    public void Settings_survive_a_round_trip()
    {
        var settings = new CliSettings { ["PACKBOAT_WORKSPACE_KEY"] = Secrets.Key(), ["PACKBOAT_HTTP_PORT"] = "127.0.0.1:8080" };
        Assert.Equal(settings, CliSettings.Parse(settings.ToString()));
    }

    [Theory]
    [InlineData("a$b")]
    [InlineData("a b")]
    [InlineData("a\nPACKBOAT_VERSION=1")]
    [InlineData("a#b")]
    public void A_value_that_Compose_would_read_differently_is_refused(string value) =>
        Assert.Throws<CommandException>(() => new CliSettings { ["PACKBOAT_ADDRESS"] = value });

    [Fact]
    public void Nobody_outside_the_server_reaches_a_service_except_through_Caddy()
    {
        var ports = Packboat.Cli.Installation.Read("compose.yaml").Split('\n').Count(line => line.Trim() == "ports:");
        Assert.Equal(1, ports);
    }

    private async Task<Packboat.Cli.Installation> InstallAsync(string address, CliSettings? settings = null)
    {
        var installation = new Packboat.Cli.Installation(folder.FullName, settings);
        await installation.WriteAsync(PublicAddress.Parse(address, HttpsFrom.Caddy), "999", Stop);
        return installation;
    }

    [GeneratedRegex(@"(?<!\$)\$\{(\w+)\}")] private static partial Regex Variable();
}
