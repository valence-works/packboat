using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Runner;
using Packboat.Tests.Support;

namespace Packboat.Tests.Runner;

/// <summary>Outside Development the runner plans and builds images. It starts no containers for applications and holds no registry.</summary>
public sealed class ProductionRunnerTests : IAsyncLifetime
{
    private readonly DirectoryInfo artifacts = Directory.CreateTempSubdirectory("packboat-runner-");
    private readonly HttpClient client = new();
    private WebApplication? runner;

    public async ValueTask InitializeAsync()
    {
        runner = RunnerApplication.Create(["--environment=Production", "--urls=http://127.0.0.1:0", "--Runner:Token=secret",
            "--Portal:Artifacts=" + artifacts.FullName]);
        await runner.StartAsync();
        client.BaseAddress = new Uri(runner.Urls.Single());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "secret");
    }

    public async ValueTask DisposeAsync()
    {
        client.Dispose();
        if (runner is not null)
        {
            await runner.StopAsync();
            await runner.DisposeAsync();
        }
        artifacts.Delete(recursive: true);
    }

    [Fact]
    public async Task It_starts_without_a_registry() => Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", Stop)).StatusCode);

    [Theory]
    [InlineData("/berths/{0}/{1}/platform")]
    [InlineData("/berths/{0}/{1}")]
    [InlineData("/rollout-permissions")]
    public async Task It_offers_nothing_that_runs_an_application(string path) =>
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(string.Format(null, path, Guid.NewGuid(), Guid.Empty), Stop)).StatusCode);

    [Fact]
    public async Task It_refuses_a_job_without_the_token()
    {
        client.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Job(Requests.Plan()), Stop)).StatusCode);
    }

    [Fact]
    public async Task It_accepts_a_plan_that_reads_packages_through_the_portal_next_to_it()
    {
        var plan = Requests.Plan(feed: new(new Uri("http://portal:8080/internal/runner-feed/"), new string('A', 70)));
        var response = await client.PutAsJsonAsync(Job(plan), plan, PortalJson.Options, Stop);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task It_refuses_a_plan_that_would_send_its_grant_over_the_internet_unencrypted()
    {
        var plan = Requests.Plan(feed: new(new Uri("http://packboat.example.com/internal/runner-feed/"), new string('A', 70)));
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Job(plan), plan, PortalJson.Options, Stop)).StatusCode);
    }

    [Fact]
    public async Task It_refuses_to_publish()
    {
        var publish = Requests.Publish(managed: false);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PutAsJsonAsync(Job(publish), publish, PortalJson.Options, Stop)).StatusCode);
    }

    private static CancellationToken Stop => TestContext.Current.CancellationToken;
    private static string Job(OperationInput input) => $"/jobs/{input.OrganizationId}/{input.ProjectId}/{input.OperationId}";
}
