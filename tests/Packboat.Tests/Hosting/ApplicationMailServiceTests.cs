using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Hosting;

/// <summary>When the worker changes the e-mail rule of an application in the cloud.</summary>
public sealed class ApplicationMailServiceTests : IAsyncLifetime
{
    private const string Name = "shop-down", Address = "https://shop.calm-sea.example/";
    private readonly Clock clock = new();
    private readonly FakeCloudProvider azure = new();
    private readonly Guid definition = Guid.NewGuid();
    private CloudWorkspace workspace = null!;
    private static CancellationToken Stop => TestContext.Current.CancellationToken;
    private string Target => AzureApplication.Target(workspace.Organization, workspace.Environment, definition);

    [Fact]
    public async Task A_rule_follows_the_choice_and_every_deployment()
    {
        var first = await DeployAsync(null);
        await ChooseAsync("ops@example.com");
        await SettleAsync();
        Assert.Equal(("ops@example.com", Address, "Shop in Staging", first.Id), Rule());
        await SettleAsync();
        Assert.Equal(1, azure.Runs);
        var second = await DeployAsync(first);
        await ChooseAsync("team@example.com");
        await SettleAsync();
        Assert.Equal(("team@example.com", Address, "Shop in Staging", second.Id), Rule());
        await ChooseAsync(null);
        await SettleAsync();
        Assert.Empty(azure.Mails);
        Assert.Null(await RowAsync());
    }

    /// <summary>Otherwise Azure says that an application is down which somebody removed on purpose.</summary>
    [Fact]
    public async Task Nothing_stays_behind_when_the_application_goes()
    {
        var release = await DeployAsync(null);
        await ChooseAsync("ops@example.com");
        await SettleAsync();
        await SaveAsync(AzureApplicationAction.Remove, null, release, null);
        await SettleAsync();
        Assert.Empty(azure.Mails);
        Assert.Null(await RowAsync());
    }

    [Fact]
    public async Task An_application_without_a_public_address_has_no_rule_until_it_gets_one()
    {
        var open = await DeployAsync(null);
        await ChooseAsync("ops@example.com");
        await SettleAsync();
        var closed = await DeployAsync(open, address: null);
        await SettleAsync();
        await SettleAsync();
        Assert.Equal((0, 2, "ops@example.com"), (azure.Mails.Count, azure.Runs, (await RowAsync())!.Email));
        await DeployAsync(closed);
        await SettleAsync();
        Assert.Single(azure.Mails);
    }

    [Fact]
    public async Task A_change_that_failed_is_tried_again_after_a_minute()
    {
        await DeployAsync(null);
        await ChooseAsync("ops@example.com");
        azure.Mailing = () => throw new CloudOperationException("Azure is busy.");
        await SettleAsync();
        Assert.Equal("Azure is busy.", (await RowAsync())!.Error);
        azure.Mailing = null;
        await SettleAsync();
        Assert.Empty(azure.Mails);
        clock.Now += TimeSpan.FromMinutes(1);
        await SettleAsync();
        Assert.Single(azure.Mails);
        Assert.Null((await RowAsync())!.Error);
    }

    [Fact]
    public async Task A_choice_made_during_a_change_wins()
    {
        await DeployAsync(null);
        await ChooseAsync(null);
        azure.Mailing = () => ChooseAsync("late@example.com");
        await SettleAsync();
        azure.Mailing = null;
        await SettleAsync();
        Assert.Equal("late@example.com", azure.Mails[Name].Email);
    }

    [Fact]
    public async Task A_worker_that_stopped_halfway_is_continued_by_another()
    {
        await DeployAsync(null);
        await ChooseAsync("ops@example.com");
        await SettleAsync();
        // This one had begun to switch it off when somebody wanted it back.
        await workspace.WithAsync(db => db.ApplicationMails.ExecuteUpdateAsync(set => set.SetProperty(row => row.StartedUtc, clock.Now.UtcDateTime).SetProperty(row => row.Applied, (string?)null), Stop));
        azure.Mails.Clear();
        await SettleAsync();
        Assert.Empty(azure.Mails);
        clock.Now += TimeSpan.FromMinutes(1);
        await SettleAsync();
        Assert.Single(azure.Mails);
    }

    /// <summary>Azure sends nothing until somebody enters the code that it sent to a new address.</summary>
    [Fact]
    public async Task The_worker_asks_every_minute_until_the_address_is_confirmed()
    {
        await DeployAsync(null);
        await ChooseAsync("ops@example.com");
        azure.Confirmed = false;
        var worker = Worker();
        await Task.WhenAll(await worker.SettleAsync(Stop));
        await Task.WhenAll(await worker.SettleAsync(Stop));
        Assert.Equal((1, false), (azure.Runs, (await RowAsync())!.Confirmed));
        azure.Confirmed = true;
        clock.Now += TimeSpan.FromMinutes(1);
        // The panel keeps saying what it waits for meanwhile.
        azure.Mailing = async () => Assert.Equal((false, true), ((await RowAsync())!.Confirmed, (await RowAsync())!.Rule is not null));
        await Task.WhenAll(await worker.SettleAsync(Stop));
        clock.Now += TimeSpan.FromMinutes(1);
        await Task.WhenAll(await worker.SettleAsync(Stop));
        Assert.Equal((2, true, null), (azure.Runs, (await RowAsync())!.Confirmed, (await RowAsync())!.Error));
    }

    /// <summary>Somebody may have confirmed the address meanwhile, so "nothing is sent" can be wrong.</summary>
    [Fact]
    public async Task When_Azure_stops_telling_the_worker_does_not_keep_the_old_answer()
    {
        await DeployAsync(null);
        await ChooseAsync("ops@example.com");
        azure.Confirmed = false;
        var worker = Worker();
        await Task.WhenAll(await worker.SettleAsync(Stop));
        azure.Confirmed = null;
        foreach (var (minutes, runs) in new[] { (1, 2), (1, 2), (9, 3) })
        {
            clock.Now += TimeSpan.FromMinutes(minutes);
            await Task.WhenAll(await worker.SettleAsync(Stop));
            Assert.Equal((runs, null), (azure.Runs, (await RowAsync())!.Confirmed));
        }
    }

    [Fact]
    public async Task Switching_off_does_not_wait_for_a_deployment()
    {
        var release = await DeployAsync(null);
        await ChooseAsync("ops@example.com");
        await SettleAsync();
        var next = workspace.Rollout(CloudOperationStatus.DeployQueued, new(definition, workspace.Environment, "Shop", AzureApplicationAction.Deploy, release with { Id = Guid.NewGuid() }, release), clock.Now.UtcDateTime);
        await workspace.SaveAsync(next);
        await ChooseAsync("team@example.com");
        await SettleAsync();
        Assert.Equal("ops@example.com", azure.Mails[Name].Email);
        await ChooseAsync(null);
        await SettleAsync();
        Assert.Empty(azure.Mails);
    }

    [Fact]
    public async Task An_application_that_can_not_be_read_does_not_stop_the_others()
    {
        await workspace.WithAsync(db =>
        {
            var target = AzureApplication.Target(workspace.Organization, workspace.Environment, Guid.Empty);
            db.Add(new ApplicationMail { OrganizationId = workspace.Organization, Target = target, Name = "a-down", Actor = "owner", Email = "ops@example.com" });
            var broken = workspace.Rollout(CloudOperationStatus.Succeeded, new(Guid.Empty, workspace.Environment, "Broken", AzureApplicationAction.Deploy,
                new(Guid.NewGuid(), new(Guid.Empty, 1), "Broken", null, []), null), clock.Now.UtcDateTime);
            broken.Result = "{";
            db.Add(broken);
            return db.SaveChangesAsync(Stop);
        });
        await DeployAsync(null);
        await ChooseAsync("ops@example.com");
        await SettleAsync();
        Assert.Equal([Name], azure.Mails.Keys);
    }

    private (string, string, string, Guid) Rule() => (azure.Mails[Name].Email, azure.Mails[Name].Address, azure.Mails[Name].Application, azure.Mails[Name].Release);
    private ApplicationMailService Worker() => new(workspace.Scopes, [azure], workspace.Connections, clock, NullLogger<ApplicationMailService>.Instance);
    private async Task SettleAsync() => await Task.WhenAll(await Worker().SettleAsync(Stop));
    private Task<ApplicationMail?> RowAsync() => workspace.WithAsync(db => db.ApplicationMails.AsNoTracking().SingleOrDefaultAsync(Stop));

    private Task ChooseAsync(string? email) => workspace.WithAsync(async db =>
    {
        clock.Now += TimeSpan.FromSeconds(1);
        if (await db.ApplicationMails.SingleOrDefaultAsync(row => row.Target == Target, Stop) is not { } row) db.Add(row = new() { OrganizationId = workspace.Organization, Target = Target, Name = Name, Actor = "owner" });
        (row.Email, row.ChangedUtc) = (email, clock.Now.UtcDateTime);
        return await db.SaveChangesAsync(Stop);
    });

    private async Task<AzureRelease> DeployAsync(AzureRelease? before, string? address = Address)
    {
        var release = new AzureRelease(Guid.NewGuid(), new(definition, 1), "Shop", null, [AzureApplicationTests.Service("web", isPublic: address is not null)]);
        await SaveAsync(AzureApplicationAction.Deploy, release, before, address);
        return release;
    }

    private Task SaveAsync(AzureApplicationAction action, AzureRelease? release, AzureRelease? before, string? address)
    {
        clock.Now += TimeSpan.FromSeconds(1);
        var row = workspace.Rollout(CloudOperationStatus.Succeeded, new(definition, workspace.Environment, "Shop", action, release, before), clock.Now.UtcDateTime);
        row.Result = PortalJson.Encode(new AzureApplicationProgress([], address));
        return workspace.SaveAsync(row);
    }

    public async ValueTask InitializeAsync()
    {
        workspace = await CloudWorkspace.CreateAsync();
        await workspace.WithAsync(db =>
        {
            db.Add(new ServiceEnvironment { Id = workspace.Environment, OrganizationId = workspace.Organization, Name = "Staging", NameKey = "staging", ExecutionTargetId = AzureEnvironment.TargetId(workspace.Environment) });
            return db.SaveChangesAsync(Stop);
        });
    }
    public ValueTask DisposeAsync() => workspace.DisposeAsync();
}
