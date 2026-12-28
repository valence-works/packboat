using Packboat.Cli;

namespace Packboat.Tests.Cli;

public sealed class ServerTests
{
    private static readonly Machine Good = new("Ubuntu 24.04", true, 4, 7900, 75, new(28, 2, 2), new(2, 40, 3), []);

    [Fact]
    public void A_server_with_the_advised_size_is_fine() => Assert.Empty(Good.Problems().Concat(Good.Warnings()));

    [Fact]
    public void A_small_server_works_with_a_warning()
    {
        var small = Good with { Processors = 2, MemoryMegabytes = 3900, FreeDiskGigabytes = 25 };
        Assert.Empty(small.Problems());
        Assert.Equal(3, small.Warnings().Count());
    }

    [Fact]
    public void Everything_that_is_missing_is_named_at_once()
    {
        var problems = string.Join('\n', new Machine("Ubuntu 24.04", false, 4, 2000, 5, new(27, 5, 1), new(2, 20), [80, 443]).Problems());
        foreach (var part in new[] { "x64", "Docker 27.5.1 is too old", "Compose", "2000 MB", "5 GB", "port 80", "port 443" }) Assert.Contains(part, problems, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_Docker_it_says_so_once() =>
        Assert.Contains("Docker isn't installed", Assert.Single((Good with { Docker = null, Compose = null }).Problems()), StringComparison.Ordinal);

    [Theory]
    [InlineData("v2.40.3-desktop.1", "2.40.3")]
    [InlineData("28.2.2+dfsg\n", "28.2.2")]
    [InlineData("0.2.0-rc.1", "0.2.0")]
    public void Versions_of_every_distribution_are_understood(string text, string version) => Assert.Equal(Version.Parse(version), Machine.ParseVersion(text));

    [Theory]
    [InlineData("0.2.0", "0.1.9", true)]
    [InlineData("0.10.0", "0.9.0", true)]
    [InlineData("0.1.0", "0.1.0", false)]
    [InlineData("0.1.0", "0.2.0", false)]
    public void A_newer_release_is_recognized(string available, string installed, bool newer) => Assert.Equal(newer, StatusCommand.Newer(available, installed));

    [Theory]
    [InlineData("worker", "exited", "", true, true)]
    [InlineData("worker", "running", "starting", true, true)]
    [InlineData("worker", "exited", "", false, false)]
    [InlineData("worker", "running", "starting", false, false)]
    [InlineData("worker", "restarting", "", true, false)]
    [InlineData("worker", "running", "unhealthy", true, false)]
    [InlineData("portal", "exited", "", true, false)]
    [InlineData("portal", "running", "healthy", false, true)]
    public void Only_a_worker_that_waits_for_a_backup_may_be_off(string name, string state, string health, bool busy, bool fine) =>
        Assert.Equal(fine, StatusCommand.Fine(new(name, state, health), busy));

    [Fact]
    public async Task Another_command_that_changes_the_server_is_noticed()
    {
        var folder = Directory.CreateTempSubdirectory("packboat-lock-").FullName;
        try
        {
            var installation = new Packboat.Cli.Installation(folder);
            Assert.False(installation.Busy);
            using (await Packboat.Cli.Installation.LockAsync(folder, TestContext.Current.CancellationToken)) Assert.True(installation.Busy);
            Assert.False(installation.Busy);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [Theory]
    [InlineData("packboat.example.com", "packboat.example.com")]
    [InlineData(" https://Ship.Example.com/ ", "ship.example.com")]
    [InlineData("server.tail1234.ts.net", "server.tail1234.ts.net")]
    [InlineData("packboat.localhost", "packboat.localhost")]
    public void A_name_is_read_the_way_people_paste_it(string value, string name) => Assert.Equal(name, PublicAddress.Parse(value, HttpsFrom.Caddy).Name);

    [Theory]
    [InlineData("packboat")]
    [InlineData("10.0.0.5")]
    [InlineData("http://packboat.example.com")]
    [InlineData("packboat.example.com:8443")]
    [InlineData("packboat.example.com/apps")]
    [InlineData("pack_boat.example.com")]
    [InlineData("")]
    public void A_name_that_can_not_get_a_certificate_is_refused(string value) =>
        Assert.Throws<CommandException>(() => PublicAddress.Parse(value, HttpsFrom.Caddy));

    [Theory]
    [InlineData(false, "https://packboat.example.com", "80")]
    [InlineData(true, "http://:80", "127.0.0.1:8080")]
    public void Behind_a_proxy_Packboat_listens_on_the_server_only(bool proxy, string site, string port)
    {
        var settings = new Packboat.Cli.Settings();
        var address = PublicAddress.Parse("packboat.example.com", proxy ? HttpsFrom.Proxy : HttpsFrom.Caddy);
        address.Save(settings);
        Assert.Equal((site, port), (settings["PACKBOAT_SITE"], settings["PACKBOAT_HTTP_PORT"]));
        Assert.Equal(address, PublicAddress.From(settings));
    }

    private static readonly string[] Services = ["keycloak-database", "keycloak", "runner", "portal", "worker", "caddy"];

    [Fact]
    public void A_service_that_was_never_created_counts_as_broken()
    {
        var services = Compose.Parse("""
            {"Service":"portal","State":"running","Health":"healthy"}
            {"Service":"worker","State":"running","Health":"unhealthy"}
            {"Service":"caddy","State":"running","Health":""}
            """, Services);
        Assert.Equal(["portal", "caddy"], services.Where(service => service.Works).Select(service => service.Name));
        Assert.Equal("missing", services.Single(service => service.Name == "keycloak").State);
    }

    [Fact]
    public void A_program_that_runs_once_is_not_a_service()
    {
        var portal = Compose.Parse("""
            {"Service":"portal","State":"exited","Health":"","Labels":"com.docker.compose.project=packboat,com.docker.compose.oneoff=True"}
            {"Service":"portal","State":"running","Health":"healthy","Labels":"com.docker.compose.project=packboat,com.docker.compose.oneoff=False"}
            """, Services).Single(service => service.Name == "portal");
        Assert.True(portal.Works);
    }

    [Theory]
    [InlineData("healthy")]
    [InlineData("unhealthy")]
    public void A_container_that_was_left_halfway_does_not_hide_the_one_that_runs(string health)
    {
        var runner = Compose.Parse($$"""
            {"Name":"b9c3df83dc0d_packboat-runner-1","Service":"runner","State":"created","Health":""}
            {"Name":"packboat-runner-1","Service":"runner","State":"running","Health":"{{health}}"}
            """, Services).Single(service => service.Name == "runner");
        Assert.Equal(new("runner", "running", health), runner);
    }

    [Fact]
    public void The_service_that_others_wait_for_is_named_first()
    {
        var services = Compose.Parse("""
            {"Service":"caddy","State":"created","Health":""}
            {"Service":"portal","State":"running","Health":"unhealthy"}
            {"Service":"keycloak","State":"running","Health":"healthy"}
            {"Service":"keycloak-database","State":"running","Health":"healthy"}
            {"Service":"runner","State":"running","Health":"healthy"}
            """, Services);
        Assert.Equal("portal", services.First(service => !service.Works).Name);
    }

    [Theory]
    [InlineData("Ann <ann@example.com>")]
    [InlineData("ann")]
    [InlineData("")]
    public void Only_a_plain_email_address_becomes_an_account(string value) => Assert.Throws<CommandException>(() => KeycloakAccounts.Email(value));
}
