using System.Text.RegularExpressions;
using Packboat.Cli;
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

    private async Task<Packboat.Cli.Installation> InstallAsync(string address)
    {
        var installation = new Packboat.Cli.Installation(folder.FullName);
        await installation.WriteAsync(PublicAddress.Parse(address, HttpsFrom.Caddy), "999", Stop);
        return installation;
    }

    [GeneratedRegex(@"(?<!\$)\$\{(\w+)\}")] private static partial Regex Variable();
}
