using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Hosting;

/// <summary>When the worker checks an application, and what it leaves behind.</summary>
public sealed class ApplicationHealthServiceTests : IAsyncLifetime
{
    private readonly Clock clock = new();
    private readonly FakeCloudProvider azure = new() { Sees = _ => Ready };
    private readonly Guid definition = Guid.NewGuid();
    private CloudWorkspace workspace = null!;
    private static readonly ServiceObservation[] Ready = [new("web", 1, [])], Broken = [new("web", 0, [], "Exit code 1.")];
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_application_is_checked_once_a_minute()
    {
        var release = await DeployAsync();
        await CheckAsync();
        Assert.Equal(HealthReading.Ready, await ReadAsync(release));
        await CheckAsync(seconds: 30);
        Assert.Equal(1, azure.Checks);
        azure.Sees = _ => Broken;
        await CheckAsync(seconds: 30);
        await CheckAsync(seconds: 60);
        Assert.Equal((3, HealthReading.Down), (azure.Checks, await ReadAsync(release)));
    }

    [Fact]
    public async Task Two_workers_share_the_work()
    {
        await DeployAsync();
        for (var round = 1; round <= 3; round++)
        {
            await Task.WhenAll(Worker().CheckAsync(Stop), Worker().CheckAsync(Stop));
            Assert.Equal(round, azure.Checks);
            clock.Now += TimeSpan.FromMinutes(1);
        }
    }

    [Fact]
    public async Task A_new_version_is_checked_at_once_and_not_while_it_is_on_its_way()
    {
        var old = await DeployAsync();
        await CheckAsync();
        await CheckAsync(seconds: 5);
        var next = await DeployAsync(old, CloudOperationStatus.DeployQueued);
        await CheckAsync(seconds: 90);
        Assert.Equal(1, azure.Checks);
        await workspace.WithAsync(db => db.CloudOperations.Where(row => row.Status == CloudOperationStatus.DeployQueued).ExecuteUpdateAsync(set => set
            .SetProperty(row => row.Status, CloudOperationStatus.Succeeded).SetProperty(row => row.ActiveTarget, (string?)null).SetProperty(row => row.CompletedUtc, clock.Now.UtcDateTime), Stop));
        await CheckAsync(seconds: 1);
        Assert.Equal((2, HealthReading.Ready), (azure.Checks, await ReadAsync(next)));
        clock.Now += TimeSpan.FromSeconds(10);
        next = await DeployAsync(next);
        Assert.Equal(HealthReading.Checking, await ReadAsync(next));
        await CheckAsync(seconds: 1);
        Assert.Equal((3, HealthReading.Ready), (azure.Checks, await ReadAsync(next)));
    }

    [Fact]
    public async Task An_unreachable_Azure_says_nothing_about_the_application()
    {
        var release = await DeployAsync();
        await CheckAsync();
        azure.Sees = _ => throw new CloudOperationException("Azure did not answer.");
        await CheckAsync(seconds: 60);
        Assert.Equal(HealthReading.Ready, await ReadAsync(release));
        for (var minute = 0; minute < 3; minute++) await CheckAsync(seconds: 60);
        Assert.Equal(HealthReading.Unknown, await ReadAsync(release));
    }

    [Fact]
    public async Task One_application_that_can_not_be_checked_does_not_keep_the_others()
    {
        var release = await DeployAsync();
        var other = Guid.NewGuid();
        await DeployAsync(definition: other);
        azure.Sees = seen => seen.Version.Id == other ? throw new InvalidOperationException() : Ready;
        await CheckAsync();
        Assert.Equal((2, HealthReading.Ready), (azure.Checks, await ReadAsync(release)));
    }

    [Fact]
    public async Task A_removed_application_leaves_nothing_behind()
    {
        var release = await DeployAsync();
        await CheckAsync();
        clock.Now += TimeSpan.FromMinutes(1);
        await workspace.SaveAsync(workspace.Rollout(CloudOperationStatus.Succeeded, new(definition, workspace.Environment, "Shop", AzureApplicationAction.Remove, null, release), clock.Now.UtcDateTime));
        await CheckAsync();
        Assert.Equal(1, azure.Checks);
        Assert.Equal(0, await workspace.WithAsync(db => db.ApplicationHealth.CountAsync(Stop)));
    }

    [Fact]
    public async Task A_failed_first_deployment_is_not_checked()
    {
        await DeployAsync(status: CloudOperationStatus.Failed);
        await CheckAsync();
        Assert.Equal(0, azure.Checks);
    }

    private ApplicationHealthService Worker() => new(workspace.Scopes, [azure], workspace.Connections, HealthPace.Default, clock, NullLogger<ApplicationHealthService>.Instance);

    private Task CheckAsync(int seconds = 0)
    {
        clock.Now += TimeSpan.FromSeconds(seconds);
        return Worker().CheckAsync(Stop);
    }

    private async Task<AzureRelease> DeployAsync(AzureRelease? current = null, CloudOperationStatus status = CloudOperationStatus.Succeeded, Guid? definition = null)
    {
        var id = definition ?? this.definition;
        var release = new AzureRelease(Guid.NewGuid(), new(id, 1), "Shop", null, [AzureApplicationTests.Service("web")]);
        await workspace.SaveAsync(workspace.Rollout(status, new(id, workspace.Environment, "Shop", AzureApplicationAction.Deploy, release, current), clock.Now.UtcDateTime));
        return release;
    }

    private async Task<HealthReading> ReadAsync(AzureRelease release)
    {
        var target = AzureApplication.Target(workspace.Organization, workspace.Environment, definition);
        var deployed = await workspace.WithAsync(db => db.CloudOperations.Where(row => row.Target == target).MaxAsync(row => row.CompletedUtc, Stop));
        var row = await workspace.WithAsync(db => db.ApplicationHealth.AsNoTracking().SingleOrDefaultAsync(row => row.Target == target, Stop));
        return ApplicationHealth.Read(row, release.Id, deployed!.Value, clock.Now.UtcDateTime).State;
    }

    public async ValueTask InitializeAsync() => workspace = await CloudWorkspace.CreateAsync();
    public ValueTask DisposeAsync() => workspace.DisposeAsync();

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
