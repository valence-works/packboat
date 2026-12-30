using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;

namespace Packboat.Tests.Api;

/// <summary>The worker doesn't run here, so a test says itself how a change ends.</summary>
public sealed class DeployingTests(PortalHost portal) : ApiTests(portal)
{
    private const string Demo = "/api/v1/applications/shop/environments/demo";
    private const string Shop = """
        packboat: 1
        name: Shop
        services:
          web:
            image: acme/web:1
            port: 80
            path: /
            settings:
              Color: blue
            secrets: [ApiKey]
          jobs:
            image: acme/jobs:1
        """;

    [Fact]
    public async Task A_check_shows_what_a_deployment_would_do_and_changes_nothing()
    {
        using var http = await PipelineAsync();
        await SaveAsync(http, Shop);
        var first = await CheckAsync(http, new());
        Assert.Equal((1, null, "web"), (first.Version, first.CurrentVersion, first.PublicService));
        Assert.Matches(@"^https://shop-web-[0-9a-f]{6}\.calm-sea\.example/$", first.Address);
        Assert.Equal(["web"], first.PublicServices);
        Assert.Equal([new("web", "ApiKey", false, null)], first.Secrets);
        Assert.All(first.Services, service => Assert.True(service.New));
        Assert.Contains($"docker.io/acme/web@{Portal.Images.Digest("acme/web", "1")}", first.Services.Select(service => service.Image));
        Assert.Equal((null, null), await CheckAsync(http, new(Private: true)) is var hidden ? (hidden.PublicService, hidden.Address) : default);
        Assert.Equal("[]", await http.GetStringAsync(Demo + "/changes", Stop));

        await FinishAsync(await DeployAsync(http, new(Secrets: Key("one"))));
        await SaveAsync(http, Shop.Replace("blue", "red")[..Shop.IndexOf("  jobs:", StringComparison.Ordinal)]);
        var second = await CheckAsync(http, new());
        Assert.Equal((2, 1), (second.Version, second.CurrentVersion));
        Assert.Equal(["settings"], Assert.Single(second.Services).Changes);
        Assert.Equal(["jobs"], second.Stops);
        Assert.Equal([new("web", "ApiKey", true, null)], second.Secrets);
    }

    [Fact]
    public async Task A_deployment_says_where_a_person_opens_the_application()
    {
        using var http = await PipelineAsync();
        var serves = new AzureApplicationProgress([new("web", AzureServiceState.Serving)], "https://shop.example/");
        async Task<(string?, string?)> OpenAsync() => await http.GetFromJsonAsync<Deployment>(Demo, Stop) is { } row ? (row.Address, row.FirstPage) : default;
        await SaveAsync(http, Shop);
        await FinishAsync(await DeployAsync(http, new(Secrets: Key("one"))), serves);
        Assert.Equal(("https://shop.example/", "https://shop.example/"), await OpenAsync());

        await SaveAsync(http, Shop.Replace("path: /", "path: /shop?from=packboat"));
        Assert.Equal([["first page"], []], (await CheckAsync(http, new())).Services.OrderByDescending(service => service.Name).Select(service => service.Changes));
        await FinishAsync(await DeployAsync(http, new()), serves);
        Assert.Equal(("https://shop.example/", "https://shop.example/shop?from=packboat"), await OpenAsync());
        await FinishAsync(await ChangeAsync(http, "rollback", null), serves);
        Assert.Equal(("https://shop.example/", "https://shop.example/"), await OpenAsync());

        await FinishAsync(await DeployAsync(http, new(Private: true)));
        Assert.Equal((null, null), await OpenAsync());
    }

    [Fact]
    public async Task A_program_learns_its_public_address_before_it_starts()
    {
        await EnvironmentAsync("Demo");
        // Whoever may deploy sees the address, also without the right to see values.
        using var http = await KeyAsync("editor", [Permission.ApplicationsRead, Permission.ApplicationsEdit, Permission.ApplicationsDeploy, Permission.SettingsEdit]);
        using var limited = await KeyAsync("limited", [Permission.ApplicationsRead, Permission.ApplicationsDeploy]);
        await SaveAsync(http, Shop.Replace("    path: /", "    path: /\n    address: Site").Replace("Color: blue", "Color: blue\n      Site: \"\""));
        async Task<PlannedSetting> SiteAsync(DeployApplication input, HttpClient? caller = null) => (await CheckAsync(caller ?? http, input)).Settings.Single(setting => setting.Name == "Site");
        var plan = await CheckAsync(http, new());
        Assert.Equal(new("web", "Site", plan.Address!.TrimEnd('/'), false, true), plan.Settings.Single(setting => setting.Name == "Site"));
        Assert.Equal([null, plan.Address.TrimEnd('/')], (await CheckAsync(limited, new())).Settings.Select(setting => setting.Value));
        Assert.Equal(new("web", "Site", "", false, false), await SiteAsync(new(Private: true)));

        await FinishAsync(await DeployAsync(http, new(Secrets: Key("one"))));
        Assert.Contains(new AzureVariable("Site", plan.Address.TrimEnd('/')), (await LastAsync()).Release!.Services.Single(service => service.Name == "web").Variables);
        // The address is the same in every version, so the next deployment changes nothing.
        Assert.All((await CheckAsync(http, new())).Services, service => Assert.Empty(service.Changes));

        (await http.PutAsJsonAsync(Demo + "/settings", new SaveEnvironmentSettings("packboat: 1\napp: shop\nenvironment: demo\nservices:\n  web:\n    settings: {Site: https://shop.example}\n", 0), Stop)).EnsureSuccessStatusCode();
        Assert.Equal(new("web", "Site", "https://shop.example", true, false), await SiteAsync(new()));
    }

    [Fact]
    public async Task A_program_without_the_database_it_needs_can_be_saved_but_not_deployed()
    {
        const string setup = "OrchardCore__OrchardCore_AutoSetup__Tenants__0__Database";
        using var http = await PipelineAsync();
        await SaveAsync(http, $"""
            packboat: 1
            name: Shop
            services:
              web:
                image: orchardproject/orchardcore-cms-linux:1
                port: 80
                path: /
                settings:
                  {setup}Provider: Postgres
            """);
        var answer = await http.PostAsJsonAsync(Demo + "/check", new DeployApplication(), Stop);
        Assert.Contains("web has no database, but its settings tell Orchard Core to use Postgres.", await answer.Content.ReadAsStringAsync(Stop));
        await RefusedAsync(answer, HttpStatusCode.BadRequest, "cannot-deploy");

        // With the database, the environment also needs a server for it.
        await EnvironmentAsync("Files", storage: "files");
        await SaveAsync(http, $$"""
            packboat: 1
            name: Shop
            services:
              web:
                image: orchardproject/orchardcore-cms-linux:1
                port: 80
                path: /
                settings:
                  {{setup}}Provider: Postgres
                database: {server: database, name: shop, prefix: DB_, connection: {{setup}}ConnectionString}
            needs:
              database: postgresql
            """);
        await RefusedAsync(await http.PostAsJsonAsync(Demo.Replace("demo", "files") + "/check", new DeployApplication(), Stop), HttpStatusCode.BadRequest, "no-database-server");
    }

    [Fact]
    public async Task An_operator_who_turns_start_commands_off_also_stops_going_back_to_one()
    {
        var config = Portal.Services.GetRequiredService<IConfiguration>();
        using var http = await PipelineAsync();
        await SaveAsync(http, Shop.Replace("    port: 80", "    command: [web, --fast]\n    port: 80"));
        await FinishAsync(await DeployAsync(http, new(Secrets: Key("one"))));
        await SaveAsync(http, Shop);
        await FinishAsync(await DeployAsync(http, new()));
        config["Oci:Commands"] = "false";
        try
        {
            // The version was saved when it was still allowed.
            await RefusedAsync(await http.PostAsJsonAsync(Demo + "/check", new DeployApplication(Version: 1), Stop), HttpStatusCode.BadRequest, "cannot-deploy");
            await RefusedAsync(await SendAsync(http, "POST", Demo + "/rollback"), HttpStatusCode.Conflict, "cannot-roll-back");
            await FinishAsync(await ChangeAsync(http, "remove", null));
        }
        finally { config["Oci:Commands"] = null; }
    }

    [Fact]
    public async Task Somebody_deploys_exactly_what_a_check_showed()
    {
        using var http = await PipelineAsync();
        using var settings = await KeyAsync("settings", [Permission.SettingsEdit]);
        await SaveAsync(http, Shop);
        var seen = await CheckAsync(http, new());
        Assert.Equal([new("web", "Color", "blue", false, false)], seen.Settings);
        using var deployer = await KeyAsync("deployer", [Permission.ApplicationsDeploy]);
        Assert.Equal([new("web", "Color", null, false, false)], (await CheckAsync(deployer, new())).Settings);
        Assert.All(seen.Services, service => Assert.Equal((0.5m, 1m, null, null), (service.Cpu, service.Memory, service.Folder, service.Database)));
        Assert.Equal(seen.Plan, (await CheckAsync(http, new(Version: 1))).Plan);

        // The environment fills in something else in the meantime.
        (await settings.PutAsJsonAsync(Demo + "/settings", new SaveEnvironmentSettings("packboat: 1\napp: shop\nenvironment: demo\nservices:\n  web:\n    settings:\n      Color: green\n"), Stop)).EnsureSuccessStatusCode();
        await RefusedAsync(await http.PostAsJsonAsync(Demo + "/deploy", new DeployApplication(Secrets: Key("one"), BasedOn: seen.Plan), Stop), HttpStatusCode.Conflict, "changed");
        var next = await CheckAsync(http, new());
        // The value itself takes the permission that it takes everywhere.
        Assert.Equal([new("web", "Color", null, true, false)], next.Settings);
        using var both = await KeyAsync("both", [Permission.ApplicationsDeploy, Permission.SettingsEdit]);
        Assert.Equal([new("web", "Color", "green", true, false)], (await CheckAsync(both, new())).Settings);
        // A plan for one place, version or public address is no plan for another one.
        await RefusedAsync(await http.PostAsJsonAsync(Demo + "/deploy", new DeployApplication(Private: true, Secrets: Key("one"), BasedOn: next.Plan), Stop), HttpStatusCode.Conflict, "changed");
        var change = await DeployAsync(http, new(Secrets: Key("one"), BasedOn: next.Plan));
        await FinishAsync(change);
        await RefusedAsync(await http.PostAsJsonAsync(Demo + "/deploy", new DeployApplication(BasedOn: next.Plan), Stop), HttpStatusCode.Conflict, "changed");

        // The same goes for taking it away.
        await RefusedAsync(await http.PostAsJsonAsync(Demo + "/remove", new RemoveApplication(From: Guid.NewGuid()), Stop), HttpStatusCode.Conflict, "changed");
        await FinishAsync(await ChangeAsync(http, "remove", new RemoveApplication(From: change.Id)));
    }

    [Fact]
    public async Task A_program_can_deploy_and_follow_that_and_go_back()
    {
        using var http = await PipelineAsync();
        await SaveAsync(http, Shop);
        await RefusedAsync(await http.GetAsync(Demo, Stop), HttpStatusCode.NotFound, "not-deployed");

        var answer = await http.PostAsJsonAsync(Demo + "/deploy", new DeployApplication(Secrets: Key("one")), Stop);
        Assert.Equal(HttpStatusCode.Accepted, answer.StatusCode);
        var change = (await answer.Content.ReadFromJsonAsync<DeploymentChange>(Stop))!;
        Assert.Equal((ChangeKind.Deploy, 1, ChangeStatus.Running, "pipeline (key)"), (change.Kind, change.Version, change.Status, change.RequestedBy));
        var address = answer.Headers.Location!.ToString();
        Assert.Equal($"{Demo}/changes/{change.Id}", address);
        // One change at a time, whatever it is.
        foreach (var next in new[] { "check", "deploy", "rollback", "remove" }) await RefusedAsync(await SendAsync(http, "POST", $"{Demo}/{next}"), HttpStatusCode.Conflict, "busy");

        await FinishAsync(change, new([new("web", AzureServiceState.Serving), new("jobs", AzureServiceState.Healthy, "1 of 1 copies is ready.")], "https://shop.example/"));
        var done = (await http.GetFromJsonAsync<DeploymentChange>(address, Stop))!;
        Assert.Equal(ChangeStatus.Succeeded, done.Status);
        Assert.Equal([new("web", ServiceState.Serving, null), new("jobs", ServiceState.Healthy, "1 of 1 copies is ready.")], done.Services);

        await SaveAsync(http, Shop.Replace("blue", "red"));
        // The value of the secret is known by now, and the older version can also be chosen.
        var second = await DeployAsync(http, new(Version: 2));
        await FinishAsync(second);
        await RefusedAsync(await http.PostAsJsonAsync(Demo + "/rollback", new RollBackApplication(From: change.Id), Stop), HttpStatusCode.Conflict, "changed");
        var back = await ChangeAsync(http, "rollback", new RollBackApplication(From: second.Id));
        Assert.Equal((ChangeKind.Rollback, 1), (back.Kind, back.Version));
        await FinishAsync(back);
        await RefusedAsync(await http.PostAsJsonAsync(Demo + "/rollback", new RollBackApplication(From: second.Id), Stop), HttpStatusCode.Conflict, "changed");
        Assert.Equal((1, back.Id, 2), await http.GetFromJsonAsync<Deployment>(Demo, Stop) is { } runs ? (runs.Version, runs.BroughtBy, runs.PreviousVersion) : default);

        var gone = await ChangeAsync(http, "remove", null);
        Assert.Equal((ChangeKind.Remove, null), (gone.Kind, gone.Version));
        await FinishAsync(gone);
        await RefusedAsync(await http.GetAsync(Demo, Stop), HttpStatusCode.NotFound, "not-deployed");
        await RefusedAsync(await SendAsync(http, "POST", Demo + "/remove"), HttpStatusCode.Conflict, "not-deployed");
        Assert.Equal([ChangeKind.Remove, ChangeKind.Rollback, ChangeKind.Deploy, ChangeKind.Deploy], (await http.GetFromJsonAsync<DeploymentChange[]>(Demo + "/changes", Stop))!.Select(row => row.Kind));
        await RefusedAsync(await http.GetAsync($"{Demo}/changes/{Guid.NewGuid()}", Stop), HttpStatusCode.NotFound, "unknown-change");
    }

    [Fact]
    public async Task A_secret_goes_to_the_Key_Vault_and_never_comes_out()
    {
        using var http = await PipelineAsync();
        await SaveAsync(http, Shop);
        async Task WrongAsync(string code, Dictionary<string, Dictionary<string, string>>? secrets, HttpStatusCode status = HttpStatusCode.BadRequest)
        {
            await RefusedAsync(await http.PostAsJsonAsync(Demo + "/deploy", new DeployApplication(Secrets: secrets), Stop), status, code);
            // A check also looks at the values that it gets, but it writes none.
            if (code is "invalid-secret" or "unknown-secret") await RefusedAsync(await http.PostAsJsonAsync(Demo + "/check", new DeployApplication(Secrets: secrets), Stop), status, code);
        }
        await WrongAsync("missing-secret", null);
        await WrongAsync("missing-secret", new() { ["web"] = null! });
        await WrongAsync("invalid-secret", Key(""));
        await WrongAsync("invalid-secret", Key(null!));
        await WrongAsync("unknown-secret", new() { ["web"] = new() { ["ApiKey"] = "one", ["Other"] = "two" } });
        await WrongAsync("cannot-store-secret", Key("refused"), HttpStatusCode.Conflict);
        await WrongAsync("unreachable", Key("later"), HttpStatusCode.ServiceUnavailable);
        await WrongAsync("internal-error", Key("broken"), HttpStatusCode.InternalServerError);

        var value = $"value-{Guid.NewGuid()}";
        await FinishAsync(await DeployAsync(http, new(Secrets: Key(value))));
        var stored = Assert.Single(Portal.Vault.Values, row => row.Value == value).Key;
        var input = await InDatabaseAsync(db => db.CloudOperations.Where(row => row.OrganizationId == Acme.Id && row.Kind == CloudOperationKind.Application).Select(row => row.Input).SingleAsync(Stop));
        Assert.Contains(stored, input);
        Assert.DoesNotContain(value, input);
        foreach (var page in new[] { Demo, Demo + "/changes", "/api/v1/applications/shop" })
        {
            var text = await http.GetStringAsync(page, Stop);
            Assert.DoesNotContain(value, text);
            Assert.DoesNotContain(stored, text);
        }
    }

    [Fact]
    public async Task A_change_that_somebody_made_in_Azure_is_only_replaced_on_request()
    {
        using var http = await PipelineAsync();
        await SaveAsync(http, Shop);
        await FinishAsync(await DeployAsync(http, new(Secrets: Key("one"))));
        await FinishAsync(await DeployAsync(http, new()), new([], Changed: ["web"]), "Somebody changed web in Azure.");
        Assert.Equal(["web"], (await http.GetFromJsonAsync<Deployment>(Demo, Stop))!.LastChange.ChangedOutside);
        Assert.Equal(["web"], (await CheckAsync(http, new())).ChangedOutside);

        async Task<bool> ReplacesAsync(DeploymentChange change)
        {
            var input = await InDatabaseAsync(db => db.CloudOperations.Where(row => row.Id == change.Id).Select(row => row.Input).SingleAsync(Stop));
            await FinishAsync(change);
            return PortalJson.Decode<AzureApplicationInput>(input).Replace;
        }
        Assert.False(await ReplacesAsync(await DeployAsync(http, new())));
        Assert.True(await ReplacesAsync(await DeployAsync(http, new(Replace: true))));
        Assert.True(await ReplacesAsync(await ChangeAsync(http, "rollback", new RollBackApplication(Replace: true))));
        Assert.True(await ReplacesAsync(await ChangeAsync(http, "remove", new RemoveApplication(Replace: true))));
    }

    [Fact]
    public async Task A_database_gets_its_password_once_and_the_program_gets_a_url()
    {
        const string file = """
            packboat: 1
            name: Shop
            services:
              web:
                image: acme/web:1
                port: 80
                path: /
                database: {server: data, name: shop, into: {url: DATABASE_URL}}
            needs: {data: postgresql}
            """;
        await EnvironmentAsync("Demo", databases: new("db.example", "/setup", Guid.NewGuid(), "setup"));
        using var http = await KeyAsync("pipeline", [Permission.ApplicationsRead, Permission.ApplicationsEdit, Permission.ApplicationsDeploy]);
        await SaveAsync(http, file);
        await FinishAsync(await DeployAsync(http, new()));
        var first = await LastAsync();
        var database = first.Release!.Services.Single().Database!;
        var (password, url) = (Portal.Vault.Values[database.Password!], Portal.Vault.Values[database.Url!]);
        Assert.Equal($"postgresql://{database.Name}:{password}@db.example:5432/{database.Name}?sslmode=require", url);
        Assert.Equal([new("DATABASE_URL", database.Url!)], first.Release.Services.Single().Secrets);

        // The version that serves signs in with this password, so a new version keeps it.
        var stored = Portal.Vault.Values.Count;
        await SaveAsync(http, file.Replace("into: {url: DATABASE_URL}", "prefix: DB_"));
        await FinishAsync(await DeployAsync(http, new()));
        var second = await LastAsync();
        Assert.Equal((stored, database.Password, database.Url), (Portal.Vault.Values.Count, second.Release!.Services.Single().Database!.Password, second.Release.Services.Single().Database!.Url));

        // A database from before Packboat made urls can't get one.
        await InDatabaseAsync(async db =>
        {
            foreach (var row in await db.CloudOperations.Where(row => row.OrganizationId == Acme.Id && row.Kind == CloudOperationKind.Application).ToListAsync(Stop))
                db.Entry(row).Property(row => row.Input).CurrentValue = row.Input.Replace(database.Url!, "").Replace("\"url\":\"\"", "\"url\":null");
            return await db.SaveChangesAsync(Stop);
        });
        await SaveAsync(http, file);
        var refused = await http.PostAsJsonAsync(Demo + "/deploy", new DeployApplication(), Stop);
        Assert.Contains("nobody can read its password back", await refused.Content.ReadAsStringAsync(Stop));
        await SaveAsync(http, file.Replace("url: DATABASE_URL", "host: DB, password: PASS"));
        await FinishAsync(await DeployAsync(http, new()));
    }

    [Fact]
    public async Task Services_share_a_password_that_survives_a_rollback()
    {
        const string plain = """
            packboat: 1
            name: Shop
            services:
              web: {image: acme/web:1, port: 80, path: /}
              cache: {image: acme/cache:1, port: 6379}
            """;
        const string file = """
            packboat: 1
            name: Shop
            services:
              web: {image: acme/web:1, port: 80, path: /, secrets: {CACHE_PASSWORD: cache}}
              cache: {image: acme/cache:1, port: 6379, secrets: {REDIS_PASSWORD: cache}}
            passwords: [cache]
            """;
        using var http = await PipelineAsync();
        await SaveAsync(http, plain);
        await FinishAsync(await DeployAsync(http, new()));
        await SaveAsync(http, file);
        // It fails, and a program can already have stored the password by then.
        await FinishAsync(await DeployAsync(http, new()), error: "It stopped.");
        var made = Assert.Single((await LastAsync()).Release!.Passwords!);
        await FinishAsync(await DeployAsync(http, new()));
        Assert.Equal([made], (await LastAsync()).Release!.Passwords);
        Assert.Matches("^[0-9a-f]{48}$", Portal.Vault.Values[made.Id]);
        Assert.All((await LastAsync()).Release!.Services, service => Assert.Equal(made.Id, service.Secrets.Single().Id));

        await FinishAsync(await ChangeAsync(http, "rollback", null));
        Assert.All((await LastAsync()).Release!.Services, service => Assert.Empty(service.Secrets));
        await FinishAsync(await DeployAsync(http, new()));
        Assert.All((await LastAsync()).Release!.Services, service => Assert.Equal(made.Id, service.Secrets.Single().Id));
        // Also after the application was removed, because its folder stays.
        await FinishAsync(await ChangeAsync(http, "remove", null));
        await FinishAsync(await DeployAsync(http, new()));
        Assert.Equal([made], (await LastAsync()).Release!.Passwords);
    }

    private Task<AzureApplicationInput> LastAsync() => InDatabaseAsync(async db => PortalJson.Decode<AzureApplicationInput>(await db.CloudOperations
        .Where(row => row.OrganizationId == Acme.Id && row.Kind == CloudOperationKind.Application).OrderByDescending(row => row.RequestedUtc).Select(row => row.Input).FirstAsync(Stop))!);

    [Fact]
    public async Task What_cannot_be_deployed_is_refused_with_a_reason()
    {
        using var http = await PipelineAsync();
        await SaveAsync(http, Shop);
        async Task WrongAsync(string code, DeployApplication input, HttpStatusCode status = HttpStatusCode.BadRequest)
        {
            foreach (var address in new[] { "check", "deploy" }) await RefusedAsync(await http.PostAsJsonAsync($"{Demo}/{address}", input, Stop), status, code);
        }
        await WrongAsync("unknown-version", new(Version: 2), HttpStatusCode.NotFound);
        await WrongAsync("invalid-public-service", new(PublicService: "jobs"));
        await WrongAsync("invalid-public-service", new(PublicService: "web", Private: true));
        await RefusedAsync(await SendAsync(http, "POST", Demo + "/rollback"), HttpStatusCode.Conflict, "not-deployed");
        await SaveAsync(http, Shop.Replace("Color: blue", "Color:"));
        await WrongAsync("missing-setting", new());

        await EnvironmentAsync("Old place", connected: false);
        await RefusedAsync(await SendAsync(http, "POST", Demo.Replace("demo", "old-place") + "/deploy"), HttpStatusCode.Conflict, "not-connected");
    }

    [Fact]
    public async Task A_repeated_rollback_is_refused_also_when_both_deployments_have_the_same_version()
    {
        using var http = await PipelineAsync();
        await SaveAsync(http, Shop);
        await FinishAsync(await DeployAsync(http, new(Secrets: Key("old"))));
        var second = await DeployAsync(http, new(Secrets: Key("new")));
        await FinishAsync(second);
        // A deployment that failed brought nothing, so there is nothing of it to undo.
        var failed = await DeployAsync(http, new());
        await FinishAsync(failed, error: "web didn't start.");
        await RefusedAsync(await http.PostAsJsonAsync(Demo + "/rollback", new RollBackApplication(failed.Id), Stop), HttpStatusCode.Conflict, "changed");
        Assert.Equal(second.Id, (await http.GetFromJsonAsync<Deployment>(Demo, Stop))!.BroughtBy);

        await FinishAsync(await ChangeAsync(http, "rollback", new RollBackApplication(second.Id)));
        await RefusedAsync(await http.PostAsJsonAsync(Demo + "/rollback", new RollBackApplication(second.Id), Stop), HttpStatusCode.Conflict, "changed");
    }

    [Fact]
    public async Task A_registry_that_does_not_answer_is_not_the_fault_of_the_application()
    {
        using var http = await PipelineAsync();
        await SaveAsync(http, Shop.Replace("acme/web", "acme/busy"));
        foreach (var (registry, status, code) in RegistryTrouble)
        {
            Portal.Images.Trouble["acme/busy"] = registry;
            foreach (var address in new[] { "check", "deploy" }) await RefusedAsync(await SendAsync(http, "POST", $"{Demo}/{address}"), status, code);
        }
    }

    [Theory]
    [InlineData("deploy", """{ "verison": 1 }""")]
    [InlineData("rollback", """{ "form": "5b0f1a9e-6a0c-4f0e-9d0a-0b8f6f1c2d3e" }""")]
    [InlineData("remove", """{ "from": 1 }""")]
    public async Task A_misspelled_field_is_refused(string address, string body)
    {
        using var http = await PipelineAsync();
        await SaveAsync(http, Shop);
        await RefusedAsync(await http.PostAsync($"{Demo}/{address}", new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Stop), HttpStatusCode.BadRequest, "invalid-request");
    }

    [Fact]
    public async Task What_a_failed_first_deployment_left_behind_can_be_removed()
    {
        using var http = await PipelineAsync();
        await SaveAsync(http, Shop);
        await FinishAsync(await DeployAsync(http, new(Secrets: Key("one"))), error: "web didn't start.");
        var runs = (await http.GetFromJsonAsync<Deployment>(Demo, Stop))!;
        Assert.Equal((null, ChangeStatus.Failed, "web didn't start."), (runs.Version, runs.LastChange.Status, runs.LastChange.Error));
        await RefusedAsync(await SendAsync(http, "POST", Demo + "/rollback"), HttpStatusCode.Conflict, "not-deployed");
        await FinishAsync(await ChangeAsync(http, "remove", new RemoveApplication()));
        await RefusedAsync(await http.GetAsync(Demo, Stop), HttpStatusCode.NotFound, "not-deployed");
    }

    [Fact]
    public async Task A_key_only_deploys_where_it_may()
    {
        using var http = await PipelineAsync();
        await SaveAsync(http, Shop);
        await EnvironmentAsync("Production");
        using var limited = await KeyAsync("limited", [Permission.ApplicationsRead, Permission.ApplicationsDeploy], environments: ["demo"]);
        using var reader = await KeyAsync("reader", [Permission.ApplicationsRead]);
        var production = Demo.Replace("demo", "production");
        foreach (var address in new[] { "check", "deploy", "rollback", "remove" })
        {
            await RefusedAsync(await SendAsync(limited, "POST", $"{production}/{address}"), HttpStatusCode.NotFound, "unknown-environment");
            await RefusedAsync(await SendAsync(reader, "POST", $"{Demo}/{address}"), HttpStatusCode.Forbidden, "missing-permission");
        }
        await RefusedAsync(await limited.GetAsync(production + "/changes", Stop), HttpStatusCode.NotFound, "unknown-environment");
        Assert.Equal(ChangeStatus.Running, (await DeployAsync(limited, new(Secrets: Key("one")))).Status);

        // The number of a change opens nothing under another address.
        var change = Assert.Single((await http.GetFromJsonAsync<DeploymentChange[]>(Demo + "/changes", Stop))!);
        await RefusedAsync(await http.GetAsync($"{production}/changes/{change.Id}", Stop), HttpStatusCode.NotFound, "unknown-change");
    }

    private async Task<HttpClient> PipelineAsync()
    {
        await EnvironmentAsync("Demo");
        return await KeyAsync("pipeline", [Permission.ApplicationsRead, Permission.ApplicationsEdit, Permission.ApplicationsDeploy]);
    }

    private static Dictionary<string, Dictionary<string, string>> Key(string value) => new() { ["web"] = new() { ["ApiKey"] = value } };

    private static async Task SaveAsync(HttpClient http, string file) => (await http.PostAsJsonAsync("/api/v1/applications", new SaveApplication(file), Stop)).EnsureSuccessStatusCode();

    private static async Task<PlannedDeployment> CheckAsync(HttpClient http, DeployApplication input)
    {
        var answer = await http.PostAsJsonAsync(Demo + "/check", input, Stop);
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Stop));
        return (await answer.Content.ReadFromJsonAsync<PlannedDeployment>(Stop))!;
    }

    private static Task<DeploymentChange> DeployAsync(HttpClient http, DeployApplication input) => ChangeAsync(http, "deploy", input);

    /// <param name="input">Null sends no body at all.</param>
    private static async Task<DeploymentChange> ChangeAsync(HttpClient http, string what, object? input)
    {
        var answer = await http.PostAsync($"{Demo}/{what}", input is null ? null : JsonContent.Create(input), Stop);
        Assert.True(answer.StatusCode == HttpStatusCode.Accepted, await answer.Content.ReadAsStringAsync(Stop));
        return (await answer.Content.ReadFromJsonAsync<DeploymentChange>(Stop))!;
    }

    private Task FinishAsync(DeploymentChange change, AzureApplicationProgress? progress = null, string? error = null) => InDatabaseAsync(async db =>
    {
        var row = await db.CloudOperations.SingleAsync(row => row.Id == change.Id, Stop);
        (row.Status, row.ActiveTarget, row.CompletedUtc) = (error is null ? CloudOperationStatus.Succeeded : CloudOperationStatus.Failed, null, DateTime.UtcNow);
        (row.Error, row.Result) = (error, PortalJson.Encode(progress ?? new([])));
        return await db.SaveChangesAsync(Stop);
    });
}
