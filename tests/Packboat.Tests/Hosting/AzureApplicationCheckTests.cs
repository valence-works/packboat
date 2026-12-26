using System.Net;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Hosting;

/// <summary>What the worker sees of an application that runs in Container Apps.</summary>
public sealed class AzureApplicationCheckTests
{
    private static readonly AzureCloudScope Scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, "packboat-test", "westeurope", null, false, null, null);
    private static readonly AzureEnvironment Place = new("/environments/staging", "calm-sea.example", "/network", "/logs", "https://vault.example", "/identity", Guid.NewGuid());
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
        Assert.Equal((0, "Somebody stopped it in Azure."), (api.Ready, api.Reason));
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
    public async Task Nothing_is_claimed_about_an_application_when_Azure_does_not_answer()
    {
        await StartAsync();
        azure.Look = _ => throw new HttpRequestException();
        await Assert.ThrowsAsync<CloudOperationException>(() => Check().RunAsync(release, Stop));
    }

    private AzureManagement Management => new(new(azure), new SimulatedCredential(), TimeSpan.Zero);

    private AzureApplicationCheck Check() => new(new(Management, Scope), new(new RoutingHandler(request =>
    {
        visits.Add(request.RequestUri!.AbsoluteUri);
        return site();
    })), Place);

    private async Task<(ServiceObservation Api, ServiceObservation Web)> CheckAsync(Action? happens = null)
    {
        await StartAsync();
        happens?.Invoke();
        var seen = await Check().RunAsync(release, Stop);
        return (seen.Single(row => row.Service == "api"), seen.Single(row => row.Service == "web"));
    }

    /// <summary>The real rollout, so this looks for what that makes.</summary>
    private Task StartAsync()
    {
        var pace = new AzureRolloutPace(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(10), TimeProvider.System);
        return new AzureApplicationRollout(new(Management, Scope), new(Management, Scope, Place), new(Management, Scope, Place), new(Management, Scope, Place, pace.Clock), Scope, Place,
            new(release.Version.Id, Guid.NewGuid(), "Orders", AzureApplicationAction.Deploy, release, null), _ => Task.CompletedTask, pace).RunAsync(Stop);
    }
}
