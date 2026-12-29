using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;
using ApplicationDefinition = Packboat.Client.ApplicationDefinition;

// The calls look as they do in a program, which has no test to stop them.
#pragma warning disable xUnit1051

namespace Packboat.Tests.Api;

/// <summary>The client against the real API. The worker isn't here, so a test says itself how a change ends.</summary>
public sealed class ClientTests(PortalHost portal) : ApiTests(portal)
{
    [Fact]
    public async Task An_application_in_CSharp_is_the_same_as_its_file()
    {
        var packboat = await PackboatAsync();
        var shop = new ApplicationDefinition("Webshop")
        {
            Services =
            {
                ["web"] = new("acme/web:1") { Port = 8080, Path = "/shop", Health = "/health", Address = "Site", Folder = "/data", User = "1000", Command = ["web", "--fast"], Restart = Restart.OnFailure,
                    Settings = { ["Currency"] = "EUR", ["Region"] = null, ["Text"] = "null", ["Site"] = "" }, Secrets = { "ApiKey" }, Passwords = { ["QUEUE_PASSWORD"] = new("queue") },
                    Connections = { ["Services__Api"] = Connect.Http("api"), ["QUEUE_HOST"] = Connect.Host("queue"), ["QUEUE"] = Connect.HostAndPort("queue", 5672) } },
                ["api"] = new("acme/api:1") { Port = 8080, Database = new("orders-db", "orders", prefix: "ORDERS_", connection: "ConnectionStrings__Orders") },
                ["queue"] = new("acme/queue:1") { Restart = Restart.Never, Database = new("content", "pages", prefix: "CONTENT_") },
                ["stats"] = new("acme/stats:1") { Database = new("orders-db", "stats") { Into = new() { Host = "DB_ADDR", Url = "DATABASE_URL" } } }
            },
            Needs = { ["orders-db"] = Database.PostgreSql, ["content"] = Database.MongoDb }
        };
        Assert.Equal(new("webshop", "Webshop", 1, true), await packboat.Applications.SaveAsync(shop, "webshop").OrThrow());
        const string file = """
            packboat: 1
            name: Webshop
            services:
              web:
                image: acme/web:1
                port: 8080
                path: /shop
                health: /health
                address: Site
                folder: /data
                user: "1000"
                command: [web, --fast]
                restart: on-failure
                settings: {Currency: EUR, Region: , Text: "null", Site: ""}
                secrets: {ApiKey: , QUEUE_PASSWORD: queue}
                connections:
                  Services__Api: {to: api, as: http}
                  QUEUE_HOST: {to: queue, as: host}
                  QUEUE: {to: queue, as: host-port, port: 5672}
              api:
                image: acme/api:1
                port: 8080
                database: {server: orders-db, name: orders, prefix: ORDERS_, connection: ConnectionStrings__Orders}
              queue:
                image: acme/queue:1
                restart: never
                database: {server: content, name: pages, prefix: CONTENT_}
              stats:
                image: acme/stats:1
                database: {server: orders-db, name: stats, into: {host: DB_ADDR, url: DATABASE_URL}}
            passwords: [queue]
            needs: {orders-db: postgresql, content: mongodb}
            """;
        Assert.False((await packboat.Applications.SaveFileAsync(file, "webshop").OrThrow()).Changed);
        Assert.Contains("image: docker.io/acme/web:1@", (await packboat.Applications.GetVersionAsync("webshop", 1).OrThrow()).File);
    }

    [Fact]
    public async Task A_deployment_waits_until_it_runs_and_a_failed_one_says_why()
    {
        var packboat = await PackboatAsync();
        await EnvironmentAsync("Demo");
        var deployment = packboat.Applications.SaveAsync(Shop()).Then(version => packboat.Applications.DeployAsync(version, "demo"));
        await EndAsync(CloudOperationStatus.Succeeded, new([new("web", AzureServiceState.Serving)], "https://shop.example/"));
        var done = await deployment.OrThrow();
        Assert.Equal((1, "https://shop.example/", ChangeStatus.Succeeded), (done.Version, done.Address, done.LastChange.Status));

        var broken = packboat.Applications.DeployAsync("shop", "demo");
        await EndAsync(CloudOperationStatus.Failed, null, "web didn't start.");
        Assert.Equal("deployment-failed: web didn't start.", await broken.Match(_ => "", error => $"{error.Code}: {error.Message}"));

        var changed = packboat.Applications.RollBackAsync("shop", "demo");
        Assert.Equal("no-previous-version", await changed.Match(_ => "", error => error.Code));
        var removal = packboat.Applications.RemoveAsync("shop", "demo");
        await EndAsync(CloudOperationStatus.Succeeded, null);
        Assert.Equal(ChangeKind.Remove, (await removal.OrThrow()).Kind);
        Assert.Equal(3, (await packboat.Applications.ListChangesAsync("shop", "demo").OrThrow()).Length);
    }

    [Fact]
    public async Task A_template_becomes_an_application_whose_check_still_says_what_a_secret_is()
    {
        var packboat = await PackboatAsync();
        await EnvironmentAsync("Demo");
        const string file = """
            packboat: 1
            name: Blog
            template:
              ask:
                web: { Title: What the blog is called, Password: At least 12 characters }
            services:
              web: { image: acme/blog:1, port: 80, path: /, settings: { Title: }, secrets: [Password] }
            """;
        Assert.Equal(new("blog", "Blog", 1, true), await packboat.Templates.SaveAsync(file, basedOn: 0).OrThrow());
        Assert.Contains(await packboat.Templates.ListAsync().OrThrow(), row => row is { Name: "blog", Source: TemplateSource.Organization });
        Assert.Equal(file, (await packboat.Templates.GetAsync("blog").OrThrow()).File);
        Assert.Null((await packboat.Templates.CheckImagesAsync("blog").OrThrow()).Single().Problem);
        var made = await packboat.Templates.UseAsync("blog", new("Blog of Ada") { Answers = new() { ["web"] = new() { ["Title"] = "Ada writes" } } }).OrThrow();
        Assert.Equal(new("blog-of-ada", "Blog of Ada", 1, true), made);
        await packboat.Templates.RemoveAsync("blog").OrThrow();
        Assert.Equal("unknown-template", await packboat.Templates.GetAsync("blog").Match(_ => "", error => error.Code));
        Assert.Equal([new("web", "Password", false, "At least 12 characters")], (await packboat.Applications.CheckAsync("blog-of-ada", "demo").OrThrow()).Secrets);
    }

    [Fact]
    public async Task The_first_failure_ends_a_chain_and_a_broken_connection_is_an_exception()
    {
        var packboat = await PackboatAsync();
        var reached = false;
        var result = await packboat.Projects.BuildAsync("nothing").Then(build =>
        {
            reached = true;
            return packboat.Applications.UseImagesAsync("webshop", new() { ["api"] = build.Image });
        });
        Assert.False(reached);
        Assert.Equal("unknown-project", Assert.IsType<Failure<SavedApplication>>(result).Error.Code);
        Assert.Equal("unknown-project", Assert.Throws<PackboatException>(() => result.OrThrow()).Error.Code);
        // A key without this permission is something that a program can explain. A key that Packboat doesn't know isn't.
        var reader = new PackboatClient(await KeyAsync("reader", [Permission.ProjectsRead]));
        Assert.Equal("missing-permission", await reader.Keys.ListAsync().Match(_ => "", error => error.Code));
        Assert.Equal("reader", (await reader.MeAsync().OrThrow()).Key.Name);
        await Assert.ThrowsAsync<PackboatException>(() => new PackboatClient(Client("packboat_wrong")).Projects.ListAsync());
        var proxy = new PackboatClient(new HttpClient(new RoutingHandler(_ => new(HttpStatusCode.BadGateway) { Content = new StringContent("<html>") })) { BaseAddress = new("https://packboat.example/") });
        Assert.Equal(HttpStatusCode.BadGateway, (await Assert.ThrowsAsync<HttpRequestException>(() => proxy.Projects.ListAsync())).StatusCode);
        // This would otherwise lead to the list of all applications.
        await Assert.ThrowsAsync<ArgumentException>(() => packboat.Applications.GetAsync(".."));
    }

    [Fact]
    public async Task A_build_goes_on_while_Packboat_restarts_and_a_failure_shows_the_end_of_the_log()
    {
        var id = Guid.NewGuid();
        var answers = new Queue<Func<HttpResponseMessage>>([
            () => Answer(Row(BuildStatus.Running), HttpStatusCode.Accepted), () => Answer(Row(BuildStatus.Running)), () => new(HttpStatusCode.BadGateway), () => throw new HttpRequestException("Refused."),
            () => Answer(new Problem("Internal Server Error", 500, "Broken.", "internal-error"), HttpStatusCode.InternalServerError), () => Answer(Row(BuildStatus.Failed) with { Error = "It failed.", CompletedAt = Noon }),
            () => new(HttpStatusCode.OK) { Content = new StringContent(string.Join('\n', Enumerable.Range(1, 30)) + "\nNU1101: Unable to find package\n") }]);
        var packboat = Follow(new HttpClient(new RoutingHandler(_ => answers.Dequeue()())) { BaseAddress = new("https://packboat.example/") });
        var error = Assert.IsType<Failure<PublishedBuild>>(await packboat.Projects.BuildAsync("webshop-api", new() { ["Webshop.Api"] = "2.4.0" })).Error;
        Assert.Equal("build-failed", error.Code);
        Assert.StartsWith("It failed.\n  12\n", error.Message);
        Assert.EndsWith("\n  NU1101: Unable to find package", error.Message);

        Build Row(BuildStatus status) => new(id, status, BuildStep.Resolve, "pipeline (key)", Noon, null, [], [], null, null);
        static HttpResponseMessage Answer<T>(T body, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = JsonContent.Create(body, status == HttpStatusCode.InternalServerError ? new MediaTypeHeaderValue("application/problem+json") : null) };
    }

    [Fact]
    public async Task Waiting_ends_at_a_word_from_a_newer_Packboat_and_survives_a_connection_that_hangs()
    {
        var id = Guid.NewGuid();
        var looks = 0;
        var http = new HttpClient(new HangingHandler(request => request.Method == HttpMethod.Post ? Json("running", null) : ++looks == 1 ? null : Json("cancelled", "2026-12-26T12:00:00Z"))) { BaseAddress = new("https://packboat.example/") };
        var packboat = new PackboatClient(new Connection(http) { Pause = TimeSpan.Zero, LookTime = TimeSpan.FromMilliseconds(500) });
        var change = await packboat.Applications.RemoveAsync("shop", "demo");
        Assert.Equal(("removal-failed", 2), (Assert.IsType<Failure<DeploymentChange>>(change).Error.Code, looks));

        HttpResponseMessage Json(string status, string? completed) => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { id, kind = "remove", status, requestedBy = "pipeline (key)", requestedAt = "2026-12-26T11:00:00Z", completedAt = completed, services = Array.Empty<object>(), changedOutside = Array.Empty<string>() })
        };
    }

    [Fact]
    public async Task Waiting_stops_when_you_cancel_or_when_nothing_answers_any_more()
    {
        var http = new HttpClient(new HangingHandler(request => request.Method == HttpMethod.Post ? new(HttpStatusCode.Accepted) { Content = JsonContent.Create(new Build(Guid.NewGuid(), BuildStatus.Running, BuildStep.Resolve, "", Noon, null, [], [], null, null)) } : null)) { BaseAddress = new("https://packboat.example/") };
        var impatient = new PackboatClient(new Connection(http) { Pause = TimeSpan.Zero, LookTime = TimeSpan.FromMilliseconds(20), Patience = TimeSpan.FromMilliseconds(100) });
        Assert.Contains("doesn't answer any more", (await Assert.ThrowsAsync<HttpRequestException>(() => impatient.Projects.BuildAsync("webshop-api"))).Message);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Follow(http).Projects.BuildAsync("webshop-api", ct: cancel.Token));
        // A timeout isn't something that the caller cancelled.
        http = new HttpClient(new HangingHandler(_ => null)) { BaseAddress = new("https://packboat.example/"), Timeout = TimeSpan.FromMilliseconds(20) };
        await Assert.ThrowsAsync<HttpRequestException>(() => new PackboatClient(http).Projects.ListAsync());
    }

    [Fact]
    public async Task An_answer_from_something_else_is_an_exception_and_secrets_stay_out_of_text()
    {
        var page = new PackboatClient(new HttpClient(new RoutingHandler(_ => new(HttpStatusCode.OK) { Content = new StringContent("<html>", new MediaTypeHeaderValue("text/html")) })) { BaseAddress = new("https://packboat.example/") });
        Assert.Contains("isn't from Packboat's API", (await Assert.ThrowsAsync<HttpRequestException>(() => page.Projects.ListAsync())).Message);
        var moved = new HttpResponseMessage(HttpStatusCode.PermanentRedirect) { Headers = { Location = new("https://other.example/") } };
        var elsewhere = new PackboatClient(new HttpClient(new RoutingHandler(_ => moved)) { BaseAddress = new("https://packboat.example/") });
        Assert.Contains("points to https://other.example/", (await Assert.ThrowsAsync<HttpRequestException>(() => elsewhere.Projects.ListAsync())).Message);
        Assert.False(PackboatClient.Handler().AllowAutoRedirect);
        Assert.Equal("no-file", await page.Projects.UploadPackageAsync("webshop-api", "nothing.nupkg").Match(_ => "", error => error.Code));

        var large = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.nupkg");
        try
        {
            using (var file = File.Create(large)) file.SetLength(32 * 1024 * 1024 + 1);
            Assert.Equal("invalid-package", await page.Projects.UploadPackageAsync("webshop-api", large).Match(_ => "", error => error.Code));
        }
        finally { File.Delete(large); }

        var made = new Success<CreatedKey>(new(new("pipeline", "packboat_AAAAAAAA", [], null, null, "the server", Noon, Noon, null), "packboat_hidden"));
        Assert.DoesNotContain("hidden", made.ToString());
        var seen = "";
        made.Match(key => seen = key.Secret, _ => Assert.Fail());
        Assert.Equal("packboat_hidden", seen);
        Assert.Equal("look-first", await Task.FromResult<Result<CreatedKey>>(made).Then(_ => Result.Fail<Build>("look-first", "Look.")).Match(_ => "", error => error.Code));
    }

    [Fact]
    public async Task Match_waits_for_async_code()
    {
        var (worked, failed) = (Task.FromResult<Result<int>>(new Success<int>(1)), Result.Fail<int>("no", "No."));
        var seen = new List<string>();
        await worked.Match(async value => { await Task.Delay(50); seen.Add($"{value}"); }, async _ => await Task.CompletedTask);
        await failed.Match(async _ => await Task.CompletedTask, async error => { await Task.Delay(50); seen.Add(error.Code); });
        // The ordinary forms still mean what they did.
        await worked.Match(value => seen.Add($"{value}"), error => throw new InvalidOperationException(error.Code));
        await worked.Match(_ => { }, _ => { });
        Assert.Equal(["1", "no", "1"], seen);
        Assert.Equal(2, await worked.Match(async value => { await Task.Delay(1); return value + 1; }, async _ => { await Task.Delay(1); return 0; }));
        Assert.Equal(2, await worked.Match(value => value + 1, _ => throw new InvalidOperationException()));
    }

    [Fact]
    public async Task Keys_can_be_made_and_revoked()
    {
        var packboat = new PackboatClient(await KeyAsync("admin", Permission.All));
        var made = await packboat.Keys.CreateAsync(new("pipeline", [Permission.ApplicationsRead])).OrThrow();
        Assert.Equal("pipeline", (await new PackboatClient(Client(made.Secret)).MeAsync().OrThrow()).Key.Name);
        await packboat.Keys.RevokeAsync("pipeline").OrThrow();
        Assert.Equal(["admin"], (await packboat.Keys.ListAsync().OrThrow()).Select(key => key.Name));
    }

    [Fact]
    public void Every_answer_can_be_read_without_reflection()
    {
        // The compiler doesn't notice when one is missing, and then a C# file without a project fails on it.
        var answers = typeof(PackboatClient).Assembly.GetTypes().Where(type => type.Name.EndsWith("Calls", StringComparison.Ordinal))
            .SelectMany(type => type.GetMethods()).Where(method => method.Name.EndsWith("Async", StringComparison.Ordinal))
            .Select(method => method.ReturnType.GetGenericArguments()[0].GetGenericArguments()[0])
            .Except([typeof(string), typeof(Nothing), typeof(PublishedBuild)]).ToArray();
        Assert.True(answers.Length > 10);
        // The portal refuses unknown fields in what programs send.
        var requests = typeof(PackboatClient).Assembly.GetTypes().Where(type => type.IsDefined(typeof(System.Text.Json.Serialization.JsonUnmappedMemberHandlingAttribute), false)).ToArray();
        Assert.True(requests.Length > 5);
        Assert.All([.. answers, .. requests], type => Assert.NotNull(JsonTypes.Default.GetTypeInfo(type)));
    }

    [Fact]
    public void An_app_gets_a_client_that_only_sends_its_key_over_HTTPS()
    {
        Assert.NotNull(Create("https://packboat.example.com"));
        Assert.NotNull(Create("http://localhost:5000"));
        foreach (var wrong in new[] { "http://packboat.example.com", "packboat.example.com", "https://packboat.example.com?a=b", "" }) Assert.Throws<ArgumentException>(() => Create(wrong));
        foreach (var wrong in new[] { "http://packboat.example.com/", "https://example.com/packboat" }) Assert.Throws<ArgumentException>(() => new PackboatClient(new HttpClient { BaseAddress = new(wrong) }));

        static PackboatClient Create(string address)
        {
            var services = new ServiceCollection();
            services.AddPackboat(options => (options.Address, options.Key) = (address, "packboat_x"));
            using var provider = services.BuildServiceProvider();
            return provider.GetRequiredService<PackboatClient>();
        }
    }

    [Fact]
    public void An_app_keeps_its_own_handler_and_no_client_follows_another_address()
    {
        using var own = new SocketsHttpHandler();
        var services = new ServiceCollection().ConfigureHttpClientDefaults(http => http.ConfigurePrimaryHttpMessageHandler(() => own));
        var name = services.AddPackboat(_ => { }).Name;
        Assert.Same(own, Primary(services, name));
        Assert.False(own.AllowAutoRedirect);

        var plain = new ServiceCollection();
        Assert.False(Assert.IsType<SocketsHttpHandler>(Primary(plain, plain.AddPackboat(_ => { }).Name)).AllowAutoRedirect);

        static HttpMessageHandler Primary(IServiceCollection services, string name)
        {
            using var provider = services.BuildServiceProvider();
            var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(name);
            while (handler is DelegatingHandler { InnerHandler: { } inner }) handler = inner;
            return handler;
        }
    }

    private static ApplicationDefinition Shop() => new("Shop") { Services = { ["web"] = new("acme/web:1") { Port = 80, Path = "/" } } };

    private async Task<PackboatClient> PackboatAsync() =>
        Follow(await KeyAsync("pipeline", [Permission.ApplicationsRead, Permission.ApplicationsEdit, Permission.ApplicationsDeploy, Permission.ImagesBuild, Permission.ImagesPublish]));

    private static PackboatClient Follow(HttpClient http) => new(new Connection(http) { Pause = TimeSpan.FromMilliseconds(20) });

    private async Task EndAsync(CloudOperationStatus status, AzureApplicationProgress? progress, string? error = null)
    {
        for (var attempt = 0; ; attempt++)
        {
            var changed = await InDatabaseAsync(db => db.CloudOperations.Where(row => row.OrganizationId == Acme.Id && row.Kind == CloudOperationKind.Application && row.CompletedUtc == null)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, status).SetProperty(row => row.CompletedUtc, DateTime.UtcNow).SetProperty(row => row.ActiveTarget, (string?)null)
                    .SetProperty(row => row.Error, error).SetProperty(row => row.Result, PortalJson.Encode(progress ?? new AzureApplicationProgress([], null))), Stop));
            if (changed == 1) return;
            Assert.True(attempt < 100, "The change never started.");
            await Task.Delay(50, Stop);
        }
    }

    /// <summary>Never answers when there is no answer.</summary>
    private sealed class HangingHandler(Func<HttpRequestMessage, HttpResponseMessage?> route) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (route(request) is { } answer) return answer;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException();
        }
    }
}
