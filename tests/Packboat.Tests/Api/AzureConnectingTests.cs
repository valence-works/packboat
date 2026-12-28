using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;

namespace Packboat.Tests.Api;

public sealed class AzureConnectingTests : ApiTests
{
    private const string Address = "/api/v1/azure-connections";
    private static readonly SaveAzureConnection Login = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "shop-apps", "secret", Title: "Shop");

    public AzureConnectingTests(PortalHost portal) : base(portal)
    {
        portal.Services.GetRequiredService<IConfiguration>()["Workspace:CredentialKey"] = Convert.ToBase64String(new byte[32]);
        (portal.Azure.Fails, portal.Azure.Secret, portal.Azure.Roles) = (null, "secret", [SimulatedAzureLogin.Contributor, SimulatedAzureLogin.AccessAdministrator]);
    }

    private Task<HttpClient> ManagerAsync() => KeyAsync("manager", [Permission.InfrastructureRead, Permission.InfrastructureManage]);
    private static Task<HttpResponseMessage> SaveAsync(HttpClient http, SaveAzureConnection login) => http.PostAsJsonAsync(Address, login, Stop);

    [Fact]
    public async Task A_connection_works_without_a_restart_and_a_new_secret_replaces_the_old_one()
    {
        using var http = await ManagerAsync();
        var answer = await SaveAsync(http, Login);
        Assert.Equal(HttpStatusCode.Created, answer.StatusCode);
        var saved = (await answer.Content.ReadFromJsonAsync<AzureConnection>(Stop))!;
        Assert.Equal(new AzureConnection("shop", "Shop", Login.Tenant, Login.Subscription, Login.Client, "shop-apps", "northeurope", FromServer: false), saved);
        Assert.DoesNotContain("secret", await answer.Content.ReadAsStringAsync(Stop));
        Assert.Equal([saved], (await http.GetFromJsonAsync<AzureConnection[]>(Address, Stop))!);

        var first = await ConnectionAsync();
        Assert.Equal((SimulatedAzureLogin.Principal, "secret"), (first.AzureScope().PublisherPrincipalId, Secret(first)));
        Portal.Azure.Secret = "renewed";
        await RefusedAsync(await SaveAsync(http, Login), HttpStatusCode.Conflict, "azure-refused");
        Assert.Equal("secret", Secret(await ConnectionAsync()));
        Assert.Equal(HttpStatusCode.OK, (await SaveAsync(http, Login with { Secret = "renewed", ResourceGroup = "Shop-Apps", Title = null })).StatusCode);
        var second = await ConnectionAsync();
        // What was approved with the old secret stays approved.
        Assert.Equal((first.Id, first.ScopeHash, "Shop", "renewed"), (second.Id, second.ScopeHash, second.Name, Secret(second)));
        Assert.NotEqual(first.Version, second.Version);
        Assert.DoesNotContain("renewed", await InDatabaseAsync(db => db.CloudConnections.Where(row => row.Id == second.Id).Select(row => row.Settings + row.Credential).SingleAsync(Stop)));
    }

    [Fact]
    public async Task A_login_that_cannot_work_is_not_saved()
    {
        using var http = await ManagerAsync();
        Portal.Azure.Roles = [SimulatedAzureLogin.Contributor];
        await RefusedAsync(await SaveAsync(http, Login), HttpStatusCode.Conflict, "azure-not-ready");
        Portal.Azure.Fails = HttpStatusCode.TooManyRequests;
        await RefusedAsync(await SaveAsync(http, Login), HttpStatusCode.ServiceUnavailable, "azure-unavailable");
        await RefusedAsync(await SaveAsync(http, Login with { ResourceGroup = "../other" }), HttpStatusCode.BadRequest, "invalid-login");
        await RefusedAsync(await SaveAsync(http, Login with { Client = Guid.Empty }), HttpStatusCode.BadRequest, "invalid-login");
        await RefusedAsync(await SaveAsync(http, Login with { Name = "My Azure" }), HttpStatusCode.BadRequest, "invalid-name");
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PostAsJsonAsync(Address, new { Login.Tenant, Login.Subscription, Login.Client, Login.ResourceGroup, Login.Secret, Titel = "Shop" }, Stop)).StatusCode);
        Assert.Empty((await http.GetFromJsonAsync<AzureConnection[]>(Address, Stop))!);
    }

    [Fact]
    public async Task A_resource_group_has_one_login_and_a_name_one_resource_group()
    {
        using var http = await ManagerAsync();
        Assert.Equal(HttpStatusCode.Created, (await SaveAsync(http, Login)).StatusCode);
        await RefusedAsync(await SaveAsync(http, Login with { Client = Guid.NewGuid() }), HttpStatusCode.Conflict, "other-login");
        await RefusedAsync(await SaveAsync(http, Login with { Name = "blog" }), HttpStatusCode.Conflict, "already-connected");
        await RefusedAsync(await SaveAsync(http, Login with { ResourceGroup = "blog-apps" }), HttpStatusCode.Conflict, "name-taken");
        Assert.Equal(HttpStatusCode.Created, (await SaveAsync(http, Login with { ResourceGroup = "blog-apps", Name = "blog" })).StatusCode);

        // The same client, but made again in Azure.
        var another = $"{Guid.NewGuid()}";
        await InDatabaseAsync(db => db.CloudConnections.ExecuteUpdateAsync(set => set.SetProperty(row => row.Settings, row => row.Settings.Replace($"{SimulatedAzureLogin.Principal}", another)), Stop));
        await RefusedAsync(await SaveAsync(http, Login), HttpStatusCode.Conflict, "other-login");
    }

    [Fact]
    public async Task Requests_at_the_same_moment_make_one_connection()
    {
        using var http = await ManagerAsync();
        var answers = await Task.WhenAll(Enumerable.Range(1, 6).Select(number => SaveAsync(http, Login with { Name = $"shop-{number}" })));
        Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.Created);
        Assert.All(answers.Where(answer => answer.StatusCode != HttpStatusCode.Created), answer => Assert.Equal(HttpStatusCode.Conflict, answer.StatusCode));
        Assert.Single((await http.GetFromJsonAsync<AzureConnection[]>(Address, Stop))!);
    }

    [Fact]
    public async Task A_name_stays_with_the_connection_that_got_it_while_azure_looked_at_another_login()
    {
        using var http = await ManagerAsync();
        Portal.Azure.Meanwhile = async () => Assert.Equal(HttpStatusCode.Created, (await SaveAsync(http, Login with { Name = "production", ResourceGroup = "blog" })).StatusCode);
        await RefusedAsync(await SaveAsync(http, Login with { Name = "production" }), HttpStatusCode.Conflict, "name-taken");
        var saved = Assert.Single((await http.GetFromJsonAsync<AzureConnection[]>(Address, Stop))!);
        Assert.Equal(("production", "blog"), (saved.Name, saved.ResourceGroup));
    }

    [Fact]
    public async Task A_name_is_free_again_when_the_server_forgot_its_connection()
    {
        await Portal.SaveAsync(new ShortName { OrganizationId = Acme.Id, Kind = NamedKind.Connection, TargetId = Guid.NewGuid(), Name = "shop" });
        using var http = await ManagerAsync();
        Assert.Equal(HttpStatusCode.Created, (await SaveAsync(http, Login)).StatusCode);
        Assert.Equal("shop", Assert.Single((await http.GetFromJsonAsync<AzureConnection[]>(Address, Stop))!).Name);
    }

    [Fact]
    public async Task Without_an_encryption_key_nothing_is_saved()
    {
        Portal.Services.GetRequiredService<IConfiguration>()["Workspace:CredentialKey"] = null;
        using var http = await ManagerAsync();
        await RefusedAsync(await SaveAsync(http, Login), HttpStatusCode.Conflict, "no-encryption-key");
    }

    [Fact]
    public async Task A_key_for_one_environment_sees_only_the_connection_of_that_one()
    {
        await EnvironmentAsync("Demo");
        using var http = await ManagerAsync();
        await SaveAsync(http, Login);
        Assert.Equal(2, (await http.GetFromJsonAsync<AzureConnection[]>(Address, Stop))!.Length);
        using var limited = await KeyAsync("limited", [Permission.InfrastructureRead], environments: ["demo"]);
        Assert.Equal("test", Assert.Single((await limited.GetFromJsonAsync<AzureConnection[]>(Address, Stop))!).Name);
    }

    [Fact]
    public async Task What_the_server_configured_only_changes_there()
    {
        await EnvironmentAsync("Demo");
        using var http = await ManagerAsync();
        var known = Assert.Single((await http.GetFromJsonAsync<AzureConnection[]>(Address, Stop))!);
        Assert.Equal(("test", true), (known.Name, known.FromServer));
        await RefusedAsync(await SaveAsync(http, Login with { Subscription = known.Subscription, ResourceGroup = known.ResourceGroup }), HttpStatusCode.Conflict, "from-server");
        await RefusedAsync(await http.DeleteAsync(Address + "/test", Stop), HttpStatusCode.Conflict, "from-server");
    }

    [Fact]
    public async Task Only_a_connection_that_nothing_uses_can_be_removed_and_nobody_else_sees_it()
    {
        using var http = await ManagerAsync();
        await SaveAsync(http, Login);
        using var stranger = await KeyAsync("stranger", [Permission.InfrastructureRead, Permission.InfrastructureManage], organization: Contoso);
        Assert.Empty((await stranger.GetFromJsonAsync<AzureConnection[]>(Address, Stop))!);
        await RefusedAsync(await stranger.DeleteAsync(Address + "/shop", Stop), HttpStatusCode.NotFound, "unknown-connection");

        var connection = await ConnectionAsync();
        var made = new CloudOperation
        {
            Id = Guid.NewGuid(), OrganizationId = Acme.Id, ConnectionId = connection.Id, ScopeHash = connection.ScopeHash, Kind = CloudOperationKind.Environment, Status = CloudOperationStatus.Failed,
            Target = "demo", Input = "{}", Actor = "admin", RequestedUtc = Noon
        };
        await Portal.SaveAsync(made);
        await RefusedAsync(await http.DeleteAsync(Address + "/shop", Stop), HttpStatusCode.Conflict, "in-use");
        await InDatabaseAsync(db => db.CloudOperations.Where(row => row.Id == made.Id).ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, CloudOperationStatus.Discarded), Stop));
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync(Address + "/shop", Stop)).StatusCode);
        Assert.Empty((await http.GetFromJsonAsync<AzureConnection[]>(Address, Stop))!);
        Assert.Equal(HttpStatusCode.Created, (await SaveAsync(http, Login)).StatusCode);
    }

    [Fact]
    public async Task The_client_connects_and_disconnects()
    {
        var packboat = new PackboatClient(await ManagerAsync());
        var saved = await packboat.AzureConnections.SaveAsync(Login, Stop).OrThrow();
        Assert.Equal([saved], await packboat.AzureConnections.ListAsync(Stop).OrThrow());
        Assert.Equal("azure-refused", await packboat.AzureConnections.SaveAsync(Login with { Secret = "wrong" }, Stop).Match(_ => "", error => error.Code));
        await packboat.AzureConnections.RemoveAsync(saved.Name, Stop).OrThrow();
        Assert.Empty(await packboat.AzureConnections.ListAsync(Stop).OrThrow());
        Assert.DoesNotContain(Login.Secret, Login.ToString());
    }

    private Task<CloudConnection> ConnectionAsync() => InDatabaseAsync(async db =>
        Assert.Single(await Portal.Services.GetRequiredService<CloudConnections>().ForOrganizationAsync(db, Acme.Id, Stop)));

    // The way in which the worker gets it.
    private static string? Secret(CloudConnection connection) => new AzureCloudAuthentication(null!).PulumiEnvironment(connection)["ARM_CLIENT_SECRET"];
}
