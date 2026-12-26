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
        // Both read before either claims. SQLite would otherwise finish the first one before the second starts.
        using var together = new Barrier(2);
        for (var round = 1; round <= 5; round++)
        {
            await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() =>
            {
                together.SignalAndWait(Stop);
                return CheckAsync();
            }, Stop)));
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
        Assert.Empty(await PeriodsAsync());
    }

    [Fact]
    public async Task A_failed_first_deployment_is_not_checked()
    {
        await DeployAsync(status: CloudOperationStatus.Failed);
        await CheckAsync();
        Assert.Equal(0, azure.Checks);
    }

    [Fact]
    public async Task Two_hiccups_with_hours_in_between_are_not_an_outage()
    {
        var release = await DeployAsync();
        azure.Sees = _ => Broken;
        await CheckAsync();
        // Somebody closed the laptop that Packboat runs on.
        await CheckAsync(seconds: 14 * 3600);
        Assert.Equal(HealthReading.Degraded, await ReadAsync(release));
        await CheckAsync(seconds: 60);
        Assert.Equal(HealthReading.Down, await ReadAsync(release));
    }

    [Fact]
    public async Task An_operation_that_can_not_be_read_only_stops_its_own_checks()
    {
        var release = await DeployAsync();
        await CheckAsync();
        var other = Guid.NewGuid();
        await DeployAsync(definition: other);
        await workspace.WithAsync(db => db.Database.ExecuteSqlRawAsync("UPDATE CloudOperations SET Input = 'damaged' WHERE Target LIKE {0}", [$"%{other:D}"], Stop));
        await CheckAsync(seconds: 60);
        Assert.Equal((2, HealthReading.Ready), (azure.Checks, await ReadAsync(release)));
    }

    [Fact]
    public async Task A_slow_application_does_not_hold_up_a_new_one()
    {
        var slow = await DeployAsync(definition: Guid.NewGuid());
        azure.Waits = (seen, ct) => seen.Id == slow.Id ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        using var worker = Worker(HealthPace.Default with { Limit = TimeSpan.FromSeconds(4) });
        var waiting = Assert.Single(await worker.StartDueAsync(Stop));
        var release = await DeployAsync();
        clock.Now += TimeSpan.FromMinutes(2);
        // The slow one is still busy, so it doesn't start again.
        await Assert.Single(await worker.StartDueAsync(Stop));
        Assert.Equal(HealthReading.Ready, await ReadAsync(release));
        // It gives up by itself.
        await waiting.WaitAsync(TimeSpan.FromSeconds(20), Stop);
    }

    [Fact]
    public async Task When_every_turn_is_taken_the_next_one_starts_later_with_what_runs_then()
    {
        for (var i = 0; i < ApplicationHealthService.Turns; i++) await DeployAsync(definition: Guid.NewGuid());
        var answer = new TaskCompletionSource();
        azure.Waits = (_, _) => answer.Task;
        using var worker = Worker();
        var busy = await worker.StartDueAsync(Stop);
        Assert.Equal(ApplicationHealthService.Turns, busy.Length);
        var old = await DeployAsync();
        Assert.Empty(await worker.StartDueAsync(Stop));
        clock.Now += TimeSpan.FromSeconds(5);
        var release = await DeployAsync(old);
        answer.SetResult();
        await Task.WhenAll(busy);
        await Task.WhenAll(await worker.StartDueAsync(Stop));
        Assert.Equal(HealthReading.Ready, await ReadAsync(release));
    }

    [Fact]
    public async Task One_cloud_account_that_does_not_answer_leaves_the_turns_of_another_alone()
    {
        for (var i = 0; i < ApplicationHealthService.Turns; i++) await DeployAsync(definition: Guid.NewGuid());
        var answer = new TaskCompletionSource();
        azure.Waits = (_, _) => answer.Task;
        using var worker = Worker();
        var busy = await worker.StartDueAsync(Stop);
        await DeployAsync();
        await workspace.WithAsync(db => db.CloudOperations.Where(row => row.Target.EndsWith(definition.ToString())).ExecuteUpdateAsync(set => set.SetProperty(row => row.ConnectionId, Guid.NewGuid()), Stop));
        _ = Assert.Single(await worker.StartDueAsync(Stop));
        answer.SetResult();
        await Task.WhenAll(busy);
    }

    [Fact]
    public async Task The_application_that_waited_longest_goes_first()
    {
        for (var i = 0; i < ApplicationHealthService.Turns; i++) await DeployAsync(definition: Guid.NewGuid());
        await CheckAsync();
        await DeployAsync();
        clock.Now += TimeSpan.FromMinutes(1);
        var answer = new TaskCompletionSource();
        List<Guid> seen = [];
        azure.Waits = (release, _) =>
        {
            lock (seen) seen.Add(release.Version.Id);
            return answer.Task;
        };
        using var worker = Worker();
        var busy = await worker.StartDueAsync(Stop);
        Assert.Equal(ApplicationHealthService.Turns, busy.Length);
        answer.SetResult();
        await Task.WhenAll(busy);
        Assert.Contains(definition, seen);
    }

    [Fact]
    public async Task The_history_tells_what_was_wrong_and_how_long()
    {
        var release = await DeployAsync();
        await CheckAsync();
        await CheckAsync(seconds: 60);
        azure.Sees = _ => Broken;
        // The first failed check is smoke, the second makes it fire from the first one on.
        await CheckAsync(seconds: 60);
        Assert.Equal([(HealthState.Ready, 0, 2), (HealthState.Degraded, 2, null)], await PeriodsAsync());
        await CheckAsync(seconds: 60);
        await CheckAsync(seconds: 60);
        azure.Sees = _ => Ready;
        await CheckAsync(seconds: 60);
        Assert.Equal([(HealthState.Ready, 0, 2), (HealthState.Down, 2, 5), (HealthState.Ready, 5, null)], await PeriodsAsync());
        // Nobody looked for ten minutes, so the history says nothing about them.
        await CheckAsync(seconds: 600);
        Assert.Equal([(HealthState.Ready, 5, 5), (HealthState.Ready, 15, null)], (await PeriodsAsync())[2..]);
        clock.Now += TimeSpan.FromMinutes(1);
        await DeployAsync(release);
        await CheckAsync();
        Assert.Equal([(HealthState.Ready, 15, 15), (HealthState.Ready, 16, null)], (await PeriodsAsync())[3..]);
        // After a month only the present is left.
        using var worker = Worker();
        clock.Now += TimeSpan.FromDays(31);
        await Task.WhenAll(await worker.StartDueAsync(Stop));
        clock.Now += TimeSpan.FromMinutes(1);
        await Task.WhenAll(await worker.StartDueAsync(Stop));
        clock.Now += TimeSpan.FromMinutes(61);
        await Task.WhenAll(await worker.StartDueAsync(Stop));
        var present = Assert.Single(await PeriodsAsync(), period => period.Until is null);
        Assert.True(present.Since > 31 * 24 * 60);
        Assert.All(await PeriodsAsync(), period => Assert.True(period.Since > 31 * 24 * 60));
    }

    [Fact]
    public async Task Trouble_that_comes_and_goes_or_outlasts_a_failed_change_is_one_problem()
    {
        var release = await DeployAsync();
        await CheckAsync();
        azure.Sees = _ => Broken;
        await CheckAsync(seconds: 60);
        await CheckAsync(seconds: 60);
        // Azure starts it again. It runs for a while and crashes again.
        azure.Sees = _ => [new("web", 1, new() { ["one"] = 1 })];
        await CheckAsync(seconds: 60);
        azure.Sees = _ => Broken;
        await CheckAsync(seconds: 60);
        // The repair fails after ten minutes, and the old version still runs.
        clock.Now += TimeSpan.FromMinutes(10);
        await DeployAsync(release, CloudOperationStatus.Failed);
        await CheckAsync();
        Assert.Equal([(HealthState.Ready, 0, 1), (HealthState.Down, 1, null)], await PeriodsAsync());
        // After a night without checks, nobody knows whether it is the same problem.
        await CheckAsync(seconds: 14 * 3600);
        Assert.Equal((HealthState.Down, 1, 14), (await PeriodsAsync())[1]);
        Assert.Equal((HealthState.Degraded, 14 + 14 * 60, null), (await PeriodsAsync())[2]);
    }

    [Fact]
    public async Task An_answer_that_comes_late_does_not_replace_a_newer_one()
    {
        var release = await DeployAsync();
        var answer = new TaskCompletionSource();
        azure.Waits = (_, _) => answer.Task;
        var late = await Worker().StartDueAsync(Stop);
        while (azure.Checks == 0) await Task.Delay(10, Stop);
        azure.Waits = null;
        await CheckAsync(seconds: 60);
        azure.Sees = _ => Broken;
        answer.SetResult();
        await Task.WhenAll(late);
        Assert.Equal((2, HealthReading.Ready), (azure.Checks, await ReadAsync(release)));
    }

    [Fact]
    public async Task Only_the_approved_connection_and_the_newest_state_of_the_environment_are_used()
    {
        var release = await DeployAsync();
        await workspace.AddEnvironmentAsync("newer.example", clock.Now.UtcDateTime.AddDays(1));
        await CheckAsync();
        Assert.Equal("newer.example", azure.Place?.Domain);
        await workspace.WithAsync(db => db.CloudOperations.Where(row => row.Kind == CloudOperationKind.Application).ExecuteUpdateAsync(set => set.SetProperty(row => row.ScopeHash, "another"), Stop));
        for (var minute = 0; minute < 4; minute++) await CheckAsync(seconds: 60);
        Assert.Equal((1, HealthReading.Unknown), (azure.Checks, await ReadAsync(release)));
    }

    private ApplicationHealthService Worker(HealthPace? pace = null) =>
        new(workspace.Scopes, [azure], workspace.Connections, pace ?? HealthPace.Default, clock, NullLogger<ApplicationHealthService>.Instance);

    private async Task CheckAsync(int seconds = 0)
    {
        clock.Now += TimeSpan.FromSeconds(seconds);
        using var worker = Worker();
        await Task.WhenAll(await worker.StartDueAsync(Stop));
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

    /// <summary>Every state in minutes since the first check.</summary>
    private async Task<(HealthState State, double Since, double? Until)[]> PeriodsAsync()
    {
        var rows = await workspace.WithAsync(db => db.ApplicationHealthPeriods.AsNoTracking().OrderBy(row => row.SinceUtc).ToListAsync(Stop));
        double Minutes(DateTime time) => (time - Clock.Start.UtcDateTime).TotalMinutes;
        return [.. rows.Select(row => (row.State, Minutes(row.SinceUtc), row.UntilUtc is { } until ? Minutes(until) : (double?)null))];
    }

    public async ValueTask InitializeAsync() => workspace = await CloudWorkspace.CreateAsync();
    public ValueTask DisposeAsync() => workspace.DisposeAsync();

    private sealed class Clock : TimeProvider
    {
        public static readonly DateTimeOffset Start = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        public DateTimeOffset Now { get; set; } = Start;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
