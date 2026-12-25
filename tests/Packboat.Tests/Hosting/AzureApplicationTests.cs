using Azure.Core;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Hosting;

public sealed class AzureApplicationTests
{
    private const string Domain = "calm-sea.westeurope.azurecontainerapps.io";

    [Theory]
    [InlineData("http", false, "http://orders-api")]
    [InlineData("https", false, "https://orders-api.internal." + Domain)]
    [InlineData("host", false, "orders-api")]
    [InlineData("port", false, "80")]
    [InlineData("host-port", false, "orders-api:80")]
    [InlineData("http", true, "https://orders-api." + Domain)]
    [InlineData("host", true, "orders-api." + Domain)]
    public void A_consumer_gets_the_address_that_Azure_publishes_for_an_http_service(string format, bool isPublic, string expected) =>
        Assert.Equal(expected, AzureApplication.Address(new("web", "api", "API", format, 8080), Service("api", isPublic: isPublic), Domain));

    [Theory]
    [InlineData("tcp", "tcp://orders-api:5672")]
    [InlineData("host-port", "orders-api:5672")]
    public void Other_services_keep_their_port(string format, string expected) =>
        Assert.Equal(expected, AzureApplication.Address(new("web", "api", "API", format, 5672), Service("api") with { Http = false, Port = 5672 }, Domain));

    [Fact]
    public void Azure_accepts_the_names()
    {
        var definition = Guid.NewGuid();
        foreach (var (application, service) in new[] { ("Orders", "web"), ("1st shop", "web"), ("Zoë’s very long application name", "a-service-with-a-long-name"), ("—", "9") })
        {
            Assert.Matches(@"\A[a-z](?!.*--)[a-z0-9-]{0,30}[a-z0-9]\z", AzureApplication.AppName(definition, application, service));
            Assert.Matches(@"\A[0-9a-zA-Z-]{1,127}\z", AzureApplication.SecretName(definition, service, "ConnectionStrings__" + new string('X', 100)));
        }
        Assert.NotEqual(AzureApplication.AppName(definition, "Orders", "web"), AzureApplication.AppName(Guid.NewGuid(), "Orders", "web"));
        Assert.NotEqual(AzureApplication.SecretName(definition, "web", "A_B"), AzureApplication.SecretName(definition, "web", "A__B"));
    }

    internal static AzureService Service(string name, string image = "ok", bool isPublic = false, params AzureSecret[] secrets) =>
        new(name, "orders-" + name, $"docker.io/library/{image}@sha256:0", 8080, true, "/health", isPublic, [new("MODE", "test")], secrets);
}

public sealed class AzureApplicationRolloutTests
{
    private static readonly AzureCloudScope Scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, "packboat-test", "westeurope", null, false, null, null);
    private static readonly AzureEnvironment Place = new("/environments/staging", "calm-sea.example", "/network", "/logs", "https://vault.example", "/identity", Guid.NewGuid());
    private readonly SimulatedContainerApps azure = new();
    private readonly Guid definition = Guid.NewGuid(), environment = Guid.NewGuid();
    private readonly List<AzureApplicationProgress> reports = [];
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_first_deployment_starts_every_service_and_returns_the_public_address()
    {
        var first = Release();
        var result = await RunAsync(AzureApplicationAction.Deploy, first, null);
        Assert.Equal("https://orders-web.calm-sea.example/", result.Address);
        Assert.All(result.Services, service => Assert.Equal(AzureServiceState.Serving, service.State));
        Assert.Null(reports[0].Address);

        var web = azure.Apps["orders-web"]["properties"]!["configuration"]!;
        Assert.True((bool)web["ingress"]!["external"]!);
        Assert.False((bool)web["ingress"]!["allowInsecure"]!);
        Assert.False((bool)azure.Apps["orders-api"]["properties"]!["configuration"]!["ingress"]!["external"]!);
        Assert.Equal("https://vault.example/secrets/key/1", (string?)web["secrets"]![0]!["keyVaultUrl"]);
    }

    [Fact]
    public async Task An_update_switches_only_after_every_service_is_healthy_and_a_rollback_starts_the_old_version_again()
    {
        var (first, second) = (Release(), Release(secret: "2"));
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        azure.Log.Clear();
        await RunAsync(AzureApplicationAction.Deploy, second, first);
        var (api, web) = (second.Services[0], second.Services[1]);
        Assert.Equal([
            $"start {second.Revision(api)}", $"start {second.Revision(web)}", $"traffic {second.Revision(api)}", $"traffic {second.Revision(web)}",
            $"stop {first.Revision(api)}", $"stop {first.Revision(web)}"], azure.Log);
        // The previous version needs its own value when it starts again.
        Assert.Equal(["https://vault.example/secrets/key/2", "https://vault.example/secrets/key/1"],
            azure.Apps["orders-web"]["properties"]!["configuration"]!["secrets"]!.AsArray().Select(secret => (string)secret!["keyVaultUrl"]!));

        await RunAsync(AzureApplicationAction.Rollback, first, second);
        Assert.Equal([first.Revision(web)], azure.Active("orders-web"));
        Assert.Equal(first.Revision(web), azure.Serving("orders-web"));
    }

    [Theory]
    [InlineData("broken", "Exit code 134.")]
    [InlineData("silent", "It did not answer on /health in time.")]
    public async Task A_service_that_does_not_become_healthy_changes_nothing_for_visitors(string image, string reason)
    {
        var (first, second) = (Release(), Release(image));
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        azure.Log.Clear();
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, first));
        Assert.Equal($"web did not become healthy. {reason} The previous version keeps serving.", error.Message);
        Assert.DoesNotContain(azure.Log, change => change.StartsWith("traffic", StringComparison.Ordinal));
        foreach (var service in first.Services) Assert.Equal([first.Revision(service)], azure.Active(service.App));
        Assert.Equal(AzureServiceState.Failed, reports[^1].Services.Single(service => service.Service == "web").State);
        // The failure leaves nothing behind that looks like somebody else's change.
        await RunAsync(AzureApplicationAction.Deploy, Release(), first);
    }

    [Fact]
    public async Task A_run_that_was_interrupted_anywhere_continues()
    {
        var (first, second) = (Release(), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        azure.Log.Clear();
        // Stops the worker once before each change it makes.
        var stops = 0;
        while (true)
        {
            using var worker = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            var changes = 0;
            azure.Before = _ =>
            {
                if (changes++ == 1) worker.Cancel();
                worker.Token.ThrowIfCancellationRequested();
            };
            try { await RunAsync(AzureApplicationAction.Deploy, second, first, worker.Token); }
            catch (OperationCanceledException) when (stops++ < 20) { continue; }
            break;
        }
        foreach (var service in second.Services)
        {
            Assert.Equal(second.Revision(service), azure.Serving(service.App));
            Assert.Equal([second.Revision(service)], azure.Active(service.App));
        }
        Assert.InRange(stops, 3, 20);
        Assert.Equal(2, azure.Log.Count(change => change.StartsWith("start", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task A_switch_that_Azure_refuses_halfway_is_undone()
    {
        var (first, second) = (Release(), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        azure.Before = change =>
        {
            if (change == $"traffic {second.Revision(second.Services[1])}") throw new CloudOperationException("Azure refused.");
        };
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, first));
        Assert.Contains("previous version serves again", error.Message);
        foreach (var service in first.Services)
        {
            Assert.Equal(first.Revision(service), azure.Serving(service.App));
            Assert.Equal([first.Revision(service)], azure.Active(service.App));
        }
    }

    [Fact]
    public async Task A_change_made_in_the_Azure_portal_needs_a_new_review()
    {
        var first = Release();
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        azure.EditInPortal("orders-api");
        azure.Log.Clear();
        await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, Release(), first));
        Assert.Equal(["api"], reports[^1].Changed!);
        Assert.Empty(azure.Log);

        var second = Release();
        await RunAsync(AzureApplicationAction.Deploy, second, first, replace: true);
        Assert.Equal([second.Revision(second.Services[0])], azure.Active("orders-api"));
    }

    [Fact]
    public async Task An_app_of_somebody_else_is_never_touched()
    {
        var first = Release();
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        azure.Apps["orders-web"]["tags"]!["packboat-application"] = Guid.NewGuid().ToString("D");
        azure.Log.Clear();
        await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, Release(), first, replace: true));
        Assert.Empty(azure.Log);
        await RunAsync(AzureApplicationAction.Remove, null, first);
        Assert.Equal(["orders-web"], azure.Apps.Keys);
    }

    [Fact]
    public async Task A_service_that_left_the_application_stops_and_comes_back_with_a_rollback()
    {
        var first = Release();
        var second = first with { Id = Guid.NewGuid(), Services = [first.Services[1]] };
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await RunAsync(AzureApplicationAction.Deploy, second, first);
        Assert.Empty(azure.Active("orders-api"));
        await RunAsync(AzureApplicationAction.Rollback, first, second);
        Assert.Equal([first.Revision(first.Services[0])], azure.Active("orders-api"));
    }

    private AzureRelease Release(string image = "ok", string secret = "1") => new(Guid.NewGuid(), new(definition, 1), "Orders", null,
        [AzureApplicationTests.Service("api"), AzureApplicationTests.Service("web", image, true, new AzureSecret("KEY", "https://vault.example/secrets/key/" + secret))]);

    private Task<AzureApplicationProgress> RunAsync(AzureApplicationAction action, AzureRelease? release, AzureRelease? current,
        CancellationToken? ct = null, bool replace = false) =>
        new AzureApplicationRollout(new ContainerApps(new(azure), Scope, new Credential(), TimeSpan.Zero), Scope, Place,
            new(definition, environment, "Orders", action, release, current, replace),
            progress => { reports.Add(progress); return Task.CompletedTask; },
            new(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(200), TimeProvider.System)).RunAsync(ct ?? Stop);

    private sealed class Credential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext context, CancellationToken ct) => new("simulated", DateTimeOffset.MaxValue);
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct) => new(GetToken(context, ct));
    }
}
