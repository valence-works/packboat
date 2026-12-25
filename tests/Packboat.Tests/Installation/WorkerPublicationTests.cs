using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Installation;

public sealed class WorkerPublicationTests : IDisposable
{
    private readonly DirectoryInfo folder = Directory.CreateTempSubdirectory("packboat-publication-");
    private int runnerRequests;
    private static CancellationToken Stop => TestContext.Current.CancellationToken;
    private FileArtifactStore Artifacts => new(new ArtifactPaths(folder.FullName));

    public void Dispose() => folder.Delete(recursive: true);

    private static PublicationRule Rule(string environment, string? pulumi = null) =>
        new(Settings.Of(("Cloud:PulumiBackend", pulumi)), new HostEnvironment(environment));

    private WorkerPublicationRunner Runner(PublicationRule rule)
    {
        var settings = Settings.Of();
        var http = new HttpClient(new RoutingHandler(_ =>
        {
            runnerRequests++;
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new RunnerReply("runner", "Accepted"), options: PortalJson.Options) };
        })) { BaseAddress = new Uri("http://runner:8080/") };
        return new(new RunnerClient(http, new PlanFeedGrants(new WorkspaceCredentials(settings), settings)), Artifacts, rule);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Outside_development_the_runner_never_publishes(bool managed)
    {
        var publish = Requests.Publish(managed);
        var reply = await Runner(Rule("Production")).CreateOrGetAsync(publish, Stop);
        Assert.Equal((publish.OperationId.ToString("N"), 0), (reply.ExecutionId, runnerRequests));
    }

    [Fact]
    public async Task The_runner_still_builds()
    {
        await Runner(Rule("Production")).CreateOrGetAsync(Requests.Build(), Stop);
        Assert.Equal(1, runnerRequests);
    }

    [Theory]
    [InlineData(true, "file:///state", false)]
    [InlineData(true, null, true)]
    [InlineData(false, "file:///state", true)]
    public async Task In_development_the_worker_only_publishes_to_registries_that_Pulumi_made(bool managed, string? pulumi, bool runner)
    {
        await Runner(Rule("Development", pulumi)).CreateOrGetAsync(Requests.Publish(managed), Stop);
        Assert.Equal(runner ? 1 : 0, runnerRequests);
    }

    [Fact]
    public async Task The_worker_picks_up_a_publication_and_reports_its_result()
    {
        // No registry is registered, so the publication ends before it needs a network or skopeo.
        var publish = Requests.Publish(managed: false);
        var operation = new Operation { Id = publish.OperationId, OrganizationId = publish.OrganizationId, ProjectId = publish.ProjectId,
            Kind = OperationKind.Publish, Status = OperationStatus.Submitted, InputJson = PortalJson.Encode(publish) };
        var runner = Runner(Rule("Production"));
        Assert.Equal("Running", (await runner.GetAsync(operation, Stop)).State);

        await using var services = Services();
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
            await db.Database.EnsureCreatedAsync(Stop);
            db.Operations.Add(operation);
            await db.SaveChangesAsync(Stop);
        }
        using var worker = new PublicationService(services.GetRequiredService<IServiceScopeFactory>(), Rule("Production"), NullLogger<PublicationService>.Instance);
        await worker.StartAsync(Stop);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        RunnerReply reply;
        while ((reply = await runner.GetAsync(operation, limit.Token)).State == "Running") await Task.Delay(50, limit.Token);
        await worker.StopAsync(Stop);

        Assert.Equal(("Failed", 0), (reply.State, runnerRequests));
    }

    private ServiceProvider Services() => new ServiceCollection()
        .AddSingleton<IConfiguration>(Settings.Of()).AddSingleton<IHostEnvironment>(new HostEnvironment("Production"))
        .AddDbContext<PortalDb, SqlitePortalDb>(options => options.UseSqlite($"Data Source={Path.Combine(folder.FullName, "portal.db")};Pooling=False;Foreign Keys=False"))
        .AddSingleton<ArtifactStore>(Artifacts).AddSingleton<WorkspaceCredentials>().AddSingleton<CloudConnections>()
        .AddSingleton<AzureCloudAuthentication>().AddHttpClient<RegistryPublisher>().Services.BuildServiceProvider();
}
