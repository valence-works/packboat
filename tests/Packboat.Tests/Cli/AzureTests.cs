using System.Buffers.Text;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Nuplane.Portal.Persistence;
using Packboat.Cli;
using Packboat.Tests.Support;

namespace Packboat.Tests.Cli;

public sealed class AzureTests : IDisposable
{
    private static readonly AzureLogin Login = AzureLogin.Parse("11111111-1111-1111-1111-111111111111/22222222-2222-2222-2222-222222222222/33333333-3333-3333-3333-333333333333/packboat");
    private static readonly Guid Principal = Guid.NewGuid();
    private readonly string folder = Directory.CreateTempSubdirectory("packboat-azure-").FullName;
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Theory]
    [InlineData("")]
    [InlineData("packboat")]
    [InlineData("tenant/subscription/client/packboat")]
    [InlineData("11111111-1111-1111-1111-111111111111/22222222-2222-2222-2222-222222222222/33333333-3333-3333-3333-333333333333/")]
    [InlineData("11111111-1111-1111-1111-111111111111/22222222-2222-2222-2222-222222222222/33333333-3333-3333-3333-333333333333/a$b")]
    public void Anything_else_is_not_a_login(string text) => Assert.Throws<CommandException>(() => AzureLogin.Parse(text));

    [Fact]
    public void The_portal_and_the_worker_understand_the_connection()
    {
        var organization = Guid.NewGuid();
        var connections = Connections();
        connections.Add(Login, "a~secret.with-signs_", Principal, "northeurope", organization.ToString());
        connections.Save();

        var written = Packboat.Cli.Settings.Parse(File.ReadAllText(Path.Combine(folder, AzureConnections.FileName)));
        // .NET reads two underscores in an environment variable as a level.
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(written.ToDictionary(row => row.Key.Replace("__", ":"), row => (string?)row.Value)).Build();
        var connection = Assert.Single(new CloudConnections(configuration, [new AzureCloudConnectionDefinition(configuration)]).ForOrganization(organization));
        var scope = connection.AzureScope();
        Assert.Equal((Login.Tenant, Login.Subscription, Login.Client, Principal), (scope.TenantId, scope.SubscriptionId, scope.ClientId, scope.PublisherPrincipalId));
        Assert.Equal(("packboat", "northeurope"), (scope.ResourceGroup, scope.Location));
        Assert.Equal("a~secret.with-signs_", new AzureCloudAuthentication(configuration, null!).PulumiEnvironment(connection)["ARM_CLIENT_SECRET"]);
    }

    [Fact]
    public void A_renewed_login_keeps_the_connection_and_another_login_is_refused()
    {
        var connections = Connections();
        connections.Add(Login, "old", Principal, "northeurope", Guid.NewGuid().ToString());
        connections.Save();

        connections = Connections();
        var before = Assert.Single(connections.All);
        connections.Renew(connections.Existing(Login with { Group = "PACKBOAT" })!, "new");
        connections.Save();
        Assert.Equal(before with { Secret = "new" }, Assert.Single(Connections().All));

        Assert.Throws<CommandException>(() => connections.Existing(Login with { Client = Guid.NewGuid() }));
        Assert.Null(connections.Existing(Login with { Group = "other" }));
    }

    [Fact]
    public async Task A_login_with_both_roles_works()
    {
        var account = Account(Contributor, AccessAdministrator);
        Assert.Equal(Principal, await account.SignInAsync(Stop));
        Assert.Equal("northeurope", await account.CheckAsync(Stop));
    }

    [Fact]
    public async Task A_role_on_the_second_page_also_counts()
    {
        var account = new AzureAccount(new(new RoutingHandler(request => request.RequestUri! switch
        {
            { AbsolutePath: var path } when path.EndsWith("/token", StringComparison.Ordinal) => Token(),
            { Query: "?page=2" } => Json(HttpStatusCode.OK, $$"""{"value":[{{AccessAdministrator}}]}"""),
            { AbsolutePath: var path } when path.EndsWith("/permissions", StringComparison.Ordinal) =>
                Json(HttpStatusCode.OK, $$"""{"value":[{{Contributor}}],"nextLink":"https://management.azure.com/permissions?page=2"}"""),
            _ => Json(HttpStatusCode.OK, """{"location":"northeurope"}""")
        })), Login, "secret");
        await account.SignInAsync(Stop);
        Assert.Equal("northeurope", await account.CheckAsync(Stop));
    }

    [Fact]
    public void A_renewal_keeps_the_old_secret_working_until_Packboat_has_the_new_one()
    {
        var text = AzureCommand.Instructions("packboat.example.org", [new("one", Login, "old")]);
        Assert.Contains($"az ad app credential reset --id {Login.Client} --append ", text);
    }

    [Fact]
    public async Task A_login_that_may_not_give_access_is_refused()
    {
        var account = Account(Contributor);
        await account.SignInAsync(Stop);
        var error = await Assert.ThrowsAsync<AzureException>(() => account.CheckAsync(Stop));
        Assert.Equal("The login has no role Role Based Access Control Administrator on the resource group packboat.", error.Message);
        Assert.True(error.Early);
    }

    [Fact]
    public async Task A_refused_secret_shows_what_Azure_says_and_nothing_else()
    {
        var account = new AzureAccount(new(new RoutingHandler(_ => Json(HttpStatusCode.Unauthorized,
            """{"error":"invalid_client","error_description":"AADSTS7000222: The provided client secret keys are expired. Trace ID: 1 Correlation ID: 2"}"""))), Login, "very-secret");
        var error = await Assert.ThrowsAsync<AzureException>(() => account.SignInAsync(Stop));
        Assert.Equal("Azure doesn't accept the login. AADSTS7000222: The provided client secret keys are expired. To renew the login, run: sudo packboat azure connect", error.Message);
        Assert.False(error.Early);
    }

    [Fact]
    public async Task A_link_to_another_server_never_gets_the_token()
    {
        var account = Account();
        await account.SignInAsync(Stop);
        await Assert.ThrowsAsync<AzureException>(() => account.ListAsync(Stop));
    }

    [Fact]
    public void After_a_restore_only_what_the_backup_does_not_know_is_reported()
    {
        AzureResource Resource(string name, string type, params string[] tags) => new(name, type, tags.Select(tag => tag.Split('=')).ToDictionary(tag => tag[0], tag => tag[1]));
        Assert.Equal(["PostgreSQL server pb-later", "application service shop-web", "container registry newer",
            "e-mail when a site is down half-down (a test, an alert rule and an action group can have this name)",
            "e-mail when a site is down shop-down (a test, an alert rule and an action group can have this name)", "environment pb-new"], AzureCommand.Unknown([
            Resource("pb-old", "Microsoft.App/managedEnvironments", "packboat-environment=e1"),
            Resource("pb-new", "Microsoft.App/managedEnvironments", "packboat-environment=e2"),
            Resource("pb-new-vault", "Microsoft.KeyVault/vaults", "packboat-environment=e2"),
            Resource("blog-web", "Microsoft.App/containerApps", "packboat-environment=e1", "packboat-application=a1"),
            Resource("shop-web", "Microsoft.App/containerApps", "packboat-environment=e1", "packboat-application=a2"),
            Resource("pb-old-db", "Microsoft.DBforPostgreSQL/flexibleServers", "packboat-environment=e1"),
            Resource("pb-later", "Microsoft.DBforPostgreSQL/flexibleServers", "packboat-environment=e3"),
            Resource("known", "Microsoft.ContainerRegistry/registries", "managed-by=packboat"),
            Resource("newer", "Microsoft.ContainerRegistry/registries", "managed-by=packboat"),
            Resource("blog-down", "microsoft.insights/webtests", "managed-by=packboat"),
            Resource("shop-down", "microsoft.insights/webtests", "managed-by=packboat"),
            Resource("blog-down", "microsoft.insights/actiongroups", "managed-by=packboat"),
            Resource("shop-down", "microsoft.insights/actiongroups", "managed-by=packboat"),
            // A worker that stopped halfway made only this, and it holds an address.
            Resource("half-down", "microsoft.insights/actionGroups", "managed-by=packboat"),
            Resource("their-test", "microsoft.insights/webtests"),
            Resource("theirs", "Microsoft.ContainerRegistry/registries"),
            new("untagged", "Microsoft.App/containerApps", null)], new(["e1", "e3"], ["e1"], ["e1/a1"], ["known"], ["blog-down"])));
    }

    [Fact]
    public void A_version_from_before_the_e_mail_does_not_know_any()
    {
        var known = JsonSerializer.Deserialize<KnownInAzure>("""{"environments":[],"databases":[],"applications":[],"registries":[]}""", JsonSerializerOptions.Web)!;
        Assert.Single(AzureCommand.Unknown([new("shop-down", "microsoft.insights/webtests", new() { ["managed-by"] = "packboat" })], known));
    }

    [Fact]
    public void Nobody_is_told_to_delete_what_another_Packboat_manages()
    {
        Assert.DoesNotContain("delete", AzureCommand.AboutUnknown(restored: false));
        Assert.Contains("delete", AzureCommand.AboutUnknown(restored: true));
    }

    private AzureConnections Connections() => new(new Packboat.Cli.Installation(folder));

    private const string Contributor = """{"actions":["*"],"notActions":["Microsoft.Authorization/*/Delete","Microsoft.Authorization/*/Write"]}""";
    private const string AccessAdministrator = """{"actions":["Microsoft.Authorization/roleAssignments/write"],"notActions":[]}""";

    private static AzureAccount Account(params string[] permissions) => new(new(new RoutingHandler(request => request.RequestUri!.AbsolutePath switch
    {
        var path when path.EndsWith("/token", StringComparison.Ordinal) => Token(),
        var path when path.EndsWith("/permissions", StringComparison.Ordinal) => Json(HttpStatusCode.OK, $$"""{"value":[{{string.Join(',', permissions)}}]}"""),
        var path when path.EndsWith("/resources", StringComparison.Ordinal) => Json(HttpStatusCode.OK, """{"value":[],"nextLink":"https://management.azure.com.example.org/next"}"""),
        _ => Json(HttpStatusCode.OK, """{"location":"northeurope"}""")
    })), Login, "secret");

    private static HttpResponseMessage Token() => Json(HttpStatusCode.OK,
        $$"""{"access_token":"header.{{Base64Url.EncodeToString(Encoding.UTF8.GetBytes($$"""{"oid":"{{Principal}}"}"""))}}.signature"}""");

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
