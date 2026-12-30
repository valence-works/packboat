using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Hosting;

/// <summary>What the canvas says about the time before now.</summary>
public sealed class AzureApplicationPastTests
{
    private static readonly DateTime Now = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Guid Environment = Guid.NewGuid(), Definition = Guid.NewGuid();
    private static readonly AzureRelease Old = Release(4), Current = Release(5);
    private static readonly ApplicationHealth Checked = new() { Target = "shop", CheckedUtc = Now.AddSeconds(-20) };

    private static CloudOperation[] Twice => [Deploy(Current, Old, hours: 1), Deploy(Old, null, hours: 73)];

    [Fact]
    public void A_deployment_that_broke_something_is_the_first_suspect()
    {
        var past = From(Twice, [Period(Old, HealthState.Ready, 73, 1), Period(Current, HealthState.Down, 0.5, null)]);
        Assert.Equal((Now.AddHours(-1), true, true, new EarlierRun(4, Now.AddHours(-73)), Now.AddHours(-73)), (past.LiveUtc, past.Deployed, past.Suspect, past.Before, past.WatchedUtc));
        // Nobody looked in the first half hour, so it can have been wrong from the start.
        Assert.Equal([new("web", Now.AddHours(-0.5), Found: true, Already: false)], past.Troubles);
        Assert.Null(past.Problems.Single().UntilUtc);
        Assert.False(From(Twice, [Period(Old, HealthState.Ready, 73, 1), Period(Current, HealthState.Ready, 1, 0.5), Period(Current, HealthState.Down, 0.5, null)]).Troubles[0].Found);
    }

    [Fact]
    public void Trouble_from_before_or_long_after_a_deployment_is_no_reason_to_go_back()
    {
        var already = From(Twice, [Period(Old, HealthState.Ready, 73, 3), Period(Old, HealthState.Down, 3, 1.1), Period(Current, HealthState.Down, 1, null)]);
        Assert.Equal((false, true, null), (already.Suspect, already.Troubles[0].Already, already.Before));
        // It only smoked before, and now it burns.
        var worse = From(Twice, [Period(Old, HealthState.Ready, 73, 1.1), Period(Old, HealthState.Degraded, 1.1, 1), Period(Current, HealthState.Down, 1, null)]);
        Assert.Equal((true, false), (worse.Suspect, worse.Troubles[0].Already));
        var later = From([Deploy(Current, Old, hours: 5), Deploy(Old, null, hours: 73)], [Period(Old, HealthState.Ready, 73, 5), Period(Current, HealthState.Ready, 5, 3), Period(Current, HealthState.Down, 3, null)]);
        Assert.Equal((false, 1), (later.Suspect, later.Troubles.Length));
    }

    [Fact]
    public void Going_back_does_not_repair_the_database_server()
    {
        Assert.False(From(Twice, [Period(Old, HealthState.Ready, 73, 1), Period(Current, HealthState.Down, 0.9, null), Server(Current, HealthState.Down, 0.9, null)]).Suspect);
        // The server runs again, and the service still counts requests that failed meanwhile.
        Assert.False(From(Twice, [Period(Old, HealthState.Ready, 73, 1), Period(Current, HealthState.Down, 0.9, null), Server(Current, HealthState.Down, 0.9, 0.1), Server(Current, HealthState.Ready, 0.1, null)]).Suspect);
        Assert.True(From(Twice, [Period(Old, HealthState.Ready, 73, 1), Period(Current, HealthState.Down, 0.5, null), Server(Current, HealthState.Down, 0.9, 0.7), Server(Current, HealthState.Ready, 0.7, null)]).Suspect);
    }

    [Fact]
    public void Trouble_of_the_database_server_goes_on_from_one_release_to_the_next()
    {
        var first = Release(3);
        Assert.Equal(Now.AddHours(-3), Since(Server(first, HealthState.Ready, 9, 3), Server(first, HealthState.Degraded, 3, 1.5), Server(Old, HealthState.Down, 1.4, 1.1), Server(Current, HealthState.Down, 1, null)));
        // It ran again in between.
        Assert.Equal(Now.AddHours(-0.5), Since(Server(Old, HealthState.Down, 3, 1.1), Server(Current, HealthState.Ready, 1, 0.5), Server(Current, HealthState.Down, 0.5, null)));

        static DateTime Since(params ApplicationHealthPeriod[] periods) => From(Twice, periods).Troubles.Single().SinceUtc;
    }

    [Fact]
    public void Only_a_version_that_was_checked_can_be_called_good()
    {
        Assert.Null(From(Twice, []).Before);
        Assert.Null(From(Twice, [Period(Old, HealthState.Ready, 73, 40), Period(Old, HealthState.Degraded, 40, 39), Period(Old, HealthState.Ready, 39, 1)]).Before);
        // It had a problem in an earlier life, and none since it came back. The first check was a day later.
        Assert.Equal(new EarlierRun(4, Now.AddHours(-49)), From(Twice, [Period(Old, HealthState.Down, 90, 80), Period(Old, HealthState.Ready, 49, 1)]).Before);
    }

    [Fact]
    public void Time_without_checks_is_never_time_without_problems()
    {
        CloudOperation[] changes = [Deploy(Current, null, hours: 500)];
        Assert.Equal(TimeSpan.Zero, From(changes, [Period(Current, HealthState.Ready, 500, null)]).Missed);
        var past = From(changes, [Period(Current, HealthState.Ready, 500, 30), Period(Current, HealthState.Ready, 20, 10.1), Period(Current, HealthState.Down, 10, null)]);
        Assert.Equal((TimeSpan.FromHours(10), new Blank(Now.AddHours(-30), Now.AddHours(-20))), (past.Missed, Assert.Single(past.Unwatched)));
        // The worker stopped eight days ago.
        var stopped = AzureApplicationPast.From(changes, [Period(Current, HealthState.Ready, 500, null)], new() { Target = "shop", CheckedUtc = Now.AddDays(-8) }, Now);
        Assert.Equal((TimeSpan.FromDays(7), 0), (stopped.Missed, stopped.Troubles.Length));
    }

    [Fact]
    public void A_rollback_or_a_removal_is_no_deployment()
    {
        var back = From([Change(AzureApplicationAction.Rollback, Old, Current, 1), Deploy(Current, Old, 2)], []);
        Assert.False(back.Deployed);
        Assert.Equal(Now.AddHours(-1), back.LiveUtc);
        // That release ran before. Its earlier life says nothing about when somebody looked last.
        var again = From([Change(AzureApplicationAction.Rollback, Old, Current, 1), Deploy(Current, Old, 2)], [Period(Old, HealthState.Ready, 73, 2), Period(Old, HealthState.Down, 1, null)]);
        Assert.Equal((false, false), (again.Suspect, again.Troubles.Single().Found));
        var first = From([Deploy(Current, null, 1), Change(AzureApplicationAction.Remove, null, Old, 2)], []);
        Assert.Equal((true, null), (first.Deployed, first.Before));
        Assert.Null(From([], []).LiveUtc);
    }

    [Fact]
    public void A_problem_ends_with_the_last_check_when_nobody_looks_anymore()
    {
        var past = AzureApplicationPast.From([Deploy(Current, null, 5)], [Period(Current, HealthState.Down, 3, null)], new() { Target = "shop", CheckedUtc = Now.AddHours(-1) }, Now);
        Assert.Equal(Now.AddHours(-1), past.Problems.Single().UntilUtc);
    }

    [Fact]
    public void Trouble_that_comes_and_goes_does_not_hide_an_earlier_outage()
    {
        var flapping = Enumerable.Range(0, 400).Select(i => Period(Current, HealthState.Degraded, 40 - i * 0.1, 39.95 - i * 0.1));
        var past = From([Deploy(Current, null, 500)], [Period(Current, HealthState.Down, 400, 399), Period(Current, HealthState.Down, 150, 149), Server(Current, HealthState.Down, 150, 149.5), .. flapping]);
        // The one of seventeen days ago is gone. Of what came at the same time, every service is still there.
        Assert.Equal([ServiceObservation.DatabaseServer, "web"], past.Problems.Where(period => period.State == HealthState.Down).Select(period => period.Service).Order());
        Assert.All(past.Problems.Where(period => period.State == HealthState.Down), period => Assert.Equal(Now.AddHours(-150), period.SinceUtc));
        // Six began every hour. Before the newest hundred, one is left for each quarter.
        Assert.InRange(past.Problems.Length, 201, 260);
        Assert.Equal(past.Problems.OrderByDescending(period => period.SinceUtc), past.Problems);
    }

    private static AzureApplicationPast From(CloudOperation[] changes, ApplicationHealthPeriod[] periods) => AzureApplicationPast.From(changes, periods, Checked, Now);
    private static AzureRelease Release(int version) => new(Guid.NewGuid(), new(Definition, version), "Shop", null, [AzureApplicationTests.Service("web")]);
    private static CloudOperation Deploy(AzureRelease release, AzureRelease? before, double hours) => Change(AzureApplicationAction.Deploy, release, before, hours);
    private static CloudOperation Change(AzureApplicationAction action, AzureRelease? release, AzureRelease? before, double hours) => new()
    {
        Target = "shop", ScopeHash = "", Actor = "owner", Kind = CloudOperationKind.Application, Status = CloudOperationStatus.Succeeded,
        Input = PortalJson.Encode(new AzureApplicationInput(Definition, Environment, "Shop", action, release, before)), RequestedUtc = Now.AddHours(-hours).AddMinutes(-2), CompletedUtc = Now.AddHours(-hours)
    };
    private static ApplicationHealthPeriod Server(AzureRelease release, HealthState state, double from, double? until) => Period(release, state, from, until, ServiceObservation.DatabaseServer);
    private static ApplicationHealthPeriod Period(AzureRelease release, HealthState state, double from, double? until, string service = "web") => new()
    {
        Target = "shop", Service = service, Release = release.Id, Version = release.Version.Version, State = state, SinceUtc = Now.AddHours(-from), UntilUtc = until is { } hours ? Now.AddHours(-hours) : null
    };
}
