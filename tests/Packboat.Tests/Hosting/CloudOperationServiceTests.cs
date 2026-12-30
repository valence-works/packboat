using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Hosting;

public sealed class CloudOperationServiceTests
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_live_version_is_not_recorded_as_failed_when_the_database_is_away()
    {
        var database = new UnreliableDatabase { Fails = true };
        var provider = new FakeCloudProvider();
        await using var workspace = await CloudWorkspace.CreateAsync(database);
        var definition = Guid.NewGuid();
        var job = workspace.Rollout(CloudOperationStatus.DeployQueued, new(definition, workspace.Environment, "Orders", AzureApplicationAction.Deploy,
            new(Guid.NewGuid(), new(definition, 1), "Orders", null, []), null), DateTime.UtcNow);
        await workspace.SaveAsync(job);
        using var worker = new CloudOperationService(workspace.Scopes, [provider], workspace.Connections,
            new HostingEnvironment { EnvironmentName = Environments.Production }, NullLogger<CloudOperationService>.Instance);
        await worker.StartAsync(Stop);
        await UntilAsync(() => Task.FromResult(database.Failures == 1));
        var row = await ReadAsync();
        Assert.Equal((CloudOperationStatus.DeployQueued, null), (row.Status, row.Error));

        // The claim ends by itself after two minutes.
        await workspace.WithAsync(db => db.CloudOperations.Where(row => row.Id == job.Id).ExecuteUpdateAsync(set => set.SetProperty(row => row.LeaseUntilUtc, DateTime.UtcNow.AddMinutes(-1)), Stop));
        await UntilAsync(async () => (await ReadAsync()).Status == CloudOperationStatus.Succeeded);
        await worker.StopAsync(Stop);
        Assert.Equal(2, provider.Runs);

        Task<CloudOperation> ReadAsync() => workspace.WithAsync(db => db.CloudOperations.AsNoTracking().SingleAsync(row => row.Id == job.Id, Stop));
    }

    [Fact]
    public async Task A_worker_that_takes_over_keeps_the_time_of_the_step_that_goes_on()
    {
        await using var workspace = await CloudWorkspace.CreateAsync();
        var definition = Guid.NewGuid();
        DateTime before = DateTime.UtcNow.AddMinutes(-3), now = DateTime.UtcNow;
        var job = workspace.Rollout(CloudOperationStatus.DeployQueued, new(definition, workspace.Environment, "Orders", AzureApplicationAction.Deploy,
            new(Guid.NewGuid(), new(definition, 1), "Orders", null, []), null), before);
        job.Result = PortalJson.Encode(new AzureApplicationProgress([new("web", AzureServiceState.Starting, null, before)]));
        await workspace.SaveAsync(job);
        List<DateTime?> shown = [];
        var provider = new FakeCloudProvider
        {
            Says = async report =>
            {
                foreach (var state in new[] { AzureServiceState.Starting, AzureServiceState.Healthy })
                {
                    await report(new([new("web", state, null, now)]));
                    var row = await workspace.WithAsync(db => db.CloudOperations.AsNoTracking().SingleAsync(row => row.Id == job.Id, Stop));
                    shown.Add(AzureApplicationState.Progress(row)!.Services[0].SinceUtc);
                }
            }
        };
        using var worker = new CloudOperationService(workspace.Scopes, [provider], workspace.Connections,
            new HostingEnvironment { EnvironmentName = Environments.Production }, NullLogger<CloudOperationService>.Instance);
        await worker.StartAsync(Stop);
        await UntilAsync(() => workspace.WithAsync(db => db.CloudOperations.AnyAsync(row => row.Id == job.Id && row.Status == CloudOperationStatus.Succeeded, Stop)));
        await worker.StopAsync(Stop);
        Assert.Equal([before, now], shown);
    }

    /// <summary>The next person who deploys it chooses again who gets an e-mail.</summary>
    [Fact]
    public async Task A_removal_switches_the_e_mail_off_at_once()
    {
        await using var workspace = await CloudWorkspace.CreateAsync();
        var definition = Guid.NewGuid();
        var job = workspace.Rollout(CloudOperationStatus.DeployQueued, new(definition, workspace.Environment, "Orders", AzureApplicationAction.Remove, null,
            new(Guid.NewGuid(), new(definition, 1), "Orders", null, [])), DateTime.UtcNow);
        await workspace.WithAsync(db =>
        {
            foreach (var target in new[] { job.Target, "other" })
                db.Add(new ApplicationMail { OrganizationId = workspace.Organization, Target = target, Name = "down", Actor = "owner", Email = "ops@example.com" });
            db.Add(job);
            return db.SaveChangesAsync(Stop);
        });
        using var worker = new CloudOperationService(workspace.Scopes, [new FakeCloudProvider()], workspace.Connections,
            new HostingEnvironment { EnvironmentName = Environments.Production }, NullLogger<CloudOperationService>.Instance);
        await worker.StartAsync(Stop);
        await UntilAsync(() => workspace.WithAsync(db => db.CloudOperations.AnyAsync(row => row.Id == job.Id && row.Status == CloudOperationStatus.Succeeded, Stop)));
        await worker.StopAsync(Stop);
        Assert.Equal(["other"], await workspace.WithAsync(db => db.ApplicationMails.Where(row => row.Email != null).Select(row => row.Target).ToArrayAsync(Stop)));
    }

    private static async Task UntilAsync(Func<Task<bool>> done)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Stop);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (!await done()) await Task.Delay(50, limit.Token);
    }

    /// <summary>Refuses to record one success.</summary>
    private sealed class UnreliableDatabase : SaveChangesInterceptor
    {
        public bool Fails { get; set; }
        public int Failures { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (!Fails || !eventData.Context!.ChangeTracker.Entries<CloudOperation>().Any(row => row.State == EntityState.Modified)) return new(result);
            Fails = false;
            Failures++;
            throw new TimeoutException();
        }
    }
}
