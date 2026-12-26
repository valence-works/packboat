using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;
using Organization = Nuplane.Portal.Persistence.Organization;

namespace Packboat.Tests.Api;

/// <summary>Programs use the real API in this process with a key.</summary>
public sealed class KeyTests(PortalHost portal) : IClassFixture<PortalHost>, IAsyncLifetime
{
    // The tests share one portal, because starting it takes seconds. Each has its own organizations.
    private readonly Organization acme = new() { Id = Guid.NewGuid(), Name = "Acme Ltd", Slug = $"acme-{Guid.NewGuid():N}" };
    private readonly Organization contoso = new() { Id = Guid.NewGuid(), Name = "Contoso", Slug = $"contoso-{Guid.NewGuid():N}" };
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await portal.SaveAsync(acme, contoso);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task A_key_shows_who_it_is_and_when_it_was_used()
    {
        var before = DateTimeOffset.UtcNow;
        using var http = await KeyAsync("reader", [Permission.ApplicationsRead]);
        var me = (await http.GetFromJsonAsync<Me>("/api/v1/me", Stop))!;
        Assert.Equal(new(acme.Slug, acme.Name), me.Organization);
        Assert.Equal(("reader", "the server", null), (me.Key.Name, me.Key.CreatedBy, me.Key.LastUsedAt));
        Assert.Equal([Permission.ApplicationsRead], me.Key.Permissions);
        Assert.StartsWith(me.Key.Start, http.DefaultRequestHeaders.Authorization!.Parameter);
        Assert.InRange(me.Key.ExpiresAt, before.AddDays(365), DateTimeOffset.UtcNow.AddDays(365));

        var again = (await http.GetFromJsonAsync<Me>("/api/v1/me", Stop))!;
        Assert.InRange(again.Key.LastUsedAt!.Value, before, DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Only_a_hash_of_the_secret_is_stored()
    {
        using var http = await KeyAsync("reader", [Permission.ApplicationsRead]);
        var row = await InDatabaseAsync(db => db.ApiKeys.AsNoTracking().SingleAsync(row => row.OrganizationId == acme.Id, Stop));
        var secret = System.Buffers.Text.Base64Url.DecodeFromChars(http.DefaultRequestHeaders.Authorization!.Parameter!["packboat_".Length..])[16..];
        Assert.Equal(32, secret.Length);
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(secret), row.SecretHash);
    }

    [Fact]
    public async Task Every_address_refuses_a_sender_without_the_right_key()
    {
        using var nobody = portal.CreateClient();
        await portal.SaveAsync(new Membership { OrganizationId = acme.Id, Issuer = PortalHost.Issuer, Subject = "owner", Role = MembershipRole.Owner });
        using var owner = await portal.SignInAsync("owner");
        var seen = 0;
        foreach (var endpoint in portal.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints).OfType<RouteEndpoint>())
        {
            var route = "/" + endpoint.RoutePattern.RawText!.Trim('/');
            if (!route.StartsWith("/api/v1/") || route == "/api/v1/openapi.json") continue;
            var method = Assert.Single(endpoint.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods);
            var address = route.Replace("{name}", "nobody");
            var needed = Access.RequiredBy(endpoint);
            Assert.True(needed is not null, $"{method} {route} doesn't say which permission it needs.");
            seen++;

            await RefusedAsync(await SendAsync(nobody, method, address), HttpStatusCode.Unauthorized, "key-required");
            // The session of the browser opens the portal's pages only, so another website can't use it here.
            await RefusedAsync(await SendAsync(owner, method, address), HttpStatusCode.Unauthorized, "key-required");
            if (needed.Length == 0) continue;
            using var others = await KeyAsync($"others-{seen}", [.. Permission.All.Except(needed)]);
            await RefusedAsync(await SendAsync(others, method, address), HttpStatusCode.Forbidden, "missing-permission");
            using var right = await KeyAsync($"right-{seen}", needed);
            Assert.NotEqual(HttpStatusCode.Forbidden, (await SendAsync(right, method, address)).StatusCode);
        }
        Assert.True(seen >= 4);
    }

    [Fact]
    public async Task A_key_that_was_revoked_or_expired_or_changed_is_refused()
    {
        using var admin = await KeyAsync("admin", [Permission.AccessManage]);
        using var pipeline = await KeyAsync("pipeline", [Permission.ApplicationsRead]);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/v1/keys/pipeline", Stop)).StatusCode);
        await RefusedAsync(await pipeline.GetAsync("/api/v1/me", Stop), HttpStatusCode.Unauthorized, "key-revoked");
        await RefusedAsync(await admin.DeleteAsync("/api/v1/keys/pipeline", Stop), HttpStatusCode.NotFound, "unknown-key");

        using var old = await KeyAsync("old", [Permission.ApplicationsRead], DateTime.UtcNow.AddDays(-400));
        await RefusedAsync(await old.GetAsync("/api/v1/me", Stop), HttpStatusCode.Unauthorized, "key-expired");

        var secret = admin.DefaultRequestHeaders.Authorization!.Parameter!;
        foreach (var wrong in new[] { secret[..^2] + (secret[^2] == 'A' ? "BA" : "AA"), secret[..^4], secret[..^1] + "+", "packboat_", "packboat_...", "something" })
        {
            admin.DefaultRequestHeaders.Authorization = new("Bearer", wrong);
            await RefusedAsync(await admin.GetAsync("/api/v1/me", Stop), HttpStatusCode.Unauthorized, "key-invalid");
        }
    }

    [Fact]
    public async Task A_key_only_sees_and_changes_its_own_organization()
    {
        using var admin = await KeyAsync("admin", [Permission.AccessManage]);
        using var other = await KeyAsync("pipeline", [Permission.ApplicationsRead], organization: contoso);
        Assert.Equal(["admin"], (await admin.GetFromJsonAsync<Key[]>("/api/v1/keys", Stop))!.Select(key => key.Name));
        await RefusedAsync(await admin.DeleteAsync("/api/v1/keys/pipeline", Stop), HttpStatusCode.NotFound, "unknown-key");
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/v1/me", Stop)).StatusCode);
    }

    [Fact]
    public async Task A_key_can_make_its_successor_but_never_a_stronger_one()
    {
        using var admin = await KeyAsync("admin", [Permission.AccessManage, Permission.ApplicationsRead]);
        var answer = await admin.PostAsJsonAsync("/api/v1/keys", new NewKey("admin-2", [Permission.AccessManage]), Stop);
        Assert.Equal(HttpStatusCode.Created, answer.StatusCode);
        var created = (await answer.Content.ReadFromJsonAsync<CreatedKey>(Stop))!;
        Assert.Equal(("admin-2", "admin"), (created.Key.Name, created.Key.CreatedBy));
        using var successor = Client(created.Secret);
        Assert.Equal(["admin", "admin-2"], (await successor.GetFromJsonAsync<Key[]>("/api/v1/keys", Stop))!.Select(key => key.Name));

        await RefusedAsync(await admin.PostAsJsonAsync("/api/v1/keys", new NewKey("strong", [Permission.ApplicationsDeploy]), Stop), HttpStatusCode.Forbidden, "missing-permission");
        await RefusedAsync(await admin.PostAsJsonAsync("/api/v1/keys", new NewKey("admin", [Permission.ApplicationsRead]), Stop), HttpStatusCode.Conflict, "name-taken");

        // After revoking, the name is free again.
        await successor.DeleteAsync("/api/v1/keys/admin", Stop);
        Assert.Equal(HttpStatusCode.Created, (await successor.PostAsJsonAsync("/api/v1/keys", new NewKey("admin", [Permission.AccessManage]), Stop)).StatusCode);
    }

    [Fact]
    public async Task A_key_that_manages_access_lasts_90_days_at_most()
    {
        using var admin = await KeyAsync("admin", [Permission.AccessManage, Permission.ApplicationsRead]);
        async Task<HttpResponseMessage> CreateAsync(string name, string permission, int? days) =>
            await admin.PostAsJsonAsync("/api/v1/keys", new NewKey(name, [permission], days is { } count ? DateTimeOffset.UtcNow.AddDays(count) : null), Stop);

        var normal = (await (await CreateAsync("strong", Permission.AccessManage, null)).Content.ReadFromJsonAsync<CreatedKey>(Stop))!;
        Assert.Equal(90, Math.Round((normal.Key.ExpiresAt - normal.Key.CreatedAt).TotalDays));
        await RefusedAsync(await CreateAsync("too-long", Permission.AccessManage, 91), HttpStatusCode.BadRequest, "invalid-expiry");
        await RefusedAsync(await CreateAsync("past", Permission.ApplicationsRead, -1), HttpStatusCode.BadRequest, "invalid-expiry");
        Assert.Equal(HttpStatusCode.Created, (await CreateAsync("two-years", Permission.ApplicationsRead, 730)).StatusCode);
    }

    [Theory]
    [InlineData("""{ "name": "Not good", "permissions": ["applications:read"] }""", "invalid-name")]
    [InlineData("""{ "name": "key", "permissions": [] }""", "no-permissions")]
    [InlineData("""{ "name": "key", "permissions": [null] }""", "unknown-permission")]
    [InlineData("""{ "name": "key", "permissions": ["applications:fly"] }""", "unknown-permission")]
    [InlineData("""{ "name": "key" }""", "no-permissions")]
    [InlineData("""{ "permissions": ["applications:read"] }""", "invalid-name")]
    [InlineData("nonsense", "invalid-request")]
    [InlineData("", "invalid-request")]
    public async Task A_mistake_gets_a_code(string body, string code)
    {
        using var admin = await KeyAsync("admin", Permission.All);
        await RefusedAsync(await admin.PostAsync("/api/v1/keys", new StringContent(body, new MediaTypeHeaderValue("application/json")), Stop), HttpStatusCode.BadRequest, code);
    }

    [Fact]
    public async Task An_address_that_does_not_exist_gets_the_same_kind_of_answer()
    {
        using var admin = await KeyAsync("admin", Permission.All);
        await RefusedAsync(await admin.GetAsync("/api/v1/nothing", Stop), HttpStatusCode.NotFound, "unknown-address");
        await RefusedAsync(await admin.PutAsync("/api/v1/keys", null, Stop), HttpStatusCode.MethodNotAllowed, "wrong-method");
    }

    [Fact]
    public async Task A_key_does_not_open_the_pages_of_the_portal()
    {
        using var admin = await KeyAsync("admin", Permission.All);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/organizations", Stop)).StatusCode);
    }

    /// <summary>Programs depend on this description, so every change to it has to show up in a review.</summary>
    [Fact]
    public async Task The_description_of_the_API_is_the_recorded_one()
    {
        using var nobody = portal.CreateClient();
        var actual = JsonSerializer.Serialize(await nobody.GetFromJsonAsync<JsonElement>("/api/v1/openapi.json", Stop),
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
        var recorded = Path.Combine(AppContext.BaseDirectory, "Api", "openapi.json");
        if (File.Exists(recorded) && await File.ReadAllTextAsync(recorded, Stop) == actual) return;
        Directory.CreateDirectory(Path.GetDirectoryName(recorded)!);
        await File.WriteAllTextAsync(recorded + ".new", actual, Stop);
        Assert.Fail($"The API changed. Compare tests/Packboat.Tests/Api/openapi.json with {recorded}.new, and replace it if the change is meant.");
    }

    private async Task<HttpClient> KeyAsync(string name, string[] permissions, DateTime? now = null, Organization? organization = null)
    {
        var (created, refusal) = await InDatabaseAsync(db => Keys.CreateAsync(db, (organization ?? acme).Id, new(name, permissions), Permission.All, "the server", now ?? DateTime.UtcNow, Stop));
        Assert.Null(refusal);
        return Client(created!.Secret);
    }

    private HttpClient Client(string secret)
    {
        var http = portal.CreateClient(new() { AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Authorization = new("Bearer", secret);
        return http;
    }

    private async Task<T> InDatabaseAsync<T>(Func<PortalDb, Task<T>> work)
    {
        await using var scope = portal.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<PortalDb>());
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient http, string method, string address) =>
        http.SendAsync(new(new(method), address) { Content = method is "GET" or "DELETE" ? null : JsonContent.Create(new { }) }, Stop);

    private static async Task RefusedAsync(HttpResponseMessage answer, HttpStatusCode status, string code)
    {
        Assert.Equal(status, answer.StatusCode);
        Assert.Equal("application/problem+json", answer.Content.Headers.ContentType?.MediaType);
        Assert.True(answer.Headers.CacheControl?.NoStore);
        var problem = (await answer.Content.ReadFromJsonAsync<Problem>(Stop))!;
        Assert.Equal((code, (int)status), (problem.Code, problem.Status));
        Assert.False(string.IsNullOrWhiteSpace(problem.Detail) || string.IsNullOrWhiteSpace(problem.Title));
    }
}
