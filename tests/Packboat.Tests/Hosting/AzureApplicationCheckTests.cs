using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Hosting;

/// <summary>What the worker sees of an application that runs in Container Apps.</summary>
public sealed class AzureApplicationCheckTests
{
    private static readonly AzureCloudScope Scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, "packboat-test", "westeurope", null, false, null, null);
    private static readonly AzureEnvironment Place = new("/environments/staging", "calm-sea.example", "/network", "/logs", "https://vault.example", "/identity", Guid.NewGuid(),
        Databases: new("staging-databases.example", "/setup", Guid.NewGuid(), "setup"));
    private readonly SimulatedContainerApps azure = new();
    private readonly AzureRelease release = new(Guid.NewGuid(), new(Guid.NewGuid(), 1), "Orders", null,
        [AzureApplicationTests.Service("api"), AzureApplicationTests.Service("web", isPublic: true) with { Copies = 2 }]);
    private readonly List<string> visits = [];
    private Func<HttpResponseMessage> site = () => new(HttpStatusCode.NotFound);
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_copy_and_the_public_address_count()
    {
        azure.Restarts = 2;
        var (api, web) = await CheckAsync();
        Assert.Equal((1, (string?)null, (string?)null), (api.Ready, api.Reason, api.Site));
        Assert.Equal((2, null, null), (web.Ready, web.Reason, web.Site));
        Assert.Equal([2, 2], web.Restarts.Values);
        Assert.Equal(["https://orders-web.calm-sea.example/"], visits);
    }

    [Fact]
    public async Task A_crashing_service_tells_why()
    {
        var (_, web) = await CheckAsync(() => azure.Break(release.Revision(release.Services[1])));
        Assert.Equal((0, "Exit code 134."), (web.Ready, web.Reason));
    }

    /// <summary>Azure still calls the revision healthy in this case.</summary>
    [Fact]
    public async Task A_service_that_runs_without_answering_its_check_is_not_ready()
    {
        var (_, web) = await CheckAsync(() => azure.Silence(release.Revision(release.Services[1])));
        Assert.Equal((0, "It runs, but its check on /health fails."), (web.Ready, web.Reason));
    }

    [Fact]
    public async Task A_public_address_that_was_closed_or_leads_to_another_version_is_noticed()
    {
        await StartAsync();
        var ingress = azure.Apps["orders-web"]["properties"]!["configuration"]!["ingress"]!;
        ingress["traffic"] = JsonNode.Parse("""[{"revisionName":"orders-web--0000001","weight":100},{"revisionName":"REVISION","weight":0}]""".Replace("REVISION", release.Revision(release.Services[1])));
        Assert.Equal((null, "Azure sends 100% of the visitors to another version."), await SiteAsync());
        Assert.Single(visits);
        ingress["traffic"] = JsonNode.Parse("""[{"latestRevision":true,"weight":100}]""");
        Assert.Equal((null, null), await SiteAsync());
        ingress["external"] = false;
        Assert.Equal(("Somebody closed the public address in Azure.", null), await SiteAsync());

        async Task<(string?, string?)> SiteAsync() => (await Check().RunAsync(release, Stop)).Where(row => row.Service == "web").Select(row => (row.Site, row.Detour)).Single();
    }

    // Copied from a real environment, where services were broken on purpose.
    [Theory]
    [InlineData("""{"ready":false,"started":false,"restartCount":1,"runningState":"Waiting","runningStateDetails":"Container is waiting with reason: CrashLoopBackOff on legion."}""", "It crashed, and Azure is starting it again.")]
    [InlineData("""{"ready":false,"started":false,"restartCount":2,"runningState":"Waiting","runningStateDetails":"Container is waiting with reason: PullingImage on legion."}""", "Azure is pulling its image to start it.")]
    [InlineData("""{"ready":false,"started":false,"restartCount":1,"runningState":"Running","runningStateDetails":"Container started at: 12/26/2026 10:17:00 AM."}""", "It is starting.")]
    [InlineData("""{"ready":false,"runningState":"Waiting","runningStateDetails":"Something new"}""", "Something new.")]
    public void Azures_words_become_plain_ones(string container, string expected) =>
        Assert.Equal(expected, AzureApplicationCheck.Reason(release.Services[1],
            ContainerAppCopy.From(new() { ["properties"] = new JsonObject { ["containers"] = new JsonArray(JsonNode.Parse(container)) } })));

    [Fact]
    public async Task One_sign_in_serves_many_checks()
    {
        var (made, expires) = (0, DateTimeOffset.UtcNow.AddHours(1));
        var credential = new CachedCredential(() =>
        {
            made++;
            return new SimulatedCredential(expires);
        });
        var arm = new Azure.Core.TokenRequestContext(["https://management.azure.com/.default"]);
        await Task.WhenAll(Enumerable.Range(0, 5).Select(async _ => await credential.GetTokenAsync(arm, Stop)));
        Assert.Equal(1, made);
        (credential, expires) = (new(() => { made++; return new SimulatedCredential(expires); }), DateTimeOffset.UtcNow.AddMinutes(4));
        await credential.GetTokenAsync(arm, Stop);
        await credential.GetTokenAsync(arm, Stop);
        Assert.Equal(3, made);
    }

    [Fact]
    public async Task A_service_that_was_stopped_or_deleted_in_Azure_has_no_copies()
    {
        var (api, _) = await CheckAsync(() => azure.Stop(release.Revision(release.Services[0])));
        // Nobody counted its requests. So when it runs again, an earlier count still tells that it failed.
        Assert.Equal((0, "Somebody stopped it in Azure.", true), (api.Ready, api.Reason, api.Uncounted));
        (api, _) = await CheckAsync(() => azure.Forget(release.Services[0].App));
        Assert.Equal((0, "It no longer exists in Azure."), (api.Ready, api.Reason));
    }

    [Fact]
    public async Task A_server_error_or_no_answer_is_a_problem_of_the_address()
    {
        site = () => new(HttpStatusCode.BadGateway);
        Assert.Equal("The public address answers with HTTP 502.", (await CheckAsync()).Web.Site);
        site = () => throw new HttpRequestException();
        Assert.Equal("The public address doesn’t answer.", (await CheckAsync()).Web.Site);
        site = () => throw new TaskCanceledException();
        Assert.Contains("within 10 seconds", (await CheckAsync()).Web.Site);
    }

    [Fact]
    public async Task Requests_that_failed_count_for_this_version_only()
    {
        var web = release.Revision(release.Services[1]);
        azure.Requests = new() { [(web, "2xx")] = 20, [(web, "4xx")] = 7, [(web, "5xx")] = 3, [("orders-web--pb-older", "5xx")] = 100 };
        Assert.Equal(new(60, 6), (await CheckAsync()).Web.Requests);
        // Azure Monitor runs two minutes behind.
        Assert.Contains("timespan=2026-12-26T11:53:00Z/2026-12-26T11:58:00Z", azure.Measured);
    }

    [Fact]
    public async Task The_rest_still_counts_when_Azure_Monitor_does_not_answer()
    {
        azure.Requests = null;
        var (_, web) = await CheckAsync();
        Assert.Equal((2, null, null, true), (web.Ready, web.Site, web.Requests, web.Uncounted));
        (azure.Requests, azure.MeasureCode) = ([], "Throttled");
        (_, web) = await CheckAsync();
        Assert.Equal((null, true), (web.Requests, web.Uncounted));
        azure.Counting = Timeout.InfiniteTimeSpan;
        (_, web) = await CheckAsync();
        Assert.Equal((2, true), (web.Ready, web.Uncounted));
    }

    [Fact]
    public async Task Only_a_service_that_speaks_HTTP_has_requests()
    {
        await StartAsync();
        var seen = await Check().RunAsync(release with { Services = [release.Services[0] with { Http = false }] }, Stop);
        Assert.Equal((null, false, null), (seen.Single().Requests, seen.Single().Uncounted, azure.Measured));
    }

    [Theory]
    [InlineData("Ready", 1, null)]
    [InlineData("Updating", 1, null)]
    [InlineData("Stopped", 0, "Somebody stopped it in Azure.")]
    [InlineData("Restarting", 0, "It is starting.")]
    [InlineData("Unheard", 0, "Azure says that it is “Unheard”.")]
    [InlineData(null, 0, "It no longer exists in Azure.")]
    public async Task The_database_server_counts_when_a_service_uses_it(string? state, int ready, string? reason)
    {
        await StartAsync();
        azure.DatabaseServer = state;
        Assert.DoesNotContain(await Check().RunAsync(release, Stop), row => row.Service == ServiceObservation.DatabaseServer);
        var stored = release with { Services = [release.Services[0] with { Database = new("orders", "DB_PASSWORD") }, release.Services[1]] };
        var server = (await Check().RunAsync(stored, Stop))[^1];
        Assert.Equal((ServiceObservation.DatabaseServer, ready, reason), (server.Service, server.Ready, server.Reason));
    }

    [Fact]
    public async Task Nothing_is_claimed_about_an_application_when_Azure_does_not_answer()
    {
        await StartAsync();
        azure.Look = _ => throw new HttpRequestException();
        await Assert.ThrowsAsync<CloudOperationException>(() => Check().RunAsync(release, Stop));
    }

    private AzureManagement Management => new(new(azure), new SimulatedCredential(), TimeSpan.Zero);

    private AzureApplicationCheck Check() => new(new(Management, Scope), new(Management, Scope, Place), new(new RoutingHandler(request =>
    {
        visits.Add(request.RequestUri!.AbsoluteUri);
        return site();
    })), Place, new Clock { Now = Clock.Start.AddSeconds(30) }, NullLogger.Instance) { Patience = azure.Counting == default ? TimeSpan.FromSeconds(10) : TimeSpan.FromMilliseconds(50) };

    private async Task<(ServiceObservation Api, ServiceObservation Web)> CheckAsync(Action? happens = null)
    {
        await StartAsync();
        happens?.Invoke();
        var seen = await Check().RunAsync(release, Stop);
        return (seen.Single(row => row.Service == "api"), seen.Single(row => row.Service == "web"));
    }

    /// <summary>The real rollout, so this looks for what that makes.</summary>
    private async Task StartAsync()
    {
        var pace = new AzureRolloutPace(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(200), TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeProvider.System);
        await using var output = new AzureOutput(new(new SimulatedStreams()), new(new(new(new SimulatedStreams()), new SimulatedCredential(), TimeSpan.Zero), Scope), new(DateTime.UtcNow), pace);
        await new AzureApplicationRollout(new(Management, Scope), new(Management, Scope, Place), new(Management, Scope, Place), new(Management, Scope, Place, pace.Clock), Scope, Place,
            new(release.Version.Id, Guid.NewGuid(), "Orders", AzureApplicationAction.Deploy, release, null), _ => Task.CompletedTask, output, pace).RunAsync(Stop);
    }
}
