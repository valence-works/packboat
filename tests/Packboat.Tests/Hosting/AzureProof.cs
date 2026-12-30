using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Hosting;

/// <summary>
/// Runs against a real subscription. It costs money, so it runs only on request. PACKBOAT_AZURE_PROOF names a JSON file: see docs/testing.md.
/// </summary>
public abstract class AzureProof : IDisposable
{
    private readonly HttpClient http = new();
    private readonly IConfiguration configuration;

    protected AzureProof()
    {
        var file = Environment.GetEnvironmentVariable("PACKBOAT_AZURE_PROOF");
        if (string.IsNullOrEmpty(file)) Assert.Skip("Set PACKBOAT_AZURE_PROOF to run this test.");
        configuration = new ConfigurationBuilder().AddJsonFile(file!).Build();
        var id = Guid.Parse(configuration.GetSection("Cloud:Connections").GetChildren().Single().Key);
        Connection = new CloudConnections(configuration, [new AzureCloudConnectionDefinition(configuration)], new(configuration))
            .FromServer(Guid.Parse(configuration[$"Cloud:Connections:{id}:OrganizationId"]!)).Single();
        Input = new(configuration["Environment:Name"]!, Guid.Parse(configuration["Environment:Id"]!), configuration.GetValue<bool>("Environment:Postgres"));
        Email = configuration["Environment:Email"] ?? "nobody@example.com";
        Authentication = new(new HostEnvironment(Environments.Development));
        Provider = new(http, Authentication, new(configuration), NullLogger<AzureCloudProvider>.Instance);
    }

    protected HttpClient Http => http;
    protected CloudConnection Connection { get; }
    protected EnvironmentProvisionInput Input { get; }
    protected string Email { get; }
    protected AzureCloudAuthentication Authentication { get; }
    private protected AzureCloudProvider Provider { get; }
    protected static CancellationToken Stop => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        http.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>Creates an environment, stops the worker halfway and lets it continue. It leaves the environment in place.</summary>
public sealed class AzureEnvironmentProof(ITestOutputHelper output) : AzureProof
{
    [Fact(Explicit = true)]
    public async Task A_real_subscription_gets_one_environment_after_an_interruption()
    {
        var state = new AzureEnvironmentState(Http, TimeSpan.FromSeconds(10));
        var target = Connection.Scope.EnvironmentTarget(Input.Name, Input.EnvironmentId).Id;
        var (plan, summary) = await Provider.PreviewEnvironmentAsync(Connection, Input, Stop);
        output.WriteLine(string.Join("\n", summary.NewResources!));
        var operation = Guid.NewGuid();
        if (summary.NewResources!.Any(row => row.Kind == "Container Apps environment"))
        {
            using var worker = CancellationTokenSource.CreateLinkedTokenSource(Stop);
            var run = Provider.ProvisionEnvironmentAsync(Connection, Input, operation, plan, worker.Token);
            while (!run.IsCompleted && !await state.ExistsAsync(target, Authentication.Credential(Connection), Stop)) await Task.Delay(1000, Stop);
            await worker.CancelAsync();
            output.WriteLine("Stopped: " + (await Assert.ThrowsAnyAsync<Exception>(() => run)).Message);
        }
        output.WriteLine((await Provider.ProvisionEnvironmentAsync(Connection, Input, operation, plan, Stop)).ToString());
        var (_, again) = await Provider.PreviewEnvironmentAsync(Connection, Input, Stop);
        Assert.Equal(["Same"], again.Changes.Keys);
    }
}

/// <summary>Stops the PostgreSQL server of the environment and starts it again. It writes down what Azure says meanwhile.</summary>
public sealed class AzureDatabaseServerProof(ITestOutputHelper output) : AzureProof
{
    [Fact(Explicit = true)]
    public async Task A_real_database_server_that_stops_is_noticed()
    {
        var (scope, name) = ((AzureCloudScope)Connection.Scope, AzureEnvironmentNames.For(Input.Name, Input.EnvironmentId).Databases);
        var azure = new AzureManagement(Http, Authentication.Credential(Connection), TimeSpan.FromSeconds(5));
        var databases = new AzureDatabases(azure, scope, new("", "", "", "", "", "", Guid.Empty, Databases: new(name + ".postgres.database.azure.com", "", Guid.Empty, "")));
        var server = $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/providers/Microsoft.DBforPostgreSQL/flexibleServers/{name}";
        var started = TimeProvider.System.GetTimestamp();
        var sent = false;
        Assert.Null(await databases.ProblemAsync(Stop));
        try
        {
            await ChangeAsync("stop", Stop);
            await UntilAsync(problem => problem == "Somebody stopped it in Azure.");
        }
        finally
        {
            // Also when somebody stops this test. Azure only starts a server once it has stopped completely, and may not answer meanwhile.
            // Right after a stop it can still say "Ready", so only a server that keeps saying it really runs.
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            for (var ready = 0; sent && ready < 24; await Task.Delay(5000, limit.Token))
            {
                try
                {
                    var state = await StateAsync(limit.Token);
                    ready = state == "Ready" ? ready + 1 : 0;
                    if (state == "Stopped") await ChangeAsync("start", limit.Token);
                }
                catch (Exception error) when (!limit.IsCancellationRequested) { output.WriteLine(error.Message); }
            }
        }
        await UntilAsync(problem => problem is null);

        async Task<string?> StateAsync(CancellationToken ct) => (string?)(await azure.ReadAsync(server, "2025-08-01", ct))?["properties"]?["state"];

        async Task ChangeAsync(string action, CancellationToken ct)
        {
            sent |= action == "stop";
            using var response = await azure.SendAsync(HttpMethod.Post, AzureManagement.Url($"{server}/{action}", "2025-08-01"), null, ct);
            await AzureManagement.RequireAsync(response, $"{action} the database server", ct);
            output.WriteLine($"{TimeProvider.System.GetElapsedTime(started).TotalSeconds,5:0}s {action}");
            var change = azure.FinishAsync(response, action, ct);
            for (var last = ""; !change.IsCompleted; await Task.Delay(3000, ct))
                if ((await databases.ProblemAsync(ct) ?? "It runs.") is var now && now != last) output.WriteLine($"{TimeProvider.System.GetElapsedTime(started).TotalSeconds,5:0}s {last = now}");
            Assert.Null(await change);
        }

        async Task UntilAsync(Func<string?, bool> expected)
        {
            for (var attempt = 0; !expected(await databases.ProblemAsync(Stop)); attempt++)
            {
                Assert.True(attempt < 60, "Azure kept saying something else.");
                await Task.Delay(5000, Stop);
            }
        }
    }
}

/// <summary>Makes more snapshots of a share than Packboat keeps. The share stays in the environment, and the next run uses it again.</summary>
public sealed class AzureSnapshotProof : AzureProof
{
    [Fact(Explicit = true)]
    public async Task A_real_share_keeps_the_newest_twenty_snapshots()
    {
        const string share = "proof-snapshots";
        var scope = (AzureCloudScope)Connection.Scope;
        var place = new AzureEnvironment(scope.EnvironmentTarget(Input.Name, Input.EnvironmentId).Id, "", "", "", "", "", Guid.Empty,
            AzureEnvironmentNames.For(Input.Name, Input.EnvironmentId).Files);
        var shares = $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/providers/Microsoft.Storage/storageAccounts/{place.StorageAccount}/fileServices/default/shares";
        var azure = new AzureManagement(Http, Authentication.Credential(Connection), TimeSpan.FromSeconds(3));
        var folders = new AzureFolders(azure, scope, place);
        async Task<string[]> TimesAsync() => [.. (await azure.PagesAsync(shares, "2023-05-01", Stop, "&$expand=snapshots")).Where(row => (string?)row["name"] == share).Select(row => (string?)row["properties"]?["snapshotTime"]).OfType<string>().Order(StringComparer.Ordinal)];
        await folders.PrepareAsync(share, Stop);
        while ((await TimesAsync()).Length < 20) await folders.SnapshotAsync(share, Stop);
        var before = await TimesAsync();
        await folders.SnapshotAsync(share, Stop);
        var after = await TimesAsync();
        Assert.Equal(20, after.Length);
        Assert.Equal(before[1..], after[..^1]);
        Assert.NotNull(await azure.ReadAsync($"{shares}/{share}", "2023-05-01", Stop));
    }
}

/// <summary>
/// Deploys three connected services to the environment that <see cref="AzureEnvironmentProof"/> made: a public site, an internal
/// HTTP service and a Redis cache. It updates, fails, rolls back and removes them. The test's secret and its file share stay in the environment.
/// </summary>
public sealed class AzureApplicationProof(ITestOutputHelper output) : AzureProof
{
    private readonly Guid definition = Guid.NewGuid();
    private AzureEnvironment environment = null!;
    private string? kept, password;

    [Fact(Explicit = true)]
    public async Task A_real_environment_runs_updates_and_rolls_back_connected_services()
    {
        var (plan, summary) = await Provider.PreviewEnvironmentAsync(Connection, Input, Stop);
        // Only a PostgreSQL server may still be missing. Adding it must leave the rest alone.
        output.WriteLine("New: " + string.Join(", ", summary.NewResources!.Select(row => row.Kind)));
        Assert.True(summary.NewResources!.Count == 0 || Input.Postgres && summary.NewResources.All(row => row.Kind != "Container Apps environment"));
        environment = await Provider.ProvisionEnvironmentAsync(Connection, Input, Guid.NewGuid(), plan, Stop);
        var (first, second) = (await ReleaseAsync("first"), await ReleaseAsync("second"));
        using var visiting = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        Task<(int Visits, List<string> Failures)>? visitors = null;
        try
        {
            // A first version that fails opens nothing and is no reason to refuse the next one.
            var failed = await Assert.ThrowsAsync<CloudOperationException>(async () => await RunAsync(AzureApplicationAction.Deploy, Broken(await ReleaseAsync("failed")), null));
            output.WriteLine(failed.Message);
            Assert.StartsWith("web did not become healthy.", failed.Message);
            var address = (await RunAsync(AzureApplicationAction.Deploy, first, null)).Address!;
            await ExpectAsync(address, "first");
            // The site reaches the internal service over HTTP and the cache over TCP.
            using var echo = await Http.PostAsync(address + "echo", JsonContent.Create(new { hello = "packboat" }), Stop);
            Assert.Contains("hello", await echo.Content.ReadAsStringAsync(Stop));
            using var write = await Http.PostAsync(address + "cache/packboat", new StringContent("cached"), Stop);
            write.EnsureSuccessStatusCode();
            Assert.Equal("cached", await Http.GetStringAsync(address + "cache/packboat", Stop));

            // The check of a running application sees every copy and the public address.
            var seen = await Provider.ObserveAsync(Connection, environment, first, Stop);
            Assert.All(seen.Zip(first.Services), row => Assert.Equal((row.Second.Name, row.Second.Copies, null, null), (row.First.Service, row.First.Ready, row.First.Reason, row.First.Site)));
            if (environment.Databases is not null) Assert.Equal((ServiceObservation.DatabaseServer, 1), (seen[^1].Service, seen[^1].Ready));
            await CountRequestsAsync(address, first);

            // The site runs as a user without rights, and its files must outlive every version.
            using var stored = await Http.PostAsync(address + "store", new StringContent("kept"), Stop);
            stored.EnsureSuccessStatusCode();
            kept = "store/" + (string?)(await stored.Content.ReadFromJsonAsync<JsonObject>(Stop))?["hash"];

            // Visitors must not notice an update or a failure.
            visitors = VisitAsync(address, visiting.Token);
            await RunAsync(AzureApplicationAction.Deploy, second, first);
            await ExpectAsync(address, "second");
            var broken = Broken(await ReleaseAsync("broken"));
            var error = await Assert.ThrowsAsync<CloudOperationException>(() => RunAsync(AzureApplicationAction.Deploy, broken, second));
            output.WriteLine(error.Message);
            Assert.StartsWith("web did not become healthy. It did not answer on /status/500 in time.", error.Message);
            await ExpectAsync(address, "second");
            await RunAsync(AzureApplicationAction.Rollback, first, second);
            await ExpectAsync(address, "first");
            Assert.Equal("kept", await Http.GetStringAsync(address + kept, Stop));
            await visiting.CancelAsync();
            Assert.Empty((await visitors).Failures);

            var (_, again) = await Provider.PreviewEnvironmentAsync(Connection, Input, Stop);
            Assert.Equal(["Same"], again.Changes.Keys);
        }
        finally
        {
            await visiting.CancelAsync();
            if (visitors is not null) await visitors;
            await RunAsync(AzureApplicationAction.Remove, null, first);
        }
        // The files are still there for a new deployment.
        try
        {
            var address = (await RunAsync(AzureApplicationAction.Deploy, first with { Id = Guid.NewGuid() }, null)).Address!;
            await ExpectAsync(address, "first");
            Assert.Equal("kept", await Http.GetStringAsync(address + kept, Stop));
        }
        finally { await RunAsync(AzureApplicationAction.Remove, null, first); }
        Assert.Empty((await RunAsync(AzureApplicationAction.Remove, null, first)).Services);
    }

    /// <summary>Azure counts what visitors got, and what services asked each other.</summary>
    private async Task CountRequestsAsync(string address, AzureRelease release)
    {
        for (var i = 0; i < 25; i++)
        {
            using var failed = await Http.GetAsync(address + "status/500", Stop);
            using var passed = await Http.PostAsync(address + "echo", JsonContent.Create(new { i }), Stop);
        }
        var started = TimeProvider.System.GetTimestamp();
        while (true)
        {
            var seen = (await Provider.ObserveAsync(Connection, environment, release, Stop)).ToDictionary(row => row.Service, row => row.Requests);
            output.WriteLine($"{TimeProvider.System.GetElapsedTime(started).TotalSeconds,5:0}s requests of web: {seen["web"]}, of api: {seen["api"]}");
            Assert.Null(seen["cache"]);
            if (seen["web"] is { Failed: >= 25, TooMany: true } && seen["api"] is { Total: >= 25, Failed: 0 }) return;
            Assert.True(TimeProvider.System.GetElapsedTime(started) < TimeSpan.FromMinutes(7), "Azure did not count the requests.");
            await Task.Delay(15000, Stop);
        }
    }

    private static AzureRelease Broken(AzureRelease release) =>
        release with { Services = [.. release.Services.Select(service => service.Public ? service with { Readiness = "/status/500" } : service)] };

    private async Task<AzureRelease> ReleaseAsync(string message)
    {
        string App(string service) => AzureApplication.AppName(Input.EnvironmentId, definition, "Proof", service);
        var api = new AzureService("api", App("api"), "docker.io/stefanprodan/podinfo:6.7.1", 9898, true, "/readyz", false, [], [], Copies: 2, Cpu: 0.25m, Memory: 0.5m);
        var cache = new AzureService("cache", App("cache"), "docker.io/library/redis:7-alpine", 6379, false, null, false, [], []);
        string To(AzureService provider, string format) => AzureApplication.Address(new("web", provider.Name, "X", format, provider.Port), provider, environment.Domain);
        var secret = await new AzureApplicationAccess(Http, Authentication).WriteSecretAsync(Connection, environment,
            AzureApplication.SecretName(definition, "web", "PODINFO_UI_MESSAGE"), message, Stop);
        AzureService[] services = [api, cache];
        if (environment.Databases is { } server)
        {
            // Grafana creates its tables when it starts, and its health check asks the database.
            password ??= await new AzureApplicationAccess(Http, Authentication).WriteSecretAsync(Connection, environment,
                AzureApplication.SecretName(definition, "stats", "GF_DATABASE_PASSWORD"), RandomNumberGenerator.GetHexString(48), Stop);
            var database = App("stats").Replace('-', '_');
            services = [.. services, new("stats", App("stats"), "docker.io/grafana/grafana:12.3.0", 3000, true, "/api/health", false,
                [new("GF_DATABASE_TYPE", "postgres"), new("GF_DATABASE_HOST", server.Host), new("GF_DATABASE_NAME", database), new("GF_DATABASE_USER", database), new("GF_DATABASE_SSL_MODE", "require")],
                [new("GF_DATABASE_PASSWORD", password)], Database: new(database, "GF_DATABASE_PASSWORD", null, password, password))];
        }
        return new(Guid.NewGuid(), new(definition, 1), "Proof", null, [.. services,
            new("web", App("web"), "docker.io/stefanprodan/podinfo:6.7.1", 9898, true, "/readyz", true,
                [new("PODINFO_BACKEND_URL", To(api, "http") + "/echo"), new("PODINFO_CACHE_SERVER", To(cache, "tcp")), new("PODINFO_DATA_PATH", "/files")],
                [new("PODINFO_UI_MESSAGE", secret)], new("/files", App("web")))]);
    }

    private async Task<AzureApplicationProgress> RunAsync(AzureApplicationAction action, AzureRelease? release, AzureRelease? current)
    {
        var started = TimeProvider.System.GetTimestamp();
        var last = "";
        try
        {
            return await Provider.RollOutAsync(Connection, environment, new(definition, Input.EnvironmentId, "Proof", action, release, current), progress =>
            {
                var line = string.Join(", ", progress.Services.Select(service => $"{service.Service}: {service.State} {service.Detail}"));
                if (line != last) output.WriteLine($"{TimeProvider.System.GetElapsedTime(started).TotalSeconds,5:0}s {action} {last = line}");
                return Task.CompletedTask;
            }, new(DateTime.UtcNow), Stop);
        }
        finally { output.WriteLine($"{TimeProvider.System.GetElapsedTime(started).TotalSeconds,5:0}s {action} finished"); }
    }

    // Azure needs a few seconds to spread a change of traffic.
    private async Task ExpectAsync(string address, string message)
    {
        string? found = null;
        for (var attempt = 0; attempt < 20 && found != message; attempt++)
        {
            if (attempt > 0) await Task.Delay(3000, Stop);
            using var response = await Http.GetAsync(address, Stop);
            found = response.IsSuccessStatusCode ? (string?)(await response.Content.ReadFromJsonAsync<JsonObject>(Stop))?["message"] : $"HTTP {(int)response.StatusCode}";
        }
        Assert.Equal(message, found);
    }

    private async Task<(int Visits, List<string> Failures)> VisitAsync(string address, CancellationToken ct)
    {
        var (visits, failures) = (0, new List<string>());
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var response = await Http.GetAsync(address, ct);
                visits++;
                if (!response.IsSuccessStatusCode) failures.Add($"HTTP {(int)response.StatusCode} at {DateTime.UtcNow:HH:mm:ss}");
                await Task.Delay(500, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (HttpRequestException error) { failures.Add(error.Message); }
        }
        output.WriteLine($"{visits} visits, failed: {string.Join(", ", failures)}");
        return (visits, failures);
    }
}

/// <summary>
/// Switches on the e-mail for a small site, takes the site away and brings it back. It writes down when Azure's rule notices both, which
/// takes up to an hour. Azure sends the e-mails to Environment:Email. Without it they go to an address that nobody reads.
/// </summary>
public sealed class AzureMailProof(ITestOutputHelper output) : AzureProof
{
    private readonly Guid definition = Guid.NewGuid();
    private AzureEnvironment environment = null!;

    [Fact(Explicit = true)]
    public async Task A_real_rule_notices_that_a_site_is_down_and_back()
    {
        var (plan, _) = await Provider.PreviewEnvironmentAsync(Connection, Input, Stop);
        environment = await Provider.ProvisionEnvironmentAsync(Connection, Input, Guid.NewGuid(), plan, Stop);
        var (name, scope) = (AzureApplication.AppName(Input.EnvironmentId, definition, "Proof", "down"), (AzureCloudScope)Connection.Scope);
        var azure = new AzureManagement(Http, Authentication.Credential(Connection), TimeSpan.FromSeconds(5));
        var rule = $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/providers/Microsoft.Insights/metricAlerts/{name}";
        var release = new AzureRelease(Guid.NewGuid(), new(definition, 1), "Proof", null,
            [new("web", AzureApplication.AppName(Input.EnvironmentId, definition, "Proof", "web"), "docker.io/stefanprodan/podinfo:6.7.1", 9898, true, "/readyz", true, [], [], Cpu: 0.25m, Memory: 0.5m)]);
        try
        {
            var address = (await RunAsync(AzureApplicationAction.Deploy, release, null)).Address!;
            var mail = new MailRule(Email, DateTime.UtcNow, address, "Proof", release.Id);
            // The second time changes nothing.
            for (var i = 0; i < 2; i++) output.WriteLine($"Confirmed: {await Provider.MailAsync(Connection, environment, Input.EnvironmentId, name, mail, Stop)}");
            await UntilAsync("Healthy", TimeSpan.FromMinutes(30));
            // One round of tests that pass, so the rule has something to compare with.
            await Task.Delay(TimeSpan.FromMinutes(16), Stop);
            Assert.Equal("Healthy", await StatusAsync());
            var seen = (await Provider.ObserveAsync(Connection, environment, release, Stop)).Single();
            output.WriteLine($"Requests: {seen.Requests}");
            Assert.Equal((1, null, false), (seen.Ready, seen.Site, seen.Uncounted));
            await RunAsync(AzureApplicationAction.Remove, null, release);
            await UntilAsync("Unhealthy", TimeSpan.FromMinutes(45));
            var again = release with { Id = Guid.NewGuid() };
            Assert.Equal(address, (await RunAsync(AzureApplicationAction.Deploy, again, null)).Address);
            // A rollback also changes the test while the alert is active.
            output.WriteLine($"Confirmed: {await Provider.MailAsync(Connection, environment, Input.EnvironmentId, name, mail with { Release = again.Id }, Stop)}");
            await UntilAsync("Healthy", TimeSpan.FromMinutes(45));
        }
        finally
        {
            // Also when somebody stops this test.
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            try { await RunAsync(AzureApplicationAction.Remove, null, release, limit.Token); }
            finally
            {
                using var last = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                await Provider.MailAsync(Connection, environment, Input.EnvironmentId, name, null, last.Token);
            }
        }
        Assert.Null(await azure.ReadAsync(rule, "2018-03-01", Stop));

        async Task<string?> StatusAsync() => (string?)(await azure.ReadAsync(rule + "/status", "2018-03-01", Stop))?["value"]?.AsArray().FirstOrDefault()?["properties"]?["status"];

        async Task UntilAsync(string expected, TimeSpan patience)
        {
            var started = TimeProvider.System.GetTimestamp();
            for (var last = ""; last != expected; await Task.Delay(15000, Stop))
            {
                var passed = TimeProvider.System.GetElapsedTime(started);
                if ((await StatusAsync() ?? "No answer yet") is var now && now != last) output.WriteLine($"{passed.TotalMinutes,5:0.0} min: {last = now}");
                Assert.True(passed < patience, $"The rule did not become {expected}.");
            }
        }
    }

    private Task<AzureApplicationProgress> RunAsync(AzureApplicationAction action, AzureRelease? release, AzureRelease? current, CancellationToken? ct = null) =>
        Provider.RollOutAsync(Connection, environment, new(definition, Input.EnvironmentId, "Proof", action, release, current), _ => Task.CompletedTask, new(DateTime.UtcNow), ct ?? Stop);
}
