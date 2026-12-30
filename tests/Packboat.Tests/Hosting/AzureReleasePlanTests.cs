using System.Text.Json.Nodes;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Hosting;

public sealed class AzureReleasePlanTests
{
    private const string Domain = "calm-sea.example";
    private static readonly Guid Definition = Guid.NewGuid(), Place = Guid.NewGuid();
    private static readonly WorkloadSpec Web = new("web", Image("web"), [new("MODE", false, "live"), new("API_KEY", true)], 8080, "/", "/ready");
    private static readonly WorkloadSpec Api = new("api", Image("api"), [], 5000, "/");
    private static readonly WorkloadSpec Cache = new("cache", Image("cache"), [], 6379);
    private static readonly ApplicationDefinition Shop = new("Shop", [Web, Api, Cache], [],
        [new("web", "api", "API_URL", "http", 5000), new("api", "cache", "CACHE", "host-port", 6379)]);

    [Fact]
    public void Services_come_after_the_services_they_need_and_get_their_addresses()
    {
        var release = Build(Shop);
        Assert.Equal(["cache", "api", "web"], release.Services.Select(service => service.Name));
        var (cache, api, web) = (release.Services[0], release.Services[1], release.Services[2]);
        Assert.Equal([new("CACHE", cache.App + ":6379")], api.Variables);
        Assert.Equal([new("MODE", "live"), new("API_URL", "http://" + api.App)], web.Variables);
        Assert.Equal((true, false, false), (web.Public, api.Public, cache.Http));
        Assert.Equal([new("web", "API_KEY", false)], AzureReleasePlan.Secrets(Shop, release));
    }

    [Fact]
    public void A_renamed_application_keeps_its_addresses_and_secret_values()
    {
        var before = Build(Shop);
        var secret = new AzureSecret("API_KEY", "https://vault.example/secrets/key/1");
        before.Services[2] = before.Services[2] with { Secrets = [secret, new("OLD_KEY", "https://vault.example/secrets/old/1")] };
        var after = Build(Shop with { Name = "Webshop" }, before);
        Assert.Equal(before.Services.Select(service => service.App), after.Services.Select(service => service.App));
        // A secret that this version no longer asks for is not passed on.
        Assert.Equal([secret], after.Services[2].Secrets);
        Assert.True(AzureReleasePlan.Secrets(Shop, after).Single().Saved);
        Assert.Equal(["secrets"], AzureReleasePlan.Differences(before.Services[2], after.Services[2]));
        Assert.Empty(AzureReleasePlan.Differences(before.Services[0], after.Services[0]));
    }

    [Fact]
    public void A_release_from_before_first_pages_opens_at_the_root_and_is_no_change()
    {
        var old = Build(Shop);
        old = old with { Services = [.. old.Services.Select(service => service with { Path = null })] };
        Assert.DoesNotContain("Path", PortalJson.Encode(old), StringComparison.OrdinalIgnoreCase);
        Assert.All(Build(Shop, old).Services.Zip(old.Services), pair => Assert.Empty(AzureReleasePlan.Differences(pair.Second, pair.First)));
        Assert.Equal("https://shop.example/", new AzureApplicationState(old, null, "https://shop.example/", old, null).FirstPage);
    }

    [Fact]
    public void A_service_keeps_its_folder_in_the_same_share()
    {
        var blog = Shop with { Services = [Web with { Mount = "/app/App_Data" }, Api, Cache] };
        var before = Build(blog);
        Assert.Equal(new AzureFolder("/app/App_Data", before.Services[2].App), before.Services[2].Folder);
        Assert.Null(before.Services[1].Folder);
        var moved = Build(blog with { Name = "Blog", Services = [Web with { Mount = "/data" }, Api, Cache] }, before);
        Assert.Equal(new AzureFolder("/data", before.Services[2].App), moved.Services[2].Folder);
        Assert.Contains("kept folder", AzureReleasePlan.Differences(before.Services[2], moved.Services[2]));
    }

    [Fact]
    public void The_public_address_is_proposed_only_when_there_is_one_candidate_and_stays_where_it_was()
    {
        Assert.Equal("web", AzureReleasePlan.Site(Shop, null));
        Assert.Null(AzureReleasePlan.Site(Shop with { Connections = [] }, null));
        Assert.Null(AzureReleasePlan.Site(Shop, Build(Shop, site: null)));
        Assert.Equal("api", AzureReleasePlan.Site(Shop, Build(Shop, site: "api")));
        // The service that was public is gone, so somebody has to choose again.
        Assert.Null(AzureReleasePlan.Site(new("Shop", [Web, Cache], [], []), Build(Shop, site: "api")));
    }

    [Fact]
    public void An_environment_decides_how_many_copies_run_and_how_large_they_are()
    {
        var before = Build(Shop);
        Assert.All(before.Services, service => Assert.Equal((1, 0.5m, 1m), (service.Copies, service.Cpu, service.Memory)));
        var after = Build(Shop, before, scales: [new("web", 3), new("api", null, new(1, 2)), new("gone", 9)]);
        Assert.Equal([(1, 0.5m), (1, 1m), (3, 0.5m)], after.Services.Select(service => (service.Copies, service.Cpu)));
        Assert.Equal(["size"], AzureReleasePlan.Differences(before.Services[1], after.Services[1]));
        Assert.Equal(["copies"], AzureReleasePlan.Differences(before.Services[2], after.Services[2]));
    }

    [Fact]
    public void A_release_from_before_copies_existed_runs_what_it_ran_then()
    {
        var old = JsonNode.Parse(PortalJson.Encode(Build(Shop).Services[0]))!.AsObject();
        foreach (var name in new[] { "copies", "cpu", "memory" }) Assert.True(old.Remove(name));
        var service = PortalJson.Decode<AzureService>(old.ToJsonString());
        Assert.Equal((1, 0.5m, 1m), (service.Copies, service.Cpu, service.Memory));
    }

    [Fact]
    public void Another_start_command_is_a_change_of_that_service_only()
    {
        var before = Build(Shop);
        var after = Build(Shop with { Services = [Web, Api, Cache with { Command = ["redis-server", "--appendonly", "yes"] }] });
        Assert.Equal(["redis-server", "--appendonly", "yes"], after.Services[0].Command);
        Assert.Equal(["start command"], AzureReleasePlan.Differences(before.Services[0], after.Services[0]));
        Assert.Empty(AzureReleasePlan.Differences(before.Services[1], after.Services[1]));
        // What Packboat stored comes back as another array with the same parts.
        Assert.Empty(AzureReleasePlan.Differences(after.Services[0], PortalJson.Decode<AzureService>(PortalJson.Encode(after.Services[0]))));
    }

    [Fact]
    public void It_says_what_Azure_can_not_run_yet()
    {
        Assert.Null(AzureReleasePlan.Problem(Shop));
        Assert.Null(AzureReleasePlan.Problem(Shop with { Resources = [new("store", "postgresql")] }));
        Assert.StartsWith("This version needs MongoDB", AzureReleasePlan.Problem(Shop with { Resources = [new("store", "mongodb")] }));
        Assert.StartsWith("cache listens on port 443", AzureReleasePlan.Problem(Shop with { Services = [Web, Api, Cache with { Port = 443 }] }));
        Assert.StartsWith("api sets a user", AzureReleasePlan.Problem(Shop with { Services = [Web, Api with { User = "1000" }] }));

        // The template for Elsa writes SQLite to its folder. A database server changes nothing, because the image ignores it.
        var elsa = ApplicationTemplates.BuiltIn.Single(row => row.Name == "elsa").Content!.Definition;
        Assert.StartsWith("elsa keeps its data in a SQLite file", AzureReleasePlan.Problem(elsa));
        Assert.Null(AzureReleasePlan.Problem(elsa with { Services = [elsa.Services[0] with { Mount = null }] }));
        Assert.StartsWith("elsa keeps its data in a SQLite file", AzureReleasePlan.Problem(elsa with { Resources = [new("store", "postgresql")], Connections = [new("elsa", "store", "DB_HOST", "host", null, new("DB_", "elsa"))] }));
    }

    [Fact]
    public void Services_share_a_password_that_never_changes()
    {
        WorkloadSpec With(WorkloadSpec service, string setting, string? password) => service with { Settings = [.. service.Settings, new(setting, true, Password: password)] };
        var definition = Shop with { Services = [Web, With(Api, "CACHE_PASSWORD", "cache"), With(Cache, "REDIS_PASSWORD", "cache")] };
        var release = Build(definition);
        // It still has to be made, and nobody is asked for it.
        Assert.Equal([new("CACHE_PASSWORD", "cache")], release.Services[1].Passwords);
        Assert.Empty(release.Services[1].Secrets);
        Assert.Equal(["API_KEY"], AzureReleasePlan.Secrets(definition, release).Select(slot => slot.Name));
        Assert.Equal(["secrets"], AzureReleasePlan.Differences(Build(Shop).Services[0], release.Services[0]));

        const string made = "https://vault.example/secrets/password/1";
        release = release with { Passwords = [new("cache", made)] };
        var next = Build(definition, release);
        Assert.Equal([new("REDIS_PASSWORD", made)], next.Services[0].Secrets);
        Assert.Equal([new("CACHE_PASSWORD", made)], next.Services[1].Secrets);
        // Somebody's own secret of the same name starts empty.
        Assert.Empty(Build(Shop with { Services = [Web, Api, With(Cache, "REDIS_PASSWORD", null)] }, next).Services[0].Secrets);
        // A version without it doesn't forget it, because the program can have kept it in its files.
        Assert.Equal([new("cache", made)], Build(definition, Build(Shop, next)).Passwords);
    }

    [Fact]
    public void Every_service_gets_a_database_of_its_own_and_a_new_name_keeps_the_data()
    {
        var stored = Shop with { Resources = [new("store", "postgresql")], Connections = [.. Shop.Connections,
            new("web", "store", "DB_HOST", "host", null, new("DB_", "main")), new("api", "store", "PG_HOST", "host", null, new("PG_", "main"))] };
        var release = Build(stored);
        var (api, web) = (release.Services[1], release.Services[2]);
        Assert.Null(release.Services[0].Database);
        Assert.NotEqual(web.Database!.Name, api.Database!.Name);
        Assert.Matches(@"\A[a-z][a-z0-9_]{0,31}\z", web.Database.Name);
        Assert.Equal([new("MODE", "live"), new("API_URL", "http://" + api.App), new("DB_HOST", "db.example"), new("DB_DATABASE", web.Database.Name), new("DB_USER", web.Database.Name)], web.Variables);
        // Nobody is asked for a password.
        Assert.DoesNotContain(AzureReleasePlan.Secrets(stored, release), secret => secret.Name.EndsWith("PASSWORD"));

        const string password = "https://vault.example/secrets/password/1", connection = "https://vault.example/secrets/connection/1", url = "https://vault.example/secrets/url/1";
        web = release.Services[2] = web.SignsInWith(password, connection, url);
        Assert.Equal([new("DB_PASSWORD", password)], web.Secrets);
        var renamed = Build(stored with { Name = "Webshop" }, release).Services[2];
        Assert.Equal((web.Database, web.Secrets.Single()), (renamed.Database, renamed.Secrets.Single()));
        // The serving version still signs in with this password, so other settings must not replace it.
        var moved = Build(stored with { Connections = [new("web", "store", "SQL_HOST", "host", null, new("SQL_", "main", "Site__Connection"))] }, release).Services.Single(service => service.Name == "web");
        Assert.Equal(web.Database!.Name, moved.Database!.Name);
        Assert.Equal([new("SQL_PASSWORD", password), new("Site__Connection", connection)], moved.Secrets);
        // A program that chose its own names gets those and nothing else.
        var named = stored with { Connections = [new("web", "store", "DB_ADDR", "host", null, new("", "main", Into: new(Host: "DB_ADDR", Url: "DATABASE_URL")))] };
        var program = Build(named, release).Services.Single(service => service.Name == "web");
        Assert.Contains(new AzureVariable("DB_ADDR", "db.example"), program.Variables);
        Assert.Equal([new("DATABASE_URL", url)], program.Secrets);
        Assert.False(program.Database!.LacksUrl);
        // Packboat can't make a url for a password from before it knew those.
        release.Services[2] = web with { Database = web.Database with { Url = null } };
        Assert.True(Build(named, release).Services.Single(service => service.Name == "web").Database!.LacksUrl);
        Assert.False(Build(stored, release).Services[2].Database!.LacksUrl);
        // An own secret with the name of the old connection string starts empty.
        var own = Shop with { Services = [.. Shop.Services.Select(service => service.Name != "web" ? service : service with { Settings = [new("Site__Connection", true)] })] };
        release.Services[2] = moved;
        Assert.Contains(new AzureSecretSlot("web", "Site__Connection", false), AzureReleasePlan.Secrets(own, Build(own, release)));
        release.Services[2] = web;
        // Also when a failed version in between had no database, or not even the service.
        foreach (var failed in new[] { Build(Shop, release), Build(new("Other", [Cache], [], []), release, null) })
        {
            var again = Build(stored, failed, current: release).Services[2];
            Assert.Equal((web.App, web.Database, web.Secrets.Single()), (again.App, again.Database, again.Secrets.Single()));
        }
    }

    [Theory]
    [InlineData("web", "", "https://{0}.calm-sea.example")]
    [InlineData("web", "https://shop.example", "https://shop.example")]
    [InlineData("api", "", "")]
    [InlineData(null, "", "")]
    public void A_program_gets_its_own_address_when_it_is_public_and_nobody_filled_one_in(string? site, string value, string expected)
    {
        var web = Web with { Settings = [new("SITE_URL", false, value, Address: true), new("NOTE", false, "")] };
        var service = Build(Shop with { Services = [web, Api, Cache] }, site: site).Services[2];
        Assert.Equal([new("SITE_URL", string.Format(expected, service.App)), new("NOTE", "")], service.Variables.Take(2));
    }

    private static AzureRelease Build(ApplicationDefinition definition, AzureRelease? known = null, string? site = "web", AzureRelease? current = null, ServiceScale[]? scales = null) =>
        AzureReleasePlan.Build(new(new(Definition, 1), definition), null, site, known, Place, Domain, definition.Services.ToDictionary(service => service.Name, service => service.Name + "@sha256:0"), "db.example", current, scales);
    private static ImageIdentity Image(string name) => new("docker.io", "library/" + name, "sha256:" + new string('0', 64));
}
