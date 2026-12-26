using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Hosting;

/// <summary>What the checks of a running application add up to.</summary>
public sealed class ApplicationHealthReportTests
{
    private static readonly DateTime Start = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
    private static readonly AzureRelease Release = new(Guid.NewGuid(), new(Guid.NewGuid(), 1), "Shop", null,
        [AzureApplicationTests.Service("cache"), AzureApplicationTests.Service("web") with { Copies = 2 }]);
    private ApplicationHealthReport? report;
    private int minute;

    [Fact]
    public void An_application_is_ready_when_every_copy_is()
    {
        Check(Cache(), Web());
        Assert.Equal(HealthState.Ready, report!.State);
        Assert.All(report.Services, service => Assert.Null(service.Reason));
    }

    [Fact]
    public void One_failed_check_is_smoke_and_the_second_is_fire()
    {
        Check(Cache(), Web());
        Check(Cache(ready: 0, reason: "Exit code 1."), Web());
        Assert.Equal((HealthState.Degraded, "Exit code 1."), (Of("cache").State, Of("cache").Reason));
        Check(Cache(ready: 0, reason: "Exit code 1."), Web());
        Assert.Equal((HealthState.Down, HealthState.Ready), (Of("cache").State, Of("web").State));
        Assert.Equal(HealthState.Down, report!.State);
        Check(Cache(), Web());
        Assert.Equal(HealthState.Ready, report!.State);
    }

    [Fact]
    public void A_good_check_in_between_starts_the_count_again()
    {
        Check(Cache(ready: 0), Web());
        Check(Cache(), Web());
        Check(Cache(ready: 0), Web());
        Assert.Equal(HealthState.Degraded, report!.State);
    }

    [Fact]
    public void A_missing_copy_is_smoke_however_long_it_takes()
    {
        for (var i = 0; i < 3; i++) Check(Cache(), Web(ready: 1, reason: "Exit code 1."));
        Assert.Equal((HealthState.Degraded, "1 of 2 copies is ready. Exit code 1."), (Of("web").State, Of("web").Reason));
    }

    [Fact]
    public void A_public_address_that_fails_twice_is_fire_although_every_copy_is_ready()
    {
        Check(Cache(), Web(site: "The public address answers with HTTP 500."));
        Assert.Equal(HealthState.Degraded, report!.State);
        Check(Cache(), Web(site: "The public address answers with HTTP 500."));
        Assert.Equal((HealthState.Down, "The public address answers with HTTP 500."), (Of("web").State, Of("web").Reason));
    }

    [Fact]
    public void Visitors_on_another_version_are_smoke_while_the_address_works()
    {
        for (var i = 0; i < 3; i++) Check(Cache(), Web() with { Detour = "Azure sends 100% of the visitors to another version." });
        Assert.Equal((HealthState.Degraded, "Azure sends 100% of the visitors to another version."), (Of("web").State, Of("web").Reason));
    }

    [Theory]
    [InlineData(100, 5, "5 of 100 requests failed in 5 minutes.")]
    [InlineData(100, 4, null)]
    [InlineData(20, 1, "1 of 20 requests failed in 5 minutes.")]
    [InlineData(19, 19, null)]
    [InlineData(0, 0, null)]
    public void Many_failed_requests_are_smoke_and_never_fire(int total, int failed, string? reason)
    {
        for (var i = 0; i < 3; i++) Check(Cache(), Web() with { Requests = new(total, failed) });
        Assert.Equal((reason is null ? HealthState.Ready : HealthState.Degraded, reason), (Of("web").State, Of("web").Reason));
    }

    /// <summary>Otherwise a service that fails turns green because Azure Monitor doesn't answer.</summary>
    [Fact]
    public void Requests_that_nobody_counted_are_no_sign_of_a_repair()
    {
        Check(Cache(), Web() with { Requests = new(100, 100) });
        Check(Cache(), Web() with { Uncounted = true });
        Assert.Equal((HealthState.Degraded, "100 of 100 requests failed in 5 minutes.", true), (Of("web").State, Of("web").Reason, Of("web").Uncounted));
        minute = 15;
        Check(Cache(), Web() with { Uncounted = true });
        Assert.Equal((HealthState.Ready, true), (Of("web").State, Of("web").Uncounted));
        Check(Cache(), Web() with { Requests = new(100, 0) });
        Assert.Equal((HealthState.Ready, false), (Of("web").State, Of("web").Uncounted));
    }

    [Fact]
    public void A_database_server_that_stopped_takes_the_application_down()
    {
        var stopped = new ServiceObservation(ServiceObservation.DatabaseServer, 0, [], "Somebody stopped it in Azure.");
        Check(Cache(), Web(), stopped);
        Assert.Equal(HealthState.Degraded, report!.State);
        Check(Cache(), Web(), stopped);
        Assert.Equal((HealthState.Down, HealthState.Down, HealthState.Ready), (report!.State, Of(ServiceObservation.DatabaseServer).State, Of("web").State));
    }

    [Fact]
    public void A_restart_is_smoke_for_a_quarter_of_an_hour()
    {
        // Restarts from before the first check belong to the start of this version.
        Check(Cache(restarts: 2), Web());
        Assert.Equal(HealthState.Ready, report!.State);
        Check(Cache(restarts: 3), Web());
        Assert.Equal((HealthState.Degraded, "Azure restarted it in the last 15 minutes."), (Of("cache").State, Of("cache").Reason));
        minute = 15;
        Check(Cache(restarts: 3), Web());
        Assert.Equal(HealthState.Degraded, report!.State);
        Check(Cache(restarts: 3), Web());
        Assert.Equal(HealthState.Ready, report!.State);
    }

    [Fact]
    public void A_copy_that_Azure_moved_elsewhere_did_not_restart()
    {
        Check(Cache(restarts: 3), Web());
        Check(new ServiceObservation("cache", 1, new() { ["moved"] = 0 }), Web());
        Assert.Equal(HealthState.Ready, report!.State);
    }

    [Fact]
    public void A_new_copy_that_restarted_since_the_last_check_counts()
    {
        Check(Cache(), Web());
        Check(new ServiceObservation("cache", 1, new() { ["new"] = 2 }), Web());
        Assert.Equal(HealthState.Degraded, report!.State);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    public void A_report_that_can_not_be_read_is_no_report(string saved)
    {
        var row = new ApplicationHealth { Target = "shop", CheckedUtc = Minute(1), Report = saved };
        Assert.Equal((HealthReading.Checking, null), ApplicationHealth.Read(row, Release.Id, Minute(0), Minute(1)));
    }

    [Fact]
    public void Another_release_starts_with_a_clean_slate()
    {
        Check(Cache(ready: 0), Web());
        report = report! with { Release = Guid.NewGuid() };
        Check(Cache(ready: 0), Web());
        Assert.Equal(HealthState.Degraded, report!.State);
    }

    [Theory]
    [InlineData(0, 0, 1, HealthReading.Down)]
    // The page must never show an old answer as the current one.
    [InlineData(0, 0, 4, HealthReading.Unknown)]
    // Nothing was checked since the last deployment.
    [InlineData(0, 5, 6, HealthReading.Checking)]
    [InlineData(null, 5, 6, HealthReading.Checking)]
    [InlineData(null, 5, 9, HealthReading.Unknown)]
    public void Only_a_recent_check_of_this_release_counts(int? checkedAt, int deployedAt, int now, HealthReading expected)
    {
        Check(Cache(ready: 0), Web());
        Check(Cache(ready: 0), Web());
        var row = new ApplicationHealth { Target = "shop", CheckedUtc = checkedAt is { } at ? Minute(at) : null, Report = PortalJson.Encode(report!) };
        Assert.Equal(expected, ApplicationHealth.Read(row, Release.Id, Minute(deployedAt), Minute(now)).State);
        Assert.NotEqual(HealthReading.Down, ApplicationHealth.Read(row, Guid.NewGuid(), Minute(deployedAt), Minute(now)).State);
    }

    private void Check(params ServiceObservation[] seen) => report = ApplicationHealthReport.Next(report, Release, seen, Minute(minute++));
    private ServiceHealth Of(string service) => report!.Services.Single(row => row.Service == service);
    private static DateTime Minute(int value) => Start.AddMinutes(value);
    private static ServiceObservation Cache(int ready = 1, string? reason = null, int restarts = 0) => new("cache", ready, new() { ["one"] = restarts }, reason);
    private static ServiceObservation Web(int ready = 2, string? reason = null, string? site = null) => new("web", ready, new() { ["one"] = 0, ["two"] = 0 }, reason, site);
}
