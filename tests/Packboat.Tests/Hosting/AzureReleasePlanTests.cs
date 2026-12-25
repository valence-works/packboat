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
    public void It_says_what_Azure_can_not_run_yet()
    {
        Assert.Null(AzureReleasePlan.Problem(Shop));
        Assert.Contains("database", AzureReleasePlan.Problem(Shop with { Resources = [new("store", "postgres")] }));
        Assert.StartsWith("api keeps files", AzureReleasePlan.Problem(Shop with { Services = [Web, Api with { Mount = "/data" }] }));
        Assert.StartsWith("cache listens on port 443", AzureReleasePlan.Problem(Shop with { Services = [Web, Api, Cache with { Port = 443 }] }));
        Assert.StartsWith("api sets a user", AzureReleasePlan.Problem(Shop with { Services = [Web, Api with { User = "1000" }] }));
    }

    private static AzureRelease Build(ApplicationDefinition definition, AzureRelease? known = null, string? site = "web", ServiceScale[]? scales = null) =>
        AzureReleasePlan.Build(new(new(Definition, 1), definition), null, site, known, Place, Domain, definition.Services.ToDictionary(service => service.Name, service => service.Name + "@sha256:0"), scales);
    private static ImageIdentity Image(string name) => new("docker.io", "library/" + name, "sha256:" + new string('0', 64));
}
