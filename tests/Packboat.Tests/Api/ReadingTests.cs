using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Hosting;
using Packboat.Tests.Support;
using ApplicationVersion = Nuplane.Portal.Persistence.ApplicationVersion;
using Organization = Nuplane.Portal.Persistence.Organization;

namespace Packboat.Tests.Api;

public sealed class ReadingTests(PortalHost portal) : ApiTests(portal)
{
    private static readonly DateTime Noon = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
    private static readonly string[] Reader = [Permission.ApplicationsRead, Permission.InfrastructureRead, Permission.ProjectsRead];

    [Fact]
    public async Task An_application_shows_its_newest_version_and_where_it_runs()
    {
        var (demo, production) = (await EnvironmentAsync("Demo"), await EnvironmentAsync("Production"));
        var shop = await ApplicationAsync("My shop", versions: 3);
        await DeployAsync(shop, demo, 2, CloudOperationStatus.Succeeded, from: 1);
        await DeployAsync(shop, production, 1, CloudOperationStatus.Failed);
        await DeployAsync(await ApplicationAsync("Other"), demo, 1, CloudOperationStatus.Succeeded);
        using var http = await KeyAsync("reader", Reader);

        var application = Assert.Single((await http.GetFromJsonAsync<Application[]>("/api/v1/applications", Stop))!, row => row.Name == "my-shop");
        Assert.Equal(("my-shop", "My shop", 3, new DateTimeOffset(Noon.AddMinutes(3))), (application.Name, application.Title, application.Version, application.SavedAt));
        Assert.Equal(["demo", "production"], application.Deployments.Select(row => row.Environment));

        var runs = application.Deployments[0];
        Assert.Equal((2, 1, "https://shop.example/", Health.Unknown), (runs.Version, runs.PreviousVersion, runs.Address, runs.Health));
        Assert.Equal((ChangeKind.Deploy, 2, ChangeStatus.Succeeded, "admin"), (runs.LastChange.Kind, runs.LastChange.Version, runs.LastChange.Status, runs.LastChange.RequestedBy));
        Assert.Equal(("web", "docker.io/library/ok@sha256:0", 1), Assert.Single(runs.Services) is var web ? (web.Name, web.Image, web.Copies) : default);

        var broken = application.Deployments[1];
        Assert.Equal((null, null, null, ChangeStatus.Failed, "Azure refused."), (broken.Version, broken.Address, broken.Health, broken.LastChange.Status, broken.LastChange.Error));
        Assert.Empty(broken.Services);

        var one = await http.GetStringAsync("/api/v1/applications/my-shop", Stop);
        Assert.Contains("\"status\":\"failed\"", one);
        Assert.Contains("\"kind\":\"deploy\"", one);
        // Asking for one application reads less, but says the same.
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(application), System.Text.Json.JsonSerializer.Serialize(await http.GetFromJsonAsync<Application>("/api/v1/applications/my-shop", Stop)));
        await RefusedAsync(await http.GetAsync("/api/v1/applications/nothing", Stop), HttpStatusCode.NotFound, "unknown-application");
    }

    [Fact]
    public void A_client_can_read_a_word_that_it_does_not_know_yet()
    {
        const string change = """{ "kind": "restart", "status": "succeeded", "requestedBy": "admin", "requestedAt": "2026-12-26T12:00:00Z", "changedOutside": [] }""";
        var read = System.Text.Json.JsonSerializer.Deserialize<DeploymentChange>(change, System.Text.Json.JsonSerializerOptions.Web)!;
        Assert.Equal((ChangeKind.Unknown, ChangeStatus.Succeeded), (read.Kind, read.Status));
    }

    [Fact]
    public async Task The_checks_of_a_running_application_show_what_is_wrong()
    {
        var (demo, shop) = (await EnvironmentAsync("Demo"), await ApplicationAsync("Shop"));
        var operation = await DeployAsync(shop, demo, 1, CloudOperationStatus.Succeeded);
        var report = new ApplicationHealthReport(PortalJson.Decode<AzureApplicationInput>(operation.Input).Release!.Id,
            [new("web", HealthState.Degraded, "1 of 2 copies is ready.", false, null, [])]);
        await Portal.SaveAsync(new ApplicationHealth { OrganizationId = Acme.Id, Target = operation.Target, StartedUtc = DateTime.UtcNow, CheckedUtc = DateTime.UtcNow, Report = PortalJson.Encode(report) });
        using var http = await KeyAsync("reader", Reader);

        var runs = Assert.Single((await http.GetFromJsonAsync<Application>("/api/v1/applications/shop", Stop))!.Deployments);
        Assert.Equal(Health.Degraded, runs.Health);
        Assert.Equal((Health.Degraded, "1 of 2 copies is ready."), Assert.Single(runs.Services) is var web ? (web.Health, web.Problem) : default);
    }

    [Fact]
    public async Task Only_a_key_that_can_change_applications_sees_what_is_in_a_version()
    {
        await ApplicationAsync("Shop", versions: 2);
        using var reader = await KeyAsync("reader", Reader);
        Assert.Equal([2, 1], (await reader.GetFromJsonAsync<Client.ApplicationVersion[]>("/api/v1/applications/shop/versions", Stop))!.Select(row => row.Version));
        await RefusedAsync(await reader.GetAsync("/api/v1/applications/shop/versions/1", Stop), HttpStatusCode.Forbidden, "missing-permission");

        using var editor = await KeyAsync("editor", [Permission.ApplicationsEdit]);
        var content = (await editor.GetFromJsonAsync<ApplicationContent>("/api/v1/applications/shop/versions/1", Stop))!;
        Assert.Contains("name: Shop", content.File);
        await RefusedAsync(await editor.GetAsync("/api/v1/applications/shop/versions/3", Stop), HttpStatusCode.NotFound, "unknown-version");
    }

    [Fact]
    public async Task A_short_name_is_unique_and_stays_when_the_title_changes()
    {
        var first = await ApplicationAsync("My shop");
        await ApplicationAsync("my SHOP!", minutes: 60);
        await ApplicationAsync("—", minutes: 120);
        using var http = await KeyAsync("reader", Reader);
        async Task<(string, string)[]> NamesAsync() => [.. (await http.GetFromJsonAsync<Application[]>("/api/v1/applications", Stop))!.Select(row => (row.Name, row.Title)).Order()];
        Assert.Equal([("application", "—"), ("my-shop", "My shop"), ("my-shop-2", "my SHOP!")], await NamesAsync());

        await Portal.SaveAsync(Version(Acme, first, 2, "Webshop", Noon));
        Assert.Contains(("my-shop", "Webshop"), await NamesAsync());
    }

    [Fact]
    public async Task Requests_at_the_same_moment_agree_about_the_names()
    {
        for (var number = 0; number < 5; number++) await ApplicationAsync("Shop", minutes: number);
        using var http = await KeyAsync("reader", Reader);
        var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => http.GetStringAsync("/api/v1/applications", Stop)));
        Assert.Single(answers.Distinct());
    }

    [Fact]
    public async Task An_environment_shows_whether_Packboat_can_change_it()
    {
        await EnvironmentAsync("Demo");
        await EnvironmentAsync("Old place", connected: false);
        // This one is only on the business map.
        await Portal.SaveAsync(new ServiceEnvironment { OrganizationId = Acme.Id, Id = Guid.NewGuid(), Name = "Map", NameKey = "MAP" });
        using var http = await KeyAsync("reader", Reader);
        Assert.Equal([new("demo", "Demo", "calm-sea.example", true), new("old-place", "Old place", null, false)],
            (await http.GetFromJsonAsync<DeploymentEnvironment[]>("/api/v1/environments", Stop))!);
    }

    [Fact]
    public async Task A_project_shows_its_newest_image()
    {
        var api = await ProjectAsync("Webshop.Api");
        await ProjectAsync("Empty");
        var package = new PackageVersion { OrganizationId = Acme.Id, ProjectId = api, Id = Guid.NewGuid(), PackageId = "webshop.api", Version = "1.0.0", Sha512 = "" };
        await Portal.SaveAsync(package, Published(1), Published(2));
        using var http = await KeyAsync("reader", Reader);
        Assert.Equal([new("empty", "Empty", null, null), new("webshop-api", "Webshop.Api", "ghcr.io/acme/api@sha256:2", new(Noon.AddHours(2)))],
            (await http.GetFromJsonAsync<Project[]>("/api/v1/projects", Stop))!);

        Operation Published(int number) => new()
        {
            OrganizationId = Acme.Id, ProjectId = api, Id = Guid.NewGuid(), PackageId = package.Id, Kind = OperationKind.Publish, Status = OperationStatus.Succeeded, InputJson = "{}",
            CompletedUtc = Noon.AddHours(number), ResultJson = PortalJson.Encode(new OperationResult(Image: $"ghcr.io/acme/api@sha256:{number}", Digest: $"sha256:{number}"))
        };
    }

    [Fact]
    public async Task A_limited_key_sees_only_its_own_environments_and_projects()
    {
        var (demo, production, shop) = (await EnvironmentAsync("Demo"), await EnvironmentAsync("Production"), await ApplicationAsync("Shop"));
        await DeployAsync(shop, demo, 1, CloudOperationStatus.Succeeded);
        await DeployAsync(shop, production, 1, CloudOperationStatus.Succeeded);
        await ProjectAsync("Api");
        await ProjectAsync("Web");
        using var http = await KeyAsync("pipeline", Reader, projects: ["api"], environments: ["demo"]);

        Assert.Equal(["demo"], (await http.GetFromJsonAsync<DeploymentEnvironment[]>("/api/v1/environments", Stop))!.Select(row => row.Name));
        Assert.Equal(["api"], (await http.GetFromJsonAsync<Project[]>("/api/v1/projects", Stop))!.Select(row => row.Name));
        Assert.Equal(["demo"], (await http.GetFromJsonAsync<Application>("/api/v1/applications/shop", Stop))!.Deployments.Select(row => row.Environment));
        var key = (await http.GetFromJsonAsync<Me>("/api/v1/me", Stop))!.Key;
        Assert.Equal(["api"], key.Projects!);
        Assert.Equal(["demo"], key.Environments!);

        // A new environment doesn't open up for it either.
        await EnvironmentAsync("Test");
        Assert.Single((await http.GetFromJsonAsync<DeploymentEnvironment[]>("/api/v1/environments", Stop))!);
    }

    [Fact]
    public async Task A_limit_that_makes_no_sense_is_refused()
    {
        await EnvironmentAsync("Demo");
        await EnvironmentAsync("Secret", organization: Contoso);
        using var admin = await KeyAsync("admin", Permission.All);
        async Task RefusedKeyAsync(string code, string permission, string[]? projects, string[]? environments) => await RefusedAsync(
            await admin.PostAsJsonAsync("/api/v1/keys", new NewKey("key", [permission], null, projects, environments), Stop), HttpStatusCode.BadRequest, code);

        await RefusedKeyAsync("unknown-environment", Permission.ApplicationsDeploy, null, ["demo", "secret"]);
        // Only a maker that may read the environments hears which ones exist.
        using var keeper = await KeyAsync("keeper", [Permission.AccessManage, Permission.ApplicationsDeploy]);
        async Task<string> TellsAsync(HttpClient maker) => (await (await maker.PostAsJsonAsync("/api/v1/keys",
            new NewKey("key", [Permission.ApplicationsDeploy], null, null, ["other"]), Stop)).Content.ReadFromJsonAsync<Problem>(Stop))!.Detail;
        Assert.Equal(("There is no environment other. These exist: demo.", "There is no environment other."), (await TellsAsync(admin), await TellsAsync(keeper)));
        await RefusedKeyAsync("unknown-project", Permission.ApplicationsDeploy, ["demo"], null);
        await RefusedKeyAsync("unknown-environment", Permission.ApplicationsDeploy, null, [null!]);
        await RefusedKeyAsync("invalid-limit", Permission.ApplicationsDeploy, null, []);
        foreach (var wide in new[] { Permission.AccessManage, Permission.InstallationManage, Permission.InfrastructureManage })
            await RefusedKeyAsync("invalid-limit", wide, null, ["demo"]);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/keys", new NewKey("key", [Permission.ApplicationsDeploy], null, null, ["demo", "demo"]), Stop)).StatusCode);
    }

    [Fact]
    public async Task A_key_never_sees_another_organization()
    {
        await ApplicationAsync("Shop");
        await EnvironmentAsync("Demo");
        await ProjectAsync("Api");
        using var http = await KeyAsync("reader", Permission.All, organization: Contoso);
        foreach (var list in new[] { "applications", "environments", "projects" }) Assert.Equal("[]", await http.GetStringAsync("/api/v1/" + list, Stop));
        await RefusedAsync(await http.GetAsync("/api/v1/applications/shop", Stop), HttpStatusCode.NotFound, "unknown-application");
    }

    /// <summary>Tries the check that every address with a name in it gets, also those that come later.</summary>
    [Fact]
    public async Task What_a_key_does_not_reach_does_not_exist_for_it()
    {
        var (demo, production) = (await EnvironmentAsync("Demo"), await EnvironmentAsync("Production"));
        var key = new ApiKey { Id = Guid.NewGuid(), OrganizationId = Acme.Id, Name = "key", SecretHash = [], Permissions = [], CreatedBy = "test", Environments = [demo] };
        Assert.Equal((true, false), (key.Reaches(NamedKind.Environment, demo), key.Reaches(NamedKind.Environment, production)));
        Assert.True(key.Reaches(NamedKind.Project, production));

        Assert.Null((await ResolveAsync("demo")).Refusal);
        var (refusal, ran) = await ResolveAsync("production");
        Assert.False(ran);
        Assert.Equal(404, Assert.IsAssignableFrom<Microsoft.AspNetCore.Http.IStatusCodeHttpResult>(refusal).StatusCode);

        async Task<(object? Refusal, bool Ran)> ResolveAsync(string environment)
        {
            await using var scope = Portal.Services.CreateAsyncScope();
            var http = new Microsoft.AspNetCore.Http.DefaultHttpContext { RequestServices = scope.ServiceProvider };
            http.Items[typeof(ApiKey)] = key;
            http.Request.RouteValues["environment"] = environment;
            var ran = false;
            var answer = await Names.ResolveAsync(new Microsoft.AspNetCore.Http.DefaultEndpointFilterInvocationContext(http), context =>
            {
                ran = context.HttpContext.Named(NamedKind.Environment).Id == demo;
                return ValueTask.FromResult<object?>(null);
            });
            return (answer, ran);
        }
    }

    private async Task<Guid> ApplicationAsync(string name, int versions = 1, int minutes = 0)
    {
        var id = Guid.NewGuid();
        await Portal.SaveAsync([.. Enumerable.Range(1, versions).Select(number => (object)Version(Acme, id, number, name, Noon.AddMinutes(minutes + number)))]);
        return id;
    }

    private static ApplicationVersion Version(Organization organization, Guid id, int number, string name, DateTime created) => new()
    {
        OrganizationId = organization.Id, DefinitionId = id, Version = number, Name = name, CreatedUtc = created,
        Document = PortalJson.Encode(new ApplicationDefinition(name, [new("web", new("docker.io", "library/nginx", "sha256:" + new string('1', 64)), [], 80, "/")], [], []))
    };

    private async Task<Guid> ProjectAsync(string name)
    {
        var project = new ImageProject { OrganizationId = Acme.Id, Id = Guid.NewGuid(), Name = name, BaseImage = "", ShellSettings = "{}" };
        await Portal.SaveAsync(project);
        return project.Id;
    }

    private async Task<Guid> EnvironmentAsync(string name, bool connected = true, Organization? organization = null)
    {
        var (id, owner) = (Guid.NewGuid(), (organization ?? Acme).Id);
        await Portal.SaveAsync(new ServiceEnvironment { OrganizationId = owner, Id = id, Name = name, NameKey = name.ToUpperInvariant(), ExecutionTargetId = AzureEnvironment.TargetId(id) });
        if (!connected) return id;
        var configuration = Portal.Services.GetRequiredService<IConfiguration>();
        foreach (var (key, value) in new[]
        {
            ("OrganizationId", owner.ToString()), ("Name", "Test"), ("Provider", "azure"), ("Azure:SubscriptionId", Guid.NewGuid().ToString()), ("Azure:TenantId", Guid.NewGuid().ToString()),
            ("Azure:PublisherPrincipalId", Guid.NewGuid().ToString()), ("Azure:Location", "westeurope"), ("Azure:ResourceGroup", "test")
        }) configuration[$"Cloud:Connections:{id}:{key}"] = value;
        var connection = Portal.Services.GetRequiredService<CloudConnections>().Find(owner, id)!;
        await Portal.SaveAsync(new CloudOperation
        {
            Id = Guid.NewGuid(), OrganizationId = owner, ConnectionId = id, ScopeHash = connection.ScopeHash, Kind = CloudOperationKind.Environment, Status = CloudOperationStatus.Succeeded,
            Target = $"{owner:N}/{AzureEnvironment.TargetId(id)}", Input = PortalJson.Encode(new EnvironmentProvisionInput(name, id)), Actor = "admin", RequestedUtc = Noon,
            Result = PortalJson.Encode(new AzureEnvironment("/environments/" + name, "calm-sea.example", "/network", "/logs", "https://vault.example", "/identity", Guid.NewGuid()))
        });
        return id;
    }

    private async Task<CloudOperation> DeployAsync(Guid application, Guid environment, int version, CloudOperationStatus status, int? from = null)
    {
        AzureRelease Release(int number) => new(Guid.NewGuid(), new(application, number), "Shop", null, [AzureApplicationTests.Service("web", isPublic: true)]);
        var succeeded = status == CloudOperationStatus.Succeeded;
        var operation = new CloudOperation
        {
            Id = Guid.NewGuid(), OrganizationId = Acme.Id, ConnectionId = environment, ScopeHash = "scope", Kind = CloudOperationKind.Application, Status = status,
            Target = AzureApplication.Target(Acme.Id, environment, application), Actor = "admin", RequestedUtc = Noon, CompletedUtc = Noon.AddMinutes(1), Error = succeeded ? null : "Azure refused.",
            Input = PortalJson.Encode(new AzureApplicationInput(application, environment, "Shop", AzureApplicationAction.Deploy, Release(version), from is { } old ? Release(old) : null)),
            Result = succeeded ? PortalJson.Encode(new AzureApplicationProgress([], "https://shop.example/")) : null
        };
        await Portal.SaveAsync(operation);
        return operation;
    }
}
