using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Client;
using Packboat.Tests.Support;

namespace Packboat.Tests.Api;

public sealed class CreatingTests : ApiTests
{
    private const string Changes = "/api/v1/infrastructure-changes";
    private static readonly SaveAzureConnection Login = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "shop-apps", "secret", "azure");
    private readonly FakeCloudProvider cloud = new();

    public CreatingTests(PortalHost portal) : base(portal)
    {
        portal.Services.GetRequiredService<IConfiguration>()["Workspace:CredentialKey"] = Convert.ToBase64String(new byte[32]);
        (portal.Azure.Fails, portal.Azure.Secret, portal.Azure.Roles) = (null, "secret", [SimulatedAzureLogin.Contributor, SimulatedAzureLogin.AccessAdministrator]);
    }

    private async Task<HttpClient> ManagerAsync()
    {
        var http = await KeyAsync("manager", [Permission.InfrastructureRead, Permission.InfrastructureManage]);
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsJsonAsync("/api/v1/azure-connections", Login, Stop)).StatusCode);
        return http;
    }

    private static Task<HttpResponseMessage> CreateAsync(HttpClient http, CreateEnvironment environment) => http.PostAsJsonAsync("/api/v1/environments", environment, Stop);
    private static Task<HttpResponseMessage> CreateAsync(HttpClient http, CreateRegistry registry) => http.PostAsJsonAsync("/api/v1/azure-registries", registry, Stop);

    private static async Task<InfrastructureChange> ReadAsync(HttpResponseMessage answer, HttpStatusCode status = HttpStatusCode.Accepted)
    {
        Assert.True(answer.StatusCode == status, await answer.Content.ReadAsStringAsync(Stop));
        return (await answer.Content.ReadFromJsonAsync<InfrastructureChange>(Stop))!;
    }

    /// <summary>The worker of this Packboat, with a cloud that does what the test says.</summary>
    private async Task<T> WorkAsync<T>(Func<Task<T>> action)
    {
        // A worker does the work of every organization, so also what the tests before this one left behind.
        await InDatabaseAsync(db => db.CloudOperations.Where(row => row.OrganizationId != Acme.Id).ExecuteDeleteAsync(Stop));
        using var worker = new CloudOperationService(Portal.Services.GetRequiredService<IServiceScopeFactory>(), [cloud], Portal.Services.GetRequiredService<CloudConnections>(),
            Portal.Services.GetRequiredService<IHostEnvironment>(), NullLogger<CloudOperationService>.Instance);
        await worker.StartAsync(Stop);
        try { return await action(); }
        finally { await worker.StopAsync(Stop); }
    }

    // What the worker would do, without waiting for it.
    private Task SetAsync(Guid change, CloudOperationStatus status, object? result = null, string? error = null) => InDatabaseAsync(db => db.CloudOperations.Where(row => row.Id == change).ExecuteUpdateAsync(set => set
        .SetProperty(row => row.Status, status).SetProperty(row => row.Error, error).SetProperty(row => row.Result, result == null ? null : PortalJson.Encode(result))
        .SetProperty(row => row.ActiveTarget, row => status == CloudOperationStatus.Failed || status == CloudOperationStatus.Succeeded ? null : row.ActiveTarget)
        .SetProperty(row => row.CompletedUtc, row => status == CloudOperationStatus.Failed || status == CloudOperationStatus.Succeeded ? DateTime.UtcNow : null), Stop));

    [Fact]
    public async Task A_script_creates_an_environment_with_a_yes_in_advance_and_adds_a_database_server_later()
    {
        using var http = await ManagerAsync();
        var packboat = new PackboatClient(new Connection(http) { Pause = TimeSpan.FromMilliseconds(20) });
        await WorkAsync(async () =>
        {
            var wanted = new CreateEnvironment("production", "azure", "Live", Approve: true);
            var made = await packboat.Environments.CreateAsync(wanted, Stop).OrThrow();
            Assert.Equal((InfrastructureKind.Environment, "production", "Live", "azure", InfrastructureStatus.Succeeded, "manager (key)"), (made.Kind, made.Name, made.Title, made.Connection, made.Status, made.RequestedBy));
            Assert.Equal([new DeploymentEnvironment("production", "Live", "calm-sea.example", true)], await packboat.Environments.ListAsync(Stop).OrThrow());
            // The worker used what the API saved.
            Assert.Equal(("shop-apps", "secret"), (cloud.Creators[0].Scope.Group, new AzureCloudAuthentication(null!).PulumiEnvironment(cloud.Creators[0])["ARM_CLIENT_SECRET"]));

            Assert.Equal(made.Id, (await packboat.Environments.CreateAsync(wanted, Stop).OrThrow()).Id);
            var second = await packboat.Environments.CreateAsync(wanted with { Postgres = true }, Stop).OrThrow();
            Assert.NotEqual(made.Id, second.Id);
            // Leaving it out doesn't take it away.
            Assert.Equal(second.Id, (await packboat.Environments.CreateAsync(wanted, Stop).OrThrow()).Id);
            Assert.Equal(2, cloud.Creators.Count);
            return true;
        });
    }

    [Fact]
    public async Task Without_a_yes_a_plan_waits_and_shows_what_Azure_creates()
    {
        using var http = await ManagerAsync();
        var packboat = new PackboatClient(new Connection(http) { Pause = TimeSpan.FromMilliseconds(20) });
        await WorkAsync(async () =>
        {
            var plan = await packboat.Registries.CreateInAzureAsync(new("images", "azure", AzureName: "acmeimages"), Stop).OrThrow();
            Assert.Equal(InfrastructureStatus.Waiting, plan.Status);
            Assert.Equal([new CloudResource("Container registry", "acmeimages")], plan.Creates);
            Assert.Empty(cloud.Creators);
            Assert.Empty(await packboat.Registries.ListAsync(Stop).OrThrow());

            Assert.Equal(InfrastructureStatus.Succeeded, (await packboat.Infrastructure.ApproveAsync(plan.Id, Stop).OrThrow()).Status);
            Assert.Equal([new Packboat.Client.Registry("images", "images", "acmeimages.azurecr.io", "azure")], await packboat.Registries.ListAsync(Stop).OrThrow());
            Assert.Equal(plan.Id, (await packboat.Registries.CreateInAzureAsync(new("images", "azure"), Stop).OrThrow()).Id);
            Assert.Equal("not-waiting", await packboat.Infrastructure.ApproveAsync(plan.Id, Stop).Match(_ => "", error => error.Code));
            return true;
        });
    }

    [Fact]
    public async Task A_failure_says_why_and_asking_again_goes_on()
    {
        using var http = await ManagerAsync();
        var packboat = new PackboatClient(new Connection(http) { Pause = TimeSpan.FromMilliseconds(20) });
        cloud.Refuses = "This name is taken in Azure.";
        await WorkAsync(async () =>
        {
            var wanted = new CreateRegistry("images", "azure", "Our images", "taken", true);
            Assert.Equal(new Error("creation-failed", "This name is taken in Azure."), await packboat.Registries.CreateInAzureAsync(wanted, Stop).Match(_ => null!, error => error));
            cloud.Refuses = null;
            var made = await packboat.Registries.CreateInAzureAsync(wanted with { AzureName = null, Title = null }, Stop).OrThrow();
            Assert.Equal("Our images", made.Title);
            var other = await packboat.Registries.CreateInAzureAsync(new("more-images", "azure", Approve: true), Stop).OrThrow();
            Assert.Equal(["more-images", "images"], (await packboat.Infrastructure.ListAsync(Stop).OrThrow()).Where(row => row.Status == InfrastructureStatus.Succeeded).Select(row => row.Name));
            Assert.Matches("^moreimages[0-9a-f]{8}[.]azurecr[.]io$", (await packboat.Registries.ListAsync(Stop).OrThrow()).Single(row => row.Name == "more-images").Address);
            return other;
        });
    }

    [Fact]
    public async Task A_yes_in_advance_is_no_yes_to_a_database_server_that_somebody_else_asked_for()
    {
        using var http = await ManagerAsync();
        var plan = await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure", Postgres: true)));
        await SetAsync(plan.Id, CloudOperationStatus.ReadyToApply, new CloudPreview(new Dictionary<string, int>(), []));
        await RefusedAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure", Approve: true)), HttpStatusCode.Conflict, "other-plan");
        Assert.Equal(InfrastructureStatus.Waiting, (await http.GetFromJsonAsync<InfrastructureChange>($"{Changes}/{plan.Id}", Stop))!.Status);
        Assert.Equal(InfrastructureStatus.Creating, (await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure", Postgres: true, Approve: true)))).Status);
        // Now it is approved, so the shorter request only follows it.
        Assert.Equal(plan.Id, (await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure", Approve: true)))).Id);
    }

    [Fact]
    public async Task An_environment_from_before_short_names_gets_the_name_of_the_request()
    {
        using var http = await ManagerAsync();
        var asked = await ReadAsync(await CreateAsync(http, new CreateEnvironment("live", "azure", "Live")));
        // An older portal gave none.
        await InDatabaseAsync(db => db.ShortNames.Where(row => row.OrganizationId == Acme.Id && row.Kind == NamedKind.Environment).ExecuteDeleteAsync(Stop));
        var joined = await ReadAsync(await CreateAsync(http, new CreateEnvironment("production", "azure", "Live")));
        Assert.Equal((asked.Id, "production"), (joined.Id, joined.Name));
        Assert.Equal(asked.Id, (await ReadAsync(await CreateAsync(http, new CreateEnvironment("production", "azure", "Live")))).Id);
    }

    [Fact]
    public async Task What_comes_with_only_a_title_is_new_and_gets_a_short_name()
    {
        await EnvironmentAsync("West Europe");
        using var http = await PersonAsync((await MemberAsync("Olivia", "owner")).Subject);
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsJsonAsync("/api/v1/azure-connections", Login, Stop)).StatusCode);
        var staging = await ReadAsync(await CreateAsync(http, new CreateEnvironment(null, "azure", " West  europe! ")));
        Assert.Equal(("west-europe-2", "West  europe!", "Olivia"), (staging.Name, staging.Title, staging.RequestedBy));
        await RefusedAsync(await CreateAsync(http, new CreateEnvironment(null, "azure", "West Europe")), HttpStatusCode.Conflict, "title-taken");
        await RefusedAsync(await CreateAsync(http, new CreateEnvironment(null, "azure", "West  Europe!")), HttpStatusCode.Conflict, "title-taken");
        await RefusedAsync(await CreateAsync(http, new CreateEnvironment(null, "azure", "line\nbreak")), HttpStatusCode.BadRequest, "invalid-title");
        await RefusedAsync(await CreateAsync(http, new CreateEnvironment(null, "azure")), HttpStatusCode.BadRequest, "invalid-name");
        Assert.Equal("our-images", (await ReadAsync(await CreateAsync(http, new CreateRegistry(null, "azure", "Our images", "ouracmeimages")))).Name);
    }

    [Fact]
    public async Task Asking_twice_gives_the_same_change_and_a_yes_can_come_later()
    {
        using var http = await ManagerAsync();
        var wanted = new CreateEnvironment("demo", "azure");
        var first = await ReadAsync(await CreateAsync(http, wanted));
        Assert.Equal((InfrastructureStatus.Planning, "demo", "demo"), (first.Status, first.Name, first.Title));
        Assert.Equal(first.Id, (await ReadAsync(await CreateAsync(http, wanted))).Id);
        await RefusedAsync(await CreateAsync(http, wanted with { Approve = true }), HttpStatusCode.Conflict, "busy");
        await RefusedAsync(await CreateAsync(http, wanted with { Postgres = true }), HttpStatusCode.Conflict, "busy");
        await RefusedAsync(await CreateAsync(http, new CreateEnvironment("other", "azure", "Demo")), HttpStatusCode.Conflict, "title-taken");

        await SetAsync(first.Id, CloudOperationStatus.ReadyToApply, new CloudPreview(new Dictionary<string, int>(), [new("Virtual network", "pb-demo")]));
        Assert.Equal([new CloudResource("Virtual network", "pb-demo")], (await http.GetFromJsonAsync<InfrastructureChange>($"{Changes}/{first.Id}", Stop))!.Creates);
        var approved = await ReadAsync(await CreateAsync(http, wanted with { Approve = true }));
        Assert.Equal((first.Id, InfrastructureStatus.Creating), (approved.Id, approved.Status));
    }

    [Fact]
    public async Task A_name_is_free_again_after_a_no_or_after_giving_up()
    {
        using var http = await ManagerAsync();
        var plan = await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure", "First")));
        await RefusedAsync(await http.PostAsync($"{Changes}/{plan.Id}/discard", null, Stop), HttpStatusCode.Conflict, "not-waiting");
        await SetAsync(plan.Id, CloudOperationStatus.ReadyToApply);
        Assert.Equal(InfrastructureStatus.Discarded, (await ReadAsync(await http.PostAsync($"{Changes}/{plan.Id}/discard", null, Stop), HttpStatusCode.OK)).Status);

        var second = await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure", "Second")));
        Assert.Equal("Second", second.Title);
        await SetAsync(second.Id, CloudOperationStatus.Failed, error: "It stopped.");
        var retried = await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure")));
        Assert.Equal("Second", retried.Title);
        await SetAsync(retried.Id, CloudOperationStatus.Failed, error: "It stopped.");
        await RefusedAsync(await http.PostAsync($"{Changes}/{second.Id}/discard", null, Stop), HttpStatusCode.Conflict, "changed");
        Assert.Equal(InfrastructureStatus.Discarded, (await ReadAsync(await http.PostAsync($"{Changes}/{retried.Id}/discard", null, Stop), HttpStatusCode.OK)).Status);
        Assert.Equal("Third", (await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure", "Third")))).Title);
        // And now nothing needs the connection but this one.
        await RefusedAsync(await http.DeleteAsync("/api/v1/azure-connections/azure", Stop), HttpStatusCode.Conflict, "in-use");
    }

    [Fact]
    public async Task A_registry_does_not_take_a_name_that_another_one_got_a_moment_ago()
    {
        using var http = await ManagerAsync();
        var first = await ReadAsync(await CreateAsync(http, new CreateRegistry("images", "azure", AzureName: "acmefirst")));
        // The second one looked before the first was saved.
        await using var scope = Portal.Services.CreateAsyncScope();
        var connection = await InDatabaseAsync(db => db.CloudConnections.Where(row => row.OrganizationId == Acme.Id).Select(row => row.Id).SingleAsync(Stop));
        var (operation, refusal) = await scope.ServiceProvider.GetRequiredService<CloudRequests>().CreateRegistryAsync(Acme.Id, connection, "Other", "acmesecond", new("somebody", false, "images"), Stop);
        Assert.Equal((null, "busy"), (operation, refusal?.Code));
        Assert.Equal(first.Id, await InDatabaseAsync(db => db.ShortNames.Where(row => row.OrganizationId == Acme.Id && row.Kind == NamedKind.Registry && row.Name == "images").Select(row => row.TargetId).SingleAsync(Stop)));
    }

    /// <summary>Does something in the organization while a request is on its way.</summary>
    private async Task<HttpResponseMessage> DuringAsync(Func<Task<HttpResponseMessage>> request, Func<PortalDb, Task> change)
    {
        await using var scope = Portal.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        await using var transaction = await db.Database.BeginTransactionAsync(Stop);
        await Rights.LockAsync(db, Acme.Id, Stop);
        var answer = Task.Run(request, Stop);
        await Task.Delay(TimeSpan.FromSeconds(1), Stop);
        Assert.False(answer.IsCompleted);
        await change(db);
        await transaction.CommitAsync(Stop);
        return await answer;
    }

    [Fact]
    public async Task Nothing_starts_with_a_connection_that_somebody_removes_at_the_same_moment()
    {
        using var http = await ManagerAsync();
        Task RemoveAsync(PortalDb db) => db.CloudConnections.Where(row => row.OrganizationId == Acme.Id).ExecuteDeleteAsync(Stop);
        await RefusedAsync(await DuringAsync(() => CreateAsync(http, new CreateEnvironment("demo", "azure")), RemoveAsync), HttpStatusCode.NotFound, "unknown-change");
        Assert.False(await InDatabaseAsync(db => db.CloudOperations.AnyAsync(row => row.OrganizationId == Acme.Id, Stop)));
        Assert.False(await InDatabaseAsync(db => db.ShortNames.AnyAsync(row => row.OrganizationId == Acme.Id && row.Kind == NamedKind.Environment, Stop)));
    }

    [Fact]
    public async Task A_connection_stays_when_somebody_asks_for_something_with_it_at_the_same_moment()
    {
        using var http = await ManagerAsync();
        var plan = await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure")));
        await SetAsync(plan.Id, CloudOperationStatus.Discarded);
        await RefusedAsync(await DuringAsync(() => http.DeleteAsync("/api/v1/azure-connections/azure", Stop),
            db => db.CloudOperations.Where(row => row.Id == plan.Id).ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, CloudOperationStatus.PreviewQueued), Stop)), HttpStatusCode.Conflict, "in-use");
    }

    [Fact]
    public async Task Asking_again_is_refused_when_somebody_gives_up_at_the_same_moment()
    {
        using var http = await ManagerAsync();
        var failed = await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure")));
        await SetAsync(failed.Id, CloudOperationStatus.Failed, error: "It stopped.");
        await RefusedAsync(await DuringAsync(() => CreateAsync(http, new CreateEnvironment("demo", "azure")), async db =>
        {
            await db.CloudOperations.Where(row => row.Id == failed.Id).ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, CloudOperationStatus.Discarded), Stop);
            await db.ShortNames.Where(row => row.OrganizationId == Acme.Id && row.Kind == NamedKind.Environment).ExecuteDeleteAsync(Stop);
        }), HttpStatusCode.Conflict, "changed");
        // The next one starts from the beginning, and has its name.
        Assert.Equal("demo", (await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure")))).Name);
    }

    [Fact]
    public async Task A_registry_that_failed_keeps_its_place_in_Azure_until_somebody_gives_up()
    {
        using var http = await ManagerAsync();
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsJsonAsync("/api/v1/azure-connections", Login with { ResourceGroup = "other-apps", Name = "other" }, Stop)).StatusCode);
        var failed = await ReadAsync(await CreateAsync(http, new CreateRegistry("images", "azure", AzureName: "acmepartly")));
        await SetAsync(failed.Id, CloudOperationStatus.Failed, error: "It stopped.");
        await RefusedAsync(await CreateAsync(http, new CreateRegistry("images", "azure", AzureName: "acmeelsewhere")), HttpStatusCode.Conflict, "name-taken");
        await RefusedAsync(await CreateAsync(http, new CreateRegistry("images", "other")), HttpStatusCode.Conflict, "other-connection");
        await RefusedAsync(await http.DeleteAsync("/api/v1/azure-connections/azure", Stop), HttpStatusCode.Conflict, "in-use");

        // Asking for the same goes on with the same.
        var again = await ReadAsync(await CreateAsync(http, new CreateRegistry("images", "azure")));
        Assert.Equal(1, await InDatabaseAsync(db => db.CloudOperations.Where(row => row.Id == failed.Id || row.Id == again.Id).Select(row => row.Target).Distinct().CountAsync(Stop)));

        // A no to that plan is no reason to forget what failed.
        await SetAsync(again.Id, CloudOperationStatus.ReadyToApply);
        await ReadAsync(await http.PostAsync($"{Changes}/{again.Id}/discard", null, Stop), HttpStatusCode.OK);
        await RefusedAsync(await CreateAsync(http, new CreateRegistry("images", "other")), HttpStatusCode.Conflict, "other-connection");
        await ReadAsync(await http.PostAsync($"{Changes}/{failed.Id}/discard", null, Stop), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync("/api/v1/azure-connections/azure", Stop)).StatusCode);
        await ReadAsync(await CreateAsync(http, new CreateRegistry("images", "other", AzureName: "acmeelsewhere")));
    }

    [Fact]
    public async Task Spaces_around_the_name_in_Azure_make_no_other_registry()
    {
        using var http = await ManagerAsync();
        var first = await ReadAsync(await CreateAsync(http, new CreateRegistry("images", "azure", AzureName: " acmespaces ")));
        Assert.Equal(first.Id, (await ReadAsync(await CreateAsync(http, new CreateRegistry("images", "azure", AzureName: " acmespaces ")))).Id);
    }

    [Fact]
    public async Task A_failed_registry_frees_its_name_when_another_one_goes_on_in_its_place()
    {
        using var http = await ManagerAsync();
        var failed = await ReadAsync(await CreateAsync(http, new CreateRegistry("images", "azure", AzureName: "acmetwice")));
        await SetAsync(failed.Id, CloudOperationStatus.Failed, error: "It stopped.");
        await ReadAsync(await CreateAsync(http, new CreateRegistry("company", "azure", AzureName: "acmetwice")));
        await ReadAsync(await CreateAsync(http, new CreateRegistry("images", "azure", AzureName: "acmethird")));
    }

    [Fact]
    public async Task Giving_up_on_a_registry_frees_every_name_that_was_tried_for_it()
    {
        using var http = await ManagerAsync();
        var images = await ReadAsync(await CreateAsync(http, new CreateRegistry("images", "azure", AzureName: "acmeimages")));
        await SetAsync(images.Id, CloudOperationStatus.Failed, error: "It stopped.");
        var company = await ReadAsync(await CreateAsync(http, new CreateRegistry("company", "azure", AzureName: "acmeimages")));
        await SetAsync(company.Id, CloudOperationStatus.Failed, error: "It stopped.");
        await ReadAsync(await http.PostAsync($"{Changes}/{company.Id}/discard", null, Stop), HttpStatusCode.OK);
        Assert.Equal(InfrastructureStatus.Discarded, (await http.GetFromJsonAsync<InfrastructureChange>($"{Changes}/{images.Id}", Stop))!.Status);
        Assert.Equal(InfrastructureStatus.Planning, (await ReadAsync(await CreateAsync(http, new CreateRegistry("images", "azure", AzureName: "acmeother", Approve: true)))).Status);
        Assert.Equal(InfrastructureStatus.Planning, (await ReadAsync(await CreateAsync(http, new CreateRegistry("company", "azure", AzureName: "acmeimages", Approve: true)))).Status);
    }

    [Fact]
    public async Task A_database_server_that_Azure_started_on_stays_with_its_title()
    {
        using var http = await ManagerAsync();
        var failed = await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure", Postgres: true)));
        await SetAsync(failed.Id, CloudOperationStatus.Failed, new CloudPreview(new Dictionary<string, int>()), "It stopped.");
        await ReadAsync(await http.PostAsync($"{Changes}/{failed.Id}/discard", null, Stop), HttpStatusCode.OK);
        await RefusedAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure")), HttpStatusCode.Conflict, "postgres-started");
        await ReadAsync(await CreateAsync(http, new CreateEnvironment("demo", "azure", "Another")));
    }

    [Fact]
    public async Task What_exists_is_not_created_again_or_moved()
    {
        await EnvironmentAsync("Portal made");
        using var http = await ManagerAsync();
        await RefusedAsync(await CreateAsync(http, new CreateEnvironment("portal-made", "azure")), HttpStatusCode.Conflict, "other-connection");
        await RefusedAsync(await CreateAsync(http, new CreateEnvironment("other", "azure", "Portal made")), HttpStatusCode.Conflict, "title-taken");
        Assert.Equal(InfrastructureStatus.Succeeded, (await ReadAsync(await CreateAsync(http, new CreateEnvironment("portal-made", "test")), HttpStatusCode.OK)).Status);
        // It is older than databases in Azure.
        await RefusedAsync(await CreateAsync(http, new CreateEnvironment("portal-made", "test", Postgres: true)), HttpStatusCode.Conflict, "too-old");

        await Portal.SaveAsync(new WorkspaceResource { OrganizationId = Acme.Id, Id = Guid.NewGuid(), Kind = ResourceKind.Registry, Name = "GitHub", NameKey = "GITHUB", Address = "ghcr.io" });
        await RefusedAsync(await CreateAsync(http, new CreateRegistry("github", "azure")), HttpStatusCode.Conflict, "name-taken");
        await RefusedAsync(await CreateAsync(http, new CreateRegistry("images", "azure", "GitHub")), HttpStatusCode.Conflict, "title-taken");
        await RefusedAsync(await CreateAsync(http, new CreateRegistry("images", "azure", AzureName: "Not-valid")), HttpStatusCode.BadRequest, "invalid-registry");
        await RefusedAsync(await CreateAsync(http, new CreateRegistry("Images", "azure")), HttpStatusCode.BadRequest, "invalid-name");
        await RefusedAsync(await CreateAsync(http, new CreateRegistry("images", "nowhere")), HttpStatusCode.NotFound, "unknown-connection");
    }

    [Fact]
    public async Task A_key_sees_only_what_it_reaches()
    {
        await EnvironmentAsync("Demo");
        using var http = await ManagerAsync();
        await ReadAsync(await CreateAsync(http, new CreateEnvironment("production", "azure")));
        var registry = await ReadAsync(await CreateAsync(http, new CreateRegistry("images", "azure")));
        Assert.Equal(3, (await http.GetFromJsonAsync<InfrastructureChange[]>(Changes, Stop))!.Length);

        using var limited = await KeyAsync("limited", [Permission.InfrastructureRead], environments: ["demo"]);
        Assert.Equal(["images", "demo"], (await limited.GetFromJsonAsync<InfrastructureChange[]>(Changes, Stop))!.Select(row => row.Name));
        using var stranger = await KeyAsync("stranger", [Permission.InfrastructureRead, Permission.InfrastructureManage], organization: Contoso);
        Assert.Empty((await stranger.GetFromJsonAsync<InfrastructureChange[]>(Changes, Stop))!);
        await RefusedAsync(await stranger.PostAsync($"{Changes}/{registry.Id}/approve", null, Stop), HttpStatusCode.NotFound, "unknown-change");
    }
}
