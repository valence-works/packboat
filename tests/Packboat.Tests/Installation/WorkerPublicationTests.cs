using System.Net;
using System.Net.Http.Json;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Installation;

public sealed class WorkerPublicationTests : IDisposable
{
    private readonly DirectoryInfo artifacts = Directory.CreateTempSubdirectory("packboat-publication-");
    private int runnerRequests;

    public void Dispose() => artifacts.Delete(recursive: true);

    private WorkerPublicationRunner Runner(string environment)
    {
        var settings = Settings.Of();
        var http = new HttpClient(new RoutingHandler(_ =>
        {
            runnerRequests++;
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new RunnerReply("runner", "Accepted"), options: PortalJson.Options) };
        })) { BaseAddress = new Uri("http://runner:8080/") };
        return new(new RunnerClient(http, new PlanFeedGrants(new WorkspaceCredentials(settings), settings)),
            new FileArtifactStore(new ArtifactPaths(artifacts.FullName)), new HostEnvironment(environment));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Outside_development_the_worker_publishes_to_every_registry(bool managed)
    {
        var publish = Requests.Publish(managed);
        var reply = await Runner("Production").CreateOrGetAsync(publish, TestContext.Current.CancellationToken);
        Assert.Equal((publish.OperationId.ToString("N"), 0), (reply.ExecutionId, runnerRequests));
    }

    [Fact]
    public async Task The_runner_still_builds()
    {
        await Runner("Production").CreateOrGetAsync(Requests.Build(), TestContext.Current.CancellationToken);
        Assert.Equal(1, runnerRequests);
    }

    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public async Task In_development_the_runner_publishes_to_its_own_registry(bool managed, int expected)
    {
        await Runner("Development").CreateOrGetAsync(Requests.Publish(managed), TestContext.Current.CancellationToken);
        Assert.Equal(expected, runnerRequests);
    }

    [Fact]
    public async Task The_result_comes_from_the_worker()
    {
        var publish = Requests.Publish(managed: false);
        var operation = new Operation { Id = publish.OperationId, OrganizationId = publish.OrganizationId, ProjectId = publish.ProjectId,
            Kind = OperationKind.Publish, InputJson = PortalJson.Encode(publish) };
        var runner = Runner("Production");
        Assert.Equal("Running", (await runner.GetAsync(operation, TestContext.Current.CancellationToken)).State);

        await new FileArtifactStore(new ArtifactPaths(artifacts.FullName)).StorePublicationResultAsync(publish.OrganizationId, publish.ProjectId,
            publish.OperationId, new RunnerReply("worker", "Succeeded"), TestContext.Current.CancellationToken);
        Assert.Equal("Succeeded", (await runner.GetAsync(operation, TestContext.Current.CancellationToken)).State);
        Assert.Equal(0, runnerRequests);
    }
}
