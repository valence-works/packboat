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

    [Fact]
    public void A_deployment_followed_a_version_without_problems()
    {
        var past = From([Deploy(Current, Old, hours: 1), Deploy(Old, null, hours: 73)], [Period(Old, HealthState.Ready, 73, 1), Period(Current, HealthState.Down, 0.5, null)]);
        Assert.Equal((Now.AddHours(-1), true, new EarlierRun(4, Now.AddHours(-73)), Now.AddHours(-73)), (past.LiveUtc, past.Deployed, past.Before, past.WatchedUtc));
        Assert.Equal((HealthState.Down, null), (past.Problems.Single().State, past.Problems.Single().UntilUtc));
    }

    [Fact]
    public void Only_a_version_that_was_checked_can_be_called_good()
    {
        CloudOperation[] changes = [Deploy(Current, Old, hours: 1), Deploy(Old, null, hours: 73)];
        Assert.Null(From(changes, []).Before);
        Assert.Null(From(changes, [Period(Old, HealthState.Ready, 73, 40), Period(Old, HealthState.Degraded, 40, 39), Period(Old, HealthState.Ready, 39, 1)]).Before);
        // It had a problem in an earlier life, and none since it came back.
        Assert.NotNull(From(changes, [Period(Old, HealthState.Down, 90, 80), Period(Old, HealthState.Ready, 73, 1)]).Before);
    }

    [Fact]
    public void A_rollback_or_a_removal_is_no_deployment()
    {
        var back = From([Change(AzureApplicationAction.Rollback, Old, Current, 1), Deploy(Current, Old, 2)], []);
        Assert.False(back.Deployed);
        Assert.Equal(Now.AddHours(-1), back.LiveUtc);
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

    private static AzureApplicationPast From(CloudOperation[] changes, ApplicationHealthPeriod[] periods) => AzureApplicationPast.From(changes, periods, Checked, Now);
    private static AzureRelease Release(int version) => new(Guid.NewGuid(), new(Definition, version), "Shop", null, [AzureApplicationTests.Service("web")]);
    private static CloudOperation Deploy(AzureRelease release, AzureRelease? before, double hours) => Change(AzureApplicationAction.Deploy, release, before, hours);
    private static CloudOperation Change(AzureApplicationAction action, AzureRelease? release, AzureRelease? before, double hours) => new()
    {
        Target = "shop", ScopeHash = "", Actor = "owner", Kind = CloudOperationKind.Application, Status = CloudOperationStatus.Succeeded,
        Input = PortalJson.Encode(new AzureApplicationInput(Definition, Environment, "Shop", action, release, before)), RequestedUtc = Now.AddHours(-hours).AddMinutes(-2), CompletedUtc = Now.AddHours(-hours)
    };
    private static ApplicationHealthPeriod Period(AzureRelease release, HealthState state, double from, double? until) => new()
    {
        Target = "shop", Service = "web", Release = release.Id, Version = release.Version.Version, State = state, SinceUtc = Now.AddHours(-from), UntilUtc = until is { } hours ? Now.AddHours(-hours) : null
    };
}
