using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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
        var (environment, definition) = (Guid.NewGuid(), Guid.NewGuid());
        foreach (var (application, service) in new[] { ("Orders", "web"), ("1st shop", "web"), ("Zoë’s very long application name", "a-service-with-a-long-name"), ("—", "9") })
        {
            Assert.Matches(@"\A[a-z](?!.*--)[a-z0-9-]{0,30}[a-z0-9]\z", AzureApplication.AppName(environment, definition, application, service));
            Assert.Matches(@"\A[0-9a-zA-Z-]{1,127}\z", AzureApplication.SecretName(definition, service, "ConnectionStrings__" + new string('X', 100)));
        }
        Assert.NotEqual(AzureApplication.AppName(environment, definition, "Orders", "web"), AzureApplication.AppName(environment, Guid.NewGuid(), "Orders", "web"));
        // Environments of one cloud connection share a resource group, and Azure allows a name once per group.
        Assert.NotEqual(AzureApplication.AppName(environment, definition, "Orders", "web"), AzureApplication.AppName(Guid.NewGuid(), definition, "Orders", "web"));
        Assert.NotEqual(AzureApplication.SecretName(definition, "web", "A_B"), AzureApplication.SecretName(definition, "web", "A__B"));
    }

    internal static AzureService Service(string name, string image = "ok", bool isPublic = false, params AzureSecret[] secrets) =>
        new(name, "orders-" + name, $"docker.io/library/{image}@sha256:0", 8080, true, "/health", isPublic, [new("MODE", "test")], secrets);
}

public sealed class AzureApplicationRolloutTests
{
    private static readonly AzureCloudScope Scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, "packboat-test", "westeurope", null, false, null, null);
    private static readonly AzureEnvironment Place = new("/environments/staging", "calm-sea.example", "/network", "/logs", "https://vault.example", "/identity", Guid.NewGuid(), "pbstaging",
        new("staging.postgres.example", "/setup-identity", Guid.NewGuid(), "pb-staging-databases"));
    private AzureManagement Management => new(new(azure), new SimulatedCredential(), TimeSpan.Zero);
    private readonly SimulatedContainerApps azure = new();
    private readonly SimulatedStreams streams = new();
    private readonly Guid definition = Guid.NewGuid(), environment = Guid.NewGuid();
    private readonly List<AzureApplicationProgress> reports = [];
    private readonly RolloutOutput output = new(DateTime.UtcNow.AddMinutes(-1));
    private Guid[]? failed;
    private AzureRolloutPace pace = new(TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(200), TimeSpan.Zero, TimeSpan.FromSeconds(10), TimeProvider.System);
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_first_deployment_starts_every_service_and_returns_the_public_address()
    {
        var first = Release();
        var result = await RunAsync(AzureApplicationAction.Deploy, first, null);
        Assert.Equal("https://orders-web.calm-sea.example/", result.Address);
        Assert.All(result.Services, service => Assert.Equal(AzureServiceState.Serving, service.State));
        Assert.Null(reports[0].Address);
        // The page shows what a service does and for how long, so a step keeps the time that it began.
        var steps = reports.Select(report => report.Services[1]).DistinctBy(service => service.SinceUtc).ToArray();
        Assert.Equal([(AzureServiceState.Waiting, null), (AzureServiceState.Starting, "Getting its settings ready."), (AzureServiceState.Starting, "Azure is getting its image."),
            (AzureServiceState.Starting, null), (AzureServiceState.Healthy, null), (AzureServiceState.Serving, null)], steps.Select(service => (service.State, service.Detail)));
        Assert.Equal(steps.OrderBy(service => service.SinceUtc), steps);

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
        Assert.Equal(["https://vault.example/secrets/key/1", "https://vault.example/secrets/key/2"],
            azure.Apps["orders-web"]["properties"]!["configuration"]!["secrets"]!.AsArray().Select(secret => (string)secret!["keyVaultUrl"]!).Order());

        await RunAsync(AzureApplicationAction.Rollback, first, second);
        Assert.Equal([first.Revision(web)], azure.Active("orders-web"));
        Assert.Equal(first.Revision(web), azure.Serving("orders-web"));
    }

    [Theory]
    [InlineData("broken", "Exit code 134.")]
    [InlineData("silent", "Its check on /health did not succeed in time.")]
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

    [Theory]
    [InlineData(0)]
    // It stopped once, and Azure keeps counting that while it runs again.
    [InlineData(1)]
    public async Task Somebody_reads_what_a_failing_check_answers_while_it_waits_and_when_it_gives_up(int restarts)
    {
        azure.Restarts = restarts;
        var clock = new Clock();
        pace = pace with { Patience = TimeSpan.FromMinutes(6), Clock = clock };
        var release = Release("silent");
        streams.Lines["orders-web"] = [new JsonObject { ["TimeStamp"] = DateTime.UtcNow.ToString("O"), ["Type"] = "Warning",
            ["ReplicaName"] = release.Revision(release.Services[1]) + "-5b8f5", ["Msg"] = "Probe of Readiness failed with status code: 404" }.ToJsonString()];
        // The output comes in beside the rollout.
        azure.Look = path =>
        {
            if (!path.Contains("/orders-web/") || !path.EndsWith("/replicas", StringComparison.Ordinal)) return;
            clock.Now += TimeSpan.FromSeconds(10);
            SpinWait.SpinUntil(() => streams.Read.Count(read => read.Address.AbsolutePath.Contains("orders-web")) > 3, TimeSpan.FromSeconds(10));
        };
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, release, null));
        Assert.Equal("web did not become healthy. Its check on /health kept giving HTTP 404. Nothing is live yet.", error.Message);
        // It appears once, and is right about the time that is left from then on.
        var steps = reports.Select(report => report.Services[1]).ToArray();
        var fails = Assert.Single(steps.Where(step => step.Detail?.StartsWith("It runs", StringComparison.Ordinal) == true).DistinctBy(step => (step.Detail, step.SinceUtc)));
        var left = Regex.Match(fails.Detail!, "^It runs, but its check on /health gives HTTP 404\\. Packboat gives up in about ([1-6]) minutes?\\.$");
        Assert.True(left.Success, fails.Detail);
        Assert.InRange(steps.First(step => step.State == AzureServiceState.Failed).SinceUtc!.Value - fails.SinceUtc!.Value - TimeSpan.FromMinutes(int.Parse(left.Groups[1].Value)), TimeSpan.FromSeconds(-31), TimeSpan.FromSeconds(60));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(8080)]
    public async Task A_program_that_keeps_stopping_never_counts_as_healthy(int? port)
    {
        // Nothing runs that long here, so only the stops decide.
        pace = pace with { Patience = TimeSpan.FromHours(1), Steady = TimeSpan.FromHours(1) };
        var release = Release("crashing");
        release = release with { Services = [release.Services[0], release.Services[1] with { Port = port, Http = port is not null, Public = false, Readiness = null }] };
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, release, null));
        Assert.Equal("web did not become healthy. It keeps stopping. Nothing is live yet.", error.Message);
        Assert.DoesNotContain(azure.Log, change => change.StartsWith("traffic", StringComparison.Ordinal));
        var said = output.Take().Single(row => row.Service == "web").Lines.Select(line => line.Text).ToArray();
        Assert.Contains("It stopped, and Azure is starting it again.", said);
        Assert.DoesNotContain(said, text => text.StartsWith("Healthy", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, "settling", 30)]
    [InlineData(8080, "settling", 30)]
    [InlineData(8080, "replaced", 30)]
    [InlineData(null, "ok", 30)]
    [InlineData(8080, "ok", 10)]
    public async Task A_program_has_to_keep_running_before_it_counts_as_healthy(int? port, string image, int seconds)
    {
        // Every look at the copies of this service takes one second, and nothing else takes time.
        var clock = new Clock();
        pace = pace with { Patience = TimeSpan.FromHours(1), Steady = TimeSpan.FromSeconds(30), Clock = clock };
        azure.Look = path =>
        {
            if (path.Contains("/orders-web/") && path.EndsWith("/replicas", StringComparison.Ordinal)) clock.Now += TimeSpan.FromSeconds(1);
        };
        var release = Release(image);
        release = release with { Services = [release.Services[1] with { Port = port, Http = port is not null, Public = false, Readiness = null }] };
        var result = await RunAsync(AzureApplicationAction.Deploy, release, null);
        Assert.Equal(AzureServiceState.Serving, Assert.Single(result.Services).State);
        var steps = reports.Select(report => report.Services[0]).DistinctBy(service => (service.State, service.Detail)).ToArray();
        var checks = steps.Single(step => step.Detail == $"It started{(image == "ok" ? "" : " again")}. Packboat checks that it keeps running.");
        Assert.Equal(TimeSpan.FromSeconds(seconds), steps.Single(step => step.State == AzureServiceState.Healthy).SinceUtc - checks.SinceUtc);
        Assert.Equal(image != "ok", steps.Any(step => step.Detail == "It stopped, and Azure is starting it again."));
    }

    [Fact]
    public async Task Visitors_move_when_all_copies_are_ready_and_a_rollback_restores_the_old_number()
    {
        var first = Scaled("ok", 2);
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        var template = azure.Apps["orders-web"]["properties"]!["template"]!;
        Assert.Equal("""{"minReplicas":2,"maxReplicas":2}""", template["scale"]!.ToJsonString());
        Assert.Equal("""{"cpu":1.25,"memory":"2.5Gi"}""", template["containers"]![0]!["resources"]!.ToJsonString());
        Assert.Equal("""["web","--fast"]""", template["containers"]![0]!["args"]!.ToJsonString());
        // The entrypoint of the image stays, and a service without a command says nothing about it.
        Assert.Null(template["containers"]![0]!["command"]);
        Assert.False(azure.Apps["orders-api"]["properties"]!["template"]!["containers"]![0]!.AsObject().ContainsKey("args"));

        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, Scaled("crowded", 3), first));
        Assert.Equal("web did not become healthy. Only 1 of 3 copies started in time. The previous version keeps serving.", error.Message);
        Assert.Equal(first.Revision(first.Services[1]), azure.Serving("orders-web"));
        // All copies are there, so their number is not what went wrong.
        error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, Scaled("restarted", 3), first));
        Assert.DoesNotContain("copies", error.Message);

        var second = Scaled("ok", 1);
        await RunAsync(AzureApplicationAction.Deploy, second, first);
        await RunAsync(AzureApplicationAction.Rollback, first, second);
        Assert.Equal([first.Revision(first.Services[1])], azure.Active("orders-web"));

        AzureRelease Scaled(string image, int copies) => Release(image) is var release
            ? release with { Services = [release.Services[0], release.Services[1] with { Copies = copies, Cpu = 1.25m, Memory = 2.5m, Command = ["web", "--fast"] }] } : release;
    }

    [Fact]
    public async Task Visitors_stay_when_a_copy_stops_while_another_service_still_starts()
    {
        var release = Release("slow");
        release = release with { Services = [release.Services[0] with { Image = "waning", Copies = 2 }, release.Services[1] with { Copies = 2 }] };
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, release, null));
        Assert.StartsWith("api did not become healthy. Only 1 of 2 copies started in time.", error.Message);
        Assert.DoesNotContain(azure.Log, change => change.StartsWith("traffic", StringComparison.Ordinal));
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

    [Theory]
    [InlineData("traffic orders-api")]
    [InlineData("traffic orders-web")]
    [InlineData("stop orders-api")]
    [InlineData("stop orders-web")]
    public async Task A_version_that_breaks_after_an_interrupted_switch_gives_its_visitors_back(string last)
    {
        // The versions come from different registries, and the first one needs its sign-in to start again.
        var (first, second) = (FromAzure(Release()), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await InterruptAsync(second, first, last);
        azure.Break(second.Revision(second.Services[1]));
        azure.Warmup = 3;
        var lost = WatchVisitors();
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, first));
        Assert.Equal("web did not become healthy. Exit code 134. The switch was undone. The previous version keeps serving.", error.Message);
        Assert.Equal(AzureServiceState.Failed, reports[^1].Services.Single(service => service.Service == "web").State);
        Assert.Empty(lost);
        AssertServes(first);
    }

    [Fact]
    public async Task A_switch_that_fails_after_an_interrupted_one_gives_all_visitors_back()
    {
        var (first, second) = (Release(), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await InterruptAsync(second, first, "traffic orders-web");
        // Azure answers until the next worker finds everything healthy, and then fails one request and all its retries.
        var lost = WatchVisitors();
        var failures = 0;
        azure.Read = path =>
        {
            if (failures < 5 && reports[^1].Services.All(service => service.State == AzureServiceState.Healthy) && path.EndsWith("/orders-api", StringComparison.Ordinal))
            {
                failures++;
                throw new TaskCanceledException();
            }
        };
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, first));
        Assert.Equal("Azure did not answer. The switch was undone. The previous version keeps serving.", error.Message);
        Assert.Empty(lost);
        // Going back can take minutes, so the page says what failed before that and not only after it.
        Assert.All(reports[^2..], report => Assert.Contains(report.Services, service => service.State == AzureServiceState.Failed));
        AssertServes(first);
    }

    [Fact]
    public async Task An_undo_that_was_interrupted_still_waits_for_the_previous_version()
    {
        var (first, second) = (Release(), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await InterruptAsync(second, first, "stop orders-web");
        azure.Break(second.Revision(second.Services[1]));
        azure.Warmup = 5;
        await InterruptAsync(second, first, "start orders-web");
        var lost = WatchVisitors();
        await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, first));
        Assert.Empty(lost);
        AssertServes(first);
    }

    [Fact]
    public async Task A_service_that_needs_another_one_goes_back_after_it()
    {
        var (first, second) = (Release(), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await InterruptAsync(second, first, "stop orders-web");
        azure.Break(second.Revision(second.Services[0]));
        azure.Needs = ("orders-web", "orders-api");
        var lost = WatchVisitors();
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, first));
        Assert.EndsWith("The switch was undone. The previous version keeps serving.", error.Message);
        Assert.Empty(lost);
        AssertServes(first);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_service_that_left_the_application_comes_back_healthy(bool crashes)
    {
        var (first, second) = (Release(), Release());
        second = second with { Services = [second.Services[1]] };
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await InterruptAsync(second, first, "stop orders-web");
        // The old api stops too, as when the worker got one step further.
        var api = first.Revision(first.Services[0]);
        azure.Stop(api);
        azure.Break(second.Revision(second.Services[0]));
        azure.Warmup = 3;
        if (crashes) azure.Break(api);
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, first));
        Assert.EndsWith(crashes ? "visitors may see a mix of two versions. Deploy again." : "The switch was undone. The previous version keeps serving.", error.Message);
        Assert.Equal(!crashes, azure.IsHealthy(api));
        Assert.Equal(first.Revision(first.Services[1]), azure.Serving("orders-web"));
    }

    [Fact]
    public async Task One_service_that_can_not_go_back_does_not_keep_the_others()
    {
        var (first, second) = (Release(), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await InterruptAsync(second, first, "stop orders-api");
        azure.Break(second.Revision(second.Services[1]));
        azure.Break(first.Revision(first.Services[0]));
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, first));
        Assert.EndsWith("visitors may see a mix of two versions. Deploy again.", error.Message);
        Assert.Equal(first.Revision(first.Services[1]), azure.Serving("orders-web"));
        Assert.Equal(second.Revision(second.Services[0]), azure.Serving("orders-api"));
        Assert.Contains(second.Revision(second.Services[0]), azure.Active("orders-api"));

        // The next attempt fails as well, but now the first version can start.
        failed = [second.Id];
        azure.Repair(first.Revision(first.Services[0]));
        error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, Release("broken"), first));
        Assert.EndsWith("The switch was undone. The previous version keeps serving.", error.Message);
        foreach (var service in first.Services) Assert.Equal(first.Revision(service), azure.Serving(service.App));
    }

    [Fact]
    public async Task A_service_without_a_port_also_comes_back()
    {
        AzureRelease Mailer() => new(Guid.NewGuid(), new(definition, 1), "Orders", null, [AzureApplicationTests.Service("mailer") with { Port = null, Readiness = null }]);
        var (first, second) = (Mailer(), Mailer());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await InterruptAsync(second, first, "stop orders-mailer");
        azure.Break(second.Revision(second.Services[0]));
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, first));
        // It has no visitors that could switch.
        Assert.Equal("mailer did not become healthy. Exit code 134. The previous version keeps serving.", error.Message);
        Assert.Equal([first.Revision(first.Services[0])], azure.Active("orders-mailer"));
    }

    [Fact]
    public async Task A_first_version_that_breaks_after_an_interrupted_switch_closes_its_address()
    {
        var first = Release();
        await InterruptAsync(first, null, "traffic orders-web");
        azure.Break(first.Revision(first.Services[1]));
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, first, null));
        Assert.EndsWith("The switch was undone. Nothing is live yet.", error.Message);
        Assert.False((bool)azure.Apps["orders-web"]["properties"]!["configuration"]!["ingress"]!["external"]!);
        Assert.Empty(azure.Active("orders-web"));
    }

    [Fact]
    public async Task The_next_attempt_closes_an_address_that_a_failed_first_one_left_open()
    {
        var (first, second) = (Release(), Release("broken"));
        await InterruptAsync(first, null, "traffic orders-web");
        azure.Break(first.Revision(first.Services[1]));
        azure.Before = change => { if (change.StartsWith("traffic", StringComparison.Ordinal)) throw new CloudOperationException("Azure refused."); };
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, first, null));
        Assert.EndsWith("visitors may see a mix of two versions. Deploy again.", error.Message);
        azure.Before = null;
        failed = [first.Id];
        error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, null));
        Assert.EndsWith("The switch was undone. Nothing is live yet.", error.Message);
        Assert.False((bool)azure.Apps["orders-web"]["properties"]!["configuration"]!["ingress"]!["external"]!);
    }

    [Fact]
    public async Task A_job_that_crashed_before_the_update_does_not_look_like_a_switch()
    {
        var first = Release();
        first = first with { Services = [.. first.Services, AzureApplicationTests.Service("mailer") with { Port = null, Readiness = null }] };
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        var job = first.Revision(first.Services[2]);
        azure.Break(job);
        azure.Stop(job);
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, Release("broken"), first));
        Assert.Equal("web did not become healthy. Exit code 134. The previous version keeps serving.", error.Message);
        AssertServes(first with { Services = first.Services[..2] });
    }

    [Fact]
    public async Task A_public_service_that_returns_and_fails_did_not_switch()
    {
        var first = Release();
        var second = Release();
        second = second with { Services = [second.Services[0]] };
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await RunAsync(AzureApplicationAction.Deploy, second, first);
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, Release("broken"), second));
        Assert.Equal("web did not become healthy. Exit code 134. The previous version keeps serving.", error.Message);
        Assert.Empty(azure.Active("orders-web"));
    }

    /// <summary>Stops a worker right after this change, before it can tell anybody.</summary>
    private async Task InterruptAsync(AzureRelease release, AzureRelease? current, string last)
    {
        using var worker = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        azure.Done = change => { if (change.StartsWith(last, StringComparison.Ordinal)) worker.Cancel(); };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(AzureApplicationAction.Deploy, release, current, worker.Token));
        azure.Done = null;
    }

    /// <summary>Collects every change that leaves visitors at a version that doesn't run or isn't healthy yet.</summary>
    private List<string> WatchVisitors()
    {
        var lost = new List<string>();
        azure.Before = change =>
        {
            var revision = change[(change.IndexOf(' ') + 1)..];
            if (change == "stop " + azure.Serving(revision[..revision.IndexOf("--", StringComparison.Ordinal)]) ||
                change.StartsWith("traffic", StringComparison.Ordinal) && !azure.IsHealthy(revision)) lost.Add(change);
        };
        return lost;
    }

    private void AssertServes(AzureRelease release)
    {
        foreach (var service in release.Services)
        {
            Assert.Equal(release.Revision(service), azure.Serving(service.App));
            Assert.Equal([release.Revision(service)], azure.Active(service.App));
        }
    }

    private static AzureRelease FromAzure(AzureRelease release) =>
        release with { Services = [.. release.Services.Select(service => service with { Image = service.Image.Replace("docker.io", "shop.azurecr.io") })] };

    [Fact]
    public async Task The_public_address_opens_only_when_every_service_is_healthy()
    {
        bool Open() => (bool)azure.Apps["orders-web"]["properties"]!["configuration"]!["ingress"]!["external"]!;
        var broken = Release();
        broken = broken with { Services = [broken.Services[1], broken.Services[0] with { Image = "docker.io/library/broken@sha256:0" }] };
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, broken, null));
        Assert.EndsWith("Nothing is live yet.", error.Message);
        Assert.False(Open());
        Assert.Empty(azure.Active("orders-web"));
        await RunAsync(AzureApplicationAction.Deploy, Release(), null);
        Assert.True(Open());
    }

    [Fact]
    public async Task A_rollback_after_a_failed_update_still_has_its_own_secret()
    {
        var (first, second) = (Release(), Release(secret: "2"));
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await RunAsync(AzureApplicationAction.Deploy, second, first);
        var broken = Release("broken", "3");
        await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, broken, second));
        await RunAsync(AzureApplicationAction.Rollback, first, second);
        Assert.Equal(first.Revision(first.Services[1]), azure.Serving("orders-web"));

        // Azure lets somebody remove a secret that only a stopped revision uses, so it has to come back before that one starts.
        var secrets = azure.Apps["orders-web"]["properties"]!["configuration"]!["secrets"]!.AsArray();
        secrets.Remove(secrets.Single(secret => (string?)secret!["name"] == second.Services[1].Secrets[0].Key));
        await RunAsync(AzureApplicationAction.Rollback, second, first);
        Assert.Equal(second.Revision(second.Services[1]), azure.Serving("orders-web"));

        // A new version replaces the template of the failed attempt, so its secret goes.
        await RunAsync(AzureApplicationAction.Deploy, Release(secret: "4"), second);
        Assert.DoesNotContain(azure.Apps["orders-web"]["properties"]!["configuration"]!["secrets"]!.AsArray(), secret => (string?)secret!["name"] == broken.Services[1].Secrets[0].Key);
    }

    [Theory]
    [InlineData("refused", "Azure refused.")]
    [InlineData("timeout", "Azure did not answer.")]
    [InlineData("unexpected", "Something unexpected went wrong.")]
    [InlineData("accepted, then failed", "No capacity.")]
    [InlineData("accepted, then failed by location", "No capacity.")]
    public async Task A_switch_that_fails_halfway_is_undone(string failure, string reason)
    {
        var (first, second) = (Release(), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        var last = $"traffic {second.Revision(second.Services[1])}";
        if (failure.StartsWith("accepted", StringComparison.Ordinal)) (azure.Refused, azure.ByLocation) = (last, failure.EndsWith("location", StringComparison.Ordinal));
        else azure.Before = change =>
        {
            if (change == last) throw failure switch
            {
                "refused" => new CloudOperationException("Azure refused."), "timeout" => new TaskCanceledException(), _ => new InvalidOperationException()
            };
        };
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, first));
        Assert.Equal($"{reason} The switch was undone. The previous version keeps serving.", error.Message);
        Assert.Equal(AzureServiceState.Failed, reports[^1].Services.Single(service => service.Service == "web").State);
        Assert.Null(reports[^1].Address);
        foreach (var service in first.Services)
        {
            Assert.Equal(first.Revision(service), azure.Serving(service.App));
            Assert.Equal([first.Revision(service)], azure.Active(service.App));
        }
    }

    [Fact]
    public async Task It_says_so_when_a_failed_switch_can_not_be_undone()
    {
        var (first, second) = (Release(), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        azure.Before = change =>
        {
            if (change == $"traffic {second.Revision(second.Services[1])}" || change == $"traffic {first.Revision(first.Services[0])}") throw new CloudOperationException("Azure refused.");
        };
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, second, first));
        Assert.Contains("a mix of two versions", error.Message);
        // The new api still has visitors, so it must keep running.
        Assert.Contains(second.Revision(second.Services[0]), azure.Active("orders-api"));

        // Deploying again is the advice, also when the next attempt fails too.
        azure.Before = null;
        failed = [second.Id];
        var third = Release("broken");
        error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, third, first));
        Assert.StartsWith("web did not become healthy.", error.Message);
        failed = new AzureApplicationInput(definition, environment, "Orders", AzureApplicationAction.Deploy, third, first, Failed: failed).FailedWithThis();
        var fourth = Release();
        await RunAsync(AzureApplicationAction.Deploy, fourth, first);
        Assert.Equal([fourth.Revision(fourth.Services[0])], azure.Active("orders-api"));
    }

    [Fact]
    public async Task A_first_switch_that_fails_closes_the_public_address()
    {
        var first = Release();
        first = first with { Services = [first.Services[1], first.Services[0]] };
        // The site opens first. The api then gets a reason to change, and Azure refuses that.
        var opened = false;
        azure.Refused = $"traffic {first.Revision(first.Services[1])}";
        azure.Moved = app =>
        {
            if (app != "orders-web" || opened) return;
            opened = true;
            azure.Apps["orders-api"]["properties"]!["configuration"]!["ingress"]!["targetPort"] = 1;
        };
        await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, first, null));
        Assert.True(opened);
        Assert.False((bool)azure.Apps["orders-web"]["properties"]!["configuration"]!["ingress"]!["external"]!);
    }

    [Fact]
    public async Task Every_running_version_keeps_the_sign_in_to_its_registry()
    {
        var first = FromAzure(Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, Release("broken"), first));
        Assert.True(azure.Healthy("orders-web"));

        var second = Release();
        await RunAsync(AzureApplicationAction.Deploy, second, first);
        await RunAsync(AzureApplicationAction.Rollback, first, second);
        Assert.True(azure.Healthy("orders-web"));
        await RunAsync(AzureApplicationAction.Rollback, second, first);

        // A failed attempt from an Azure registry doesn't look like somebody else's change either.
        await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, FromAzure(Release("broken")), second));
        var third = Release();
        await RunAsync(AzureApplicationAction.Deploy, third, second);
        Assert.Empty(Registries());

        // A rollback sends no template, so the app still names the image of the failed attempt.
        await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, FromAzure(Release("broken")), third));
        await RunAsync(AzureApplicationAction.Rollback, second, third);
        Assert.Equal("shop.azurecr.io", (string?)Assert.Single(Registries())!["server"]);

        JsonArray Registries() => azure.Apps["orders-web"]["properties"]!["configuration"]!["registries"]!.AsArray();
    }

    [Theory]
    [InlineData("AbacRepositoryPermissions", "b93aa761-3e63-49ed-ac28-beffa264f7ac")]
    [InlineData("LegacyRegistryPermissions", "7f951dda-4ed3-4680-a7ca-43fe172d538d")]
    public async Task An_environment_gets_pull_access_to_a_registry_of_the_same_connection(string mode, string role)
    {
        azure.Registry = mode;
        // Azure needs a moment before new access works.
        azure.PullsRefused = 3;
        await RunAsync(AzureApplicationAction.Deploy, FromAzure(Release()), null);
        var given = Assert.Single(azure.Access);
        Assert.EndsWith(role, (string?)given["properties"]!["roleDefinitionId"]);
        Assert.Equal("apps-principal", (string?)given["properties"]!["principalId"]);
        await RunAsync(AzureApplicationAction.Deploy, FromAzure(Release()), FromAzure(Release()), replace: true);
        Assert.Single(azure.Access);
    }

    [Fact]
    public async Task An_application_that_already_runs_also_waits_until_its_new_pull_access_works()
    {
        var current = Release();
        await RunAsync(AzureApplicationAction.Deploy, current, null);
        azure.Registry = "LegacyRegistryPermissions";
        azure.PullsRefused = 3;
        await RunAsync(AzureApplicationAction.Deploy, FromAzure(Release()), current);
        Assert.Equal(0, azure.PullsRefused);
        Assert.True(azure.Healthy("orders-web"));
    }

    [Fact]
    public async Task A_registry_without_access_is_only_named_for_an_image_that_comes_from_it()
    {
        azure.Registry = "LegacyRegistryPermissions";
        azure.MayGiveAccess = false;
        var release = Release();
        release = release with { Services = [release.Services[0], FromAzure(release).Services[1]] };
        // Azure refuses the first service, which comes from another registry.
        azure.PullsRefused = 1;
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, release, null));
        Assert.DoesNotContain("shop", error.Message);
        Assert.Contains("UNAUTHORIZED", error.Message);
    }

    [Fact]
    public async Task A_registry_that_somebody_else_manages_is_left_alone()
    {
        await RunAsync(AzureApplicationAction.Deploy, FromAzure(Release()), null);
        Assert.Empty(azure.Access);
    }

    [Fact]
    public async Task A_login_that_may_not_give_pull_access_is_only_a_problem_when_the_image_is_refused()
    {
        azure.Registry = "LegacyRegistryPermissions";
        azure.MayGiveAccess = false;
        await RunAsync(AzureApplicationAction.Deploy, FromAzure(Release()), null);
        azure.PullsRefused = 1;
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, FromAzure(Release()), null, replace: true));
        Assert.StartsWith("This environment has no pull access to shop, and Packboat’s Azure login may not give it.", error.Message);
        // The page points at the service that could not start.
        Assert.Equal([AzureServiceState.Failed, AzureServiceState.Waiting], reports[^1].Services.Select(service => service.State));
    }

    [Fact]
    public async Task Secrets_that_only_older_versions_used_disappear()
    {
        AzureRelease? current = null;
        for (var version = 1; version <= 5; version++)
        {
            var next = Release(secret: version.ToString(System.Globalization.CultureInfo.InvariantCulture));
            await RunAsync(AzureApplicationAction.Deploy, next, current);
            current = next;
        }
        Assert.Equal(["https://vault.example/secrets/key/4", "https://vault.example/secrets/key/5"],
            azure.Apps["orders-web"]["properties"]!["configuration"]!["secrets"]!.AsArray().Select(secret => (string)secret!["keyVaultUrl"]!).Order());
    }

    [Fact]
    public async Task Replacing_somebody_elses_change_also_works_in_a_rollback()
    {
        var (first, second) = (Release(), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await RunAsync(AzureApplicationAction.Deploy, second, first);
        var configuration = azure.Apps["orders-web"]["properties"]!["configuration"]!;
        configuration["activeRevisionsMode"] = "Single";
        configuration["secrets"]!.AsArray().Add(new JsonObject { ["name"] = "typed-in-azure" });
        azure.EditInPortal("orders-web");
        await RunAsync(AzureApplicationAction.Rollback, first, second, replace: true);
        await RunAsync(AzureApplicationAction.Deploy, Release(), first);
    }

    [Fact]
    public async Task An_old_version_that_can_not_be_stopped_does_not_fail_a_finished_switch()
    {
        var (first, second) = (Release(), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        azure.Before = change => { if (change.StartsWith("stop", StringComparison.Ordinal)) throw new CloudOperationException("Azure refused."); };
        Assert.NotNull((await RunAsync(AzureApplicationAction.Deploy, second, first)).Address);
        azure.Before = null;
        var third = Release();
        await RunAsync(AzureApplicationAction.Deploy, third, second);
        Assert.Equal([third.Revision(third.Services[1])], azure.Active("orders-web"));
    }

    [Fact]
    public async Task A_service_that_left_and_could_not_be_stopped_stops_with_the_next_deployment()
    {
        var first = Release();
        var second = Release();
        second = second with { Services = [second.Services[1]] };
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        azure.Before = change => { if (change.StartsWith("stop", StringComparison.Ordinal)) throw new CloudOperationException("Azure refused."); };
        await RunAsync(AzureApplicationAction.Deploy, second, first);
        Assert.NotEmpty(azure.Active("orders-api"));
        azure.Before = null;
        await RunAsync(AzureApplicationAction.Deploy, second with { Id = Guid.NewGuid() }, second);
        Assert.Empty(azure.Active("orders-api"));
    }

    [Fact]
    public async Task Every_version_of_a_service_uses_the_same_files_and_an_update_starts_with_a_snapshot()
    {
        AzureRelease Keeping(string image = "ok")
        {
            var release = Release(image);
            return release with { Services = [release.Services[0], release.Services[1] with { Folder = new("/app/App_Data", "orders-web") }] };
        }
        var (first, second) = (Keeping(), Keeping());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        Assert.Equal("storage-key", azure.Connected["orders-web"]);
        Assert.Empty(azure.Shares["orders-web"]);
        var template = azure.Apps["orders-web"]["properties"]!["template"]!;
        Assert.Equal("/app/App_Data", (string?)template["containers"]![0]!["volumeMounts"]![0]!["mountPath"]);
        Assert.Null(azure.Apps["orders-api"]["properties"]!["template"]!["volumes"]);

        azure.Log.Clear();
        await RunAsync(AzureApplicationAction.Deploy, second, first);
        var web = second.Services[1];
        Assert.True(azure.Log.IndexOf("snapshot orders-web") < azure.Log.IndexOf($"start {second.Revision(web)}"));
        await RunAsync(AzureApplicationAction.Rollback, first, second);
        Assert.Equal(2, azure.Shares["orders-web"].Count);

        // The files stay when the application goes. A new deployment finds them, and may change them too.
        var current = Keeping();
        await RunAsync(AzureApplicationAction.Remove, null, first);
        await RunAsync(AzureApplicationAction.Deploy, current, null);
        Assert.Equal(3, azure.Shares["orders-web"].Count);

        // Azure stops making snapshots at 200, so the oldest ones go.
        for (var update = 0; update < 20; update++)
        {
            var next = Keeping();
            await RunAsync(AzureApplicationAction.Deploy, next, current);
            current = next;
        }
        Assert.Equal(20, azure.Shares["orders-web"].Count);
        Assert.DoesNotContain(azure.Log, change => change.Contains("orders-api") && change.StartsWith("snapshot", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_rollout_that_takes_too_long_stops_and_changes_nothing()
    {
        var first = Release();
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        pace = pace with { Patience = TimeSpan.FromHours(1), Limit = TimeSpan.FromMilliseconds(300) };
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, Release("silent"), first));
        Assert.Equal("Azure took too long. The previous version keeps serving.", error.Message);
        Assert.Equal([first.Revision(first.Services[1])], azure.Active("orders-web"));
        // No service failed, but its output still says how it ended.
        Assert.All(output.Take(), row => Assert.Equal(error.Message, row.Lines.Last(line => line.Source == OutputSource.Packboat).Text));
    }

    [Fact]
    public async Task A_service_that_no_longer_listens_loses_its_address()
    {
        var first = Release();
        var second = Release() with { Services = [first.Services[0] with { Port = null, Http = false, Readiness = null }, first.Services[1]] };
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await RunAsync(AzureApplicationAction.Deploy, second, first);
        Assert.Null(azure.Apps["orders-api"]["properties"]!["configuration"]!["ingress"]);
        await RunAsync(AzureApplicationAction.Rollback, first, second);
        Assert.Equal(first.Revision(first.Services[0]), azure.Serving("orders-api"));
    }

    [Fact]
    public async Task An_app_that_was_updated_after_the_backup_that_Packboat_was_restored_from_needs_a_review()
    {
        var (backedUp, later, next) = (Release(), Release("later"), Release("next"));
        await RunAsync(AzureApplicationAction.Deploy, backedUp, null);
        await RunAsync(AzureApplicationAction.Deploy, later, backedUp);

        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, next, backedUp));
        Assert.Contains("let Packboat replace those changes", error.Message, StringComparison.Ordinal);
        AssertServes(later);
        await RunAsync(AzureApplicationAction.Deploy, next, backedUp, replace: true);
        AssertServes(next);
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

    [Theory]
    [InlineData("ingress/targetPort", "9090")]
    [InlineData("ingress/allowInsecure", "true")]
    [InlineData("ingress/external", "false")]
    [InlineData("activeRevisionsMode", "\"Single\"")]
    [InlineData("secrets", """[{ "name": "typed-in-azure" }]""")]
    [InlineData("secret address", "")]
    [InlineData("registries", """[{ "server": "registry.example.org" }]""")]
    [InlineData("older revision", "")]
    public async Task A_changed_setting_of_an_app_needs_a_new_review(string setting, string value)
    {
        var (first, second) = (Release(), Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        await RunAsync(AzureApplicationAction.Deploy, second, first);
        var configuration = azure.Apps["orders-web"]["properties"]!["configuration"]!;
        // Packboat doesn't manage custom domains, so one is not a reason to stop.
        configuration["ingress"]!["customDomains"] = new JsonArray(new JsonObject { ["name"] = "shop.example.org" });
        var third = Release();
        await RunAsync(AzureApplicationAction.Deploy, third, second);
        Assert.NotNull(configuration["ingress"]!["customDomains"]);

        if (setting == "older revision") configuration["ingress"]!["traffic"]![0]!["revisionName"] = first.Revision(first.Services[1]);
        else if (setting == "secret address") configuration["secrets"]![0]!["keyVaultUrl"] = "https://vault.example/secrets/key/9";
        else if (setting.Split('/') is [_, var field]) configuration["ingress"]![field] = JsonNode.Parse(value);
        else configuration[setting] = JsonNode.Parse(value);
        azure.Log.Clear();
        await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, Release(), third));
        Assert.Equal(["web"], reports[^1].Changed!);
        Assert.Empty(azure.Log);
        await RunAsync(AzureApplicationAction.Deploy, Release(), third, replace: true);
        Assert.Equal("https://vault.example/secrets/key/1", (string?)configuration["secrets"]![0]!["keyVaultUrl"]);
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

    [Fact]
    public async Task Databases_are_ready_before_the_first_service_starts_and_later_versions_reuse_them()
    {
        var first = WithDatabase(Release());
        await RunAsync(AzureApplicationAction.Deploy, first, null);
        Assert.Equal("databases", azure.Log[0]);
        // Nothing else moves for about a minute, so the page has to say why.
        Assert.Equal([("api", null), ("web", "Preparing its database.")], reports[0].Services.Select(service => (service.Service, service.Detail)));
        Assert.All(reports[0].Services, service => Assert.Equal(AzureServiceState.Waiting, service.State));
        Assert.DoesNotContain(reports[1].Services, service => service.Detail is not null);
        Assert.Empty(azure.Jobs);
        var container = azure.Job!["properties"]!["template"]!["containers"]![0]!;
        var variables = container["env"]!.AsArray().ToDictionary(row => (string)row!["name"]!, row => row!);
        Assert.Equal("orders_web", (string?)variables["DATABASES"]["value"]);
        var secret = Assert.Single(azure.Job["properties"]!["configuration"]!["secrets"]!.AsArray())!;
        Assert.Equal((string?)secret["name"], (string?)variables["PASSWORD_orders_web"]["secretRef"]);
        // The administrator reads no secrets, and no application gets the administrator.
        Assert.Equal("/identity", (string?)secret["identity"]);
        Assert.DoesNotContain("/setup-identity", azure.Apps["orders-web"].ToJsonString());

        azure.Log.Clear();
        await RunAsync(AzureApplicationAction.Deploy, first with { Id = Guid.NewGuid() }, first);
        Assert.DoesNotContain("databases", azure.Log);
    }

    [Fact]
    public async Task A_database_server_accepts_passwords_after_one_change_and_nobody_learns_the_administrators()
    {
        var (looks, bodies) = (0, new List<string>());
        AzureManagement Server(string outcome) => new(new(new RoutingHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/operation") return Json(new() { ["status"] = outcome, ["error"] = new JsonObject { ["message"] = "Not now." } });
            Assert.EndsWith("/flexibleServers/staging", request.RequestUri.AbsolutePath);
            if (request.Method == HttpMethod.Get)
                return Json(new() { ["properties"] = new JsonObject { ["state"] = looks++ == 1 ? "Updating" : "Ready",
                    ["authConfig"] = new JsonObject { ["passwordAuth"] = bodies.Count > 0 && outcome == "Succeeded" ? "Enabled" : "Disabled" } } });
            bodies.Add(request.Content!.ReadAsStringAsync().Result);
            return new(System.Net.HttpStatusCode.Accepted) { Headers = { { "Azure-AsyncOperation", "https://management.azure.com/operation" } } };
        })), new SimulatedCredential(), TimeSpan.Zero);
        await new AzureDatabases(Server("Succeeded"), Scope, Place).AllowPasswordsAsync(Stop);
        await new AzureDatabases(Server("Succeeded"), Scope, Place).AllowPasswordsAsync(Stop);
        var properties = JsonNode.Parse(Assert.Single(bodies))!["properties"]!;
        Assert.Equal("Enabled", (string?)properties["authConfig"]!["activeDirectoryAuth"]);
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => new AzureDatabases(Server("Failed"), Scope, Place).AllowPasswordsAsync(Stop));
        Assert.Equal("PostgreSQL server: Not now.", error.Message);
        Assert.NotEqual((string?)properties["administratorLoginPassword"], (string?)JsonNode.Parse(bodies[1])!["properties"]!["administratorLoginPassword"]);

        static HttpResponseMessage Json(JsonObject body) => new(System.Net.HttpStatusCode.OK) { Content = System.Net.Http.Json.JsonContent.Create(body) };
    }

    [Fact]
    public async Task Nothing_starts_when_the_database_could_not_be_prepared()
    {
        azure.JobResult = "Failed";
        var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, WithDatabase(Release()), null));
        Assert.Contains("The database could not be prepared.", error.Message);
        // Only the first says it: the second comes before going back, which can take minutes, and the third after it.
        Assert.Equal([true, false, false], reports.Select(report => report.Services.Any(service => service.Detail is not null)));
        Assert.Equal(["databases"], azure.Log);
        Assert.Empty(azure.Jobs);
    }

    [Fact]
    public async Task The_output_of_a_service_says_what_Packboat_Azure_and_its_program_did()
    {
        var release = Release("broken");
        var (web, soon) = (release.Revision(release.Services[1]), DateTime.UtcNow.AddMinutes(1));
        streams.Lines["orders-web"] = [
            Event("Connecting to the events collector...", reason: "StartingGettingEvents"), Event("Of another version", "orders-web--other"),
            // About a copy, Azure cuts off the revision.
            Event("Container 'app' was terminated with exit code '134'", web[..^3], "Warning", "ContainerTerminated", soon.AddSeconds(2.5).ToString("O"), web + "-5b8f5"),
            Event("Started container 'app'", web[..^3], reason: "ContainerStarted", copy: "orders-web--other-5b8f5"),
            Event("Target resource doesn't exist", type: "Warning", reason: "ScaledObjectCheckFailed"), Event("Setting a traffic weight of '100%' for revision 'x'"),
            Event("Revision 'x' updated. No new revision was provisioned."),
            // It says this for every try, and also gives what happened when this version ran before.
            .. new[] { -9999, 4, 5, 6 }.Select(seconds => Probe("StartUp", 1, seconds)), Probe("Readiness", 1, 7), Probe("Readiness", 503, 8), Probe("Readiness", 503, 9),
            // Azure says the same again in its own words, which Packboat leaves out.
            .. new[] { "Container app failed readiness probe", "Readiness Probe reached failure threshold 6, changing status to Failure." }.Select(text => Event(text, web[..^3], "Warning", "ProbeFailed", soon.AddSeconds(9.2).ToString("O"), web + "-5b8f5")),
            Probe("Liveness", 1, 9.5), Probe("Liveness", 1, 9.6),
            Event("Container 'app' was terminated with exit code '' and reason 'ProbeFailure'", web[..^3], "Warning", "ContainerTerminated", soon.AddSeconds(10).ToString("O"), web + "-5b8f5"),
            // Go writes a time in its own way.
            Event("Pulling image 'broken'", web, at: soon.ToString("yyyy-MM-dd HH:mm:ss") + " +0000 UTC"), "no JSON", Event("Back-off restarting", web, "Warning", at: soon.AddSeconds(3).ToString("O"))];
        streams.Lines[web + "-0"] = [Print("Connecting to the container 'app'...", 0), Print("F \u001b[31mNo value for QUEUE\u001b[0m", 1.123456789), Print("stderr F    at Main()", 2), Print("F ", 2), Print("F", 2), "{\"Other\":\"field\"}"];
        // The output comes in beside the rollout, so wait for it before the check that ends the rollout.
        azure.Look = _ => SpinWait.SpinUntil(() => streams.Read.Count(read => read.Address.AbsolutePath.Contains("orders-web")) > 6, TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, release, null));

        var said = output.Take();
        Assert.Equal("web failed. Nothing is live yet.", said.Single(row => row.Service == "api").Lines.Last(line => line.Source == OutputSource.Packboat).Text);
        var lines = said.Single(row => row.Service == "web").Lines.ToList();
        // Nobody documents these lines, so one that Packboat doesn't know stays as it is. It has no time, and still counts once.
        Assert.Equal(1, lines.RemoveAll(line => line is { Source: OutputSource.Azure, Text: "no JSON" }));
        Assert.Equal(1, lines.RemoveAll(line => line is { Source: OutputSource.Program, Text: "{\"Other\":\"field\"}" }));
        Assert.Equal([
            (OutputSource.Packboat, "Getting its settings ready.", false), (OutputSource.Packboat, "Azure is getting its image.", false), (OutputSource.Packboat, "Waits until it is healthy.", false), (OutputSource.Packboat, "Exit code 134.", true),
            (OutputSource.Packboat, "Nothing is live yet.", false),
            (OutputSource.Azure, "Pulling image 'broken'", false), (OutputSource.Program, "No value for QUEUE", false), (OutputSource.Program, "   at Main()", false),
            (OutputSource.Azure, "Container 'app' was terminated with exit code '134'", true),
            (OutputSource.Azure, "Back-off restarting", true), (OutputSource.Azure, "It didn’t answer on port 8080.", false), (OutputSource.Azure, "Its check on /health didn’t succeed.", false),
            (OutputSource.Azure, "Its check on /health didn’t succeed (HTTP 503).", false), (OutputSource.Azure, "It didn’t answer on port 8080, although it did before.", false),
            (OutputSource.Azure, "Azure stopped it, because it didn’t answer in time.", true)], lines.Select(line => (line.Source, line.Text, line.Problem)));
        Assert.All(streams.Read, read => Assert.Equal("stream-token", read.Token));
        // The rollout asks Azure too, so reading along asks for the address and the token of an app only once.
        Assert.Equal(["orders-api", "orders-web"], streams.Asked.Where(asked => asked.StartsWith("orders-", StringComparison.Ordinal)).Order());
        Assert.Equal(2, streams.Asked.Count(asked => asked == "getAuthToken"));
        Assert.Contains(streams.Read, read => read.Address.AbsolutePath == $"/subscriptions/{Scope.SubscriptionId}/resourceGroups/packboat-test/containerApps/orders-web/revisions/{web}/replicas/{web}-0/containers/app/logstream");

        string Probe(string kind, int code, double seconds) =>
            Event($"Probe of {kind} failed with status code: {code}", web[..^3], "Warning", "ProbeFailed", soon.AddSeconds(seconds).ToString("O"), web + "-5b8f5");
        string Print(string text, double seconds) => new JsonObject { ["TimeStamp"] = soon.AddSeconds(seconds).ToString("yyyy-MM-ddTHH:mm:ss.fffffff") + "00+00:00", ["Log"] = text }.ToJsonString();
        string Event(string text, string revision = "", string type = "Normal", string? reason = null, string? at = null, string? copy = null) => new JsonObject
            { ["TimeStamp"] = at ?? soon.ToString("O"), ["Type"] = type, ["RevisionName"] = revision, ["Msg"] = text, ["Reason"] = reason, ["ReplicaName"] = copy }.ToJsonString();
    }

    [Fact]
    public async Task The_token_for_the_output_goes_nowhere_else_and_a_deployment_works_without_output()
    {
        streams.Server = "https://westeurope.azurecontainerapps.dev.example";
        // Somebody asks for the address again only after refusing the first one.
        azure.Look = _ => SpinWait.SpinUntil(() => streams.Asked.Count(asked => asked == "orders-api") > 1 && streams.Asked.Count(asked => asked == "orders-web") > 1, TimeSpan.FromSeconds(10));
        var result = await RunAsync(AzureApplicationAction.Deploy, Release(), null);
        Assert.All(result.Services, service => Assert.Equal(AzureServiceState.Serving, service.State));
        Assert.All(["orders-api", "orders-web"], app => Assert.True(streams.Asked.Count(asked => asked == app) > 1));
        Assert.Empty(streams.Read);
        Assert.Equal(["Getting its settings ready.", "Azure is getting its image.", "Waits until it is healthy.", "Healthy. Waits for the others.", "Live."],
            output.Take().Single(row => row.Service == "api").Lines.Where(line => !line.Text.StartsWith("Packboat can’t read", StringComparison.Ordinal)).Select(line => line.Text));
    }

    [Theory]
    [InlineData("getAuthToken", 403, " (HTTP 403)")]
    [InlineData("eventstream", 503, " (HTTP 503)")]
    [InlineData("replicas", 503, "")]
    [InlineData("logstream", 503, " (HTTP 503)")]
    [InlineData("logstream", 404, " (HTTP 404)")]
    public async Task Somebody_reads_once_that_output_is_missing(string part, int status, string answer)
    {
        streams.Fails[part] = (System.Net.HttpStatusCode)status;
        var release = Release();
        foreach (var service in release.Services) streams.Lines[service.App] = streams.Lines[release.Revision(service) + "-0"] = ["{}"];
        var missing = $"Packboat can’t read all output of this service{answer}. The deployment itself continues.";
        Dictionary<string, OutputLine[]> seen = [];
        azure.Look = _ => SpinWait.SpinUntil(() => See().Count(row => row.Value.Any(line => line.Text == missing)) == 2, TimeSpan.FromSeconds(10));
        var result = await RunAsync(AzureApplicationAction.Deploy, release, null);
        Assert.All(result.Services, service => Assert.Equal(AzureServiceState.Serving, service.State));
        Assert.Equal(2, See().Count);
        Assert.All(seen.Values, lines => Assert.Single(lines, line => line.Text == missing));

        // It only gives what changed, so keep what it gave before.
        Dictionary<string, OutputLine[]> See()
        {
            foreach (var (service, lines) in output.Take()) seen[service] = lines;
            return seen;
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task No_output_is_missing_before_a_program_starts_or_when_a_new_connection_works(bool started, bool breaks)
    {
        (streams.Started, streams.Breaks) = (started, breaks);
        var release = Release();
        foreach (var service in release.Services)
        {
            streams.Lines[service.App] = ["{}"];
            if (started) streams.Lines[release.Revision(service) + "-0"] = ["{}"];
        }
        // Long enough to say so when somebody can't read the output at all.
        azure.Look = _ => SpinWait.SpinUntil(() => streams.Read.Count(read => read.Address.AbsolutePath.EndsWith("logstream", StringComparison.Ordinal)) > 40, TimeSpan.FromSeconds(10));
        await RunAsync(AzureApplicationAction.Deploy, release, null);
        Assert.True(streams.Read.Count(read => read.Address.AbsolutePath.EndsWith("logstream", StringComparison.Ordinal)) > 40);
        Assert.DoesNotContain(output.Take().SelectMany(row => row.Lines), line => line.Text.StartsWith("Packboat can’t read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_token_that_no_longer_works_is_replaced()
    {
        streams.Expires = 3;
        streams.Lines["orders-web"] = ["{\"Msg\":\"Pulling image\"}"];
        azure.Look = _ => SpinWait.SpinUntil(() => streams.Asked.Count(asked => asked == "getAuthToken") > 4, TimeSpan.FromSeconds(10));
        await RunAsync(AzureApplicationAction.Deploy, Release(), null);
        Assert.True(streams.Read.Where(read => read.Address.AbsolutePath.Contains("orders-web")).Select(read => read.Token).Distinct().Count() > 1);
        Assert.Contains(output.Take().Single(row => row.Service == "web").Lines, line => line.Text == "Pulling image");
    }

    private static AzureRelease WithDatabase(AzureRelease release) => release with
    {
        Services = [release.Services[0], release.Services[1] with
        {
            Database = new("orders_web", "DB_PASSWORD", null, "https://vault.example/secrets/password/1", "https://vault.example/secrets/connection/1"),
            Secrets = [.. release.Services[1].Secrets, new("DB_PASSWORD", "https://vault.example/secrets/password/1")]
        }]
    };

    private AzureRelease Release(string image = "ok", string secret = "1") => new(Guid.NewGuid(), new(definition, 1), "Orders", null,
        [AzureApplicationTests.Service("api"), AzureApplicationTests.Service("web", image, true, new AzureSecret("KEY", "https://vault.example/secrets/key/" + secret))]);

    private async Task<AzureApplicationProgress> RunAsync(AzureApplicationAction action, AzureRelease? release, AzureRelease? current,
        CancellationToken? ct = null, bool replace = false)
    {
        await using var reader = new AzureOutput(new(streams, disposeHandler: false), new(new(new(streams, disposeHandler: false), new SimulatedCredential(), TimeSpan.Zero), Scope), output, pace);
        return await new AzureApplicationRollout(new(Management, Scope), new(Management, Scope, Place), new(Management, Scope, Place),
            new(Management, Scope, Place, pace.Clock), Scope, Place,
            new(definition, environment, "Orders", action, release, current, replace, failed),
            progress => { reports.Add(progress); return Task.CompletedTask; },
            reader, pace).RunAsync(ct ?? Stop);
    }
}
