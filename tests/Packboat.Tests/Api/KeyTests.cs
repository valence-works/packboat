using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;
using Organization = Nuplane.Portal.Persistence.Organization;

namespace Packboat.Tests.Api;

public sealed class KeyTests(PortalHost portal) : ApiTests(portal)
{
    [Fact]
    public async Task A_key_shows_who_it_is_and_when_it_was_used()
    {
        var before = DateTimeOffset.UtcNow;
        using var http = await KeyAsync("reader", [Permission.ApplicationsRead]);
        var me = (await http.GetFromJsonAsync<Me>("/api/v1/me", Stop))!;
        Assert.Equal(new(Acme.Slug, Acme.Name), me.Organization);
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
        var row = await InDatabaseAsync(db => db.ApiKeys.AsNoTracking().SingleAsync(row => row.OrganizationId == Acme.Id, Stop));
        var secret = System.Buffers.Text.Base64Url.DecodeFromChars(http.DefaultRequestHeaders.Authorization!.Parameter!.AsSpan("packboat_".Length))[16..];
        Assert.Equal(32, secret.Length);
        Assert.Equal(System.Security.Cryptography.SHA256.HashData(secret), row.SecretHash);
    }

    [Fact]
    public async Task Every_address_refuses_a_sender_without_the_right_key()
    {
        using var nobody = Portal.CreateClient();
        await Portal.SaveAsync(new Membership { OrganizationId = Acme.Id, Issuer = PortalHost.Issuer, Subject = "owner" }.Give([BuiltInRole.Owner]));
        using var owner = await Portal.SignInAsync("owner");
        owner.DefaultRequestHeaders.Remove("X-CSRF");
        var seen = 0;
        foreach (var endpoint in Portal.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints).OfType<RouteEndpoint>())
        {
            var route = "/" + endpoint.RoutePattern.RawText!.Trim('/');
            if (!route.StartsWith("/api/v1/") || route == "/api/v1/openapi.json") continue;
            var method = Assert.Single(endpoint.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods);
            var address = Regex.Replace(Regex.Replace(route.Replace("{version:int}", "1"), @"\{\w+:guid\}", Guid.Empty.ToString()), @"\{\w+\}", "nobody");
            var needed = Access.RequiredBy(endpoint);
            Assert.True(needed is not null, $"{method} {route} doesn't say which permission it needs.");
            seen++;

            await RefusedAsync(await SendAsync(nobody, method, address), HttpStatusCode.Unauthorized, "key-required");
            // Another website can make a browser send its session, but not the header that the pages of the portal add.
            await RefusedAsync(await SendAsync(owner, method, address), HttpStatusCode.Unauthorized, "key-required");
            if (needed.Length == 0) continue;
            using var others = await KeyAsync($"others-{seen}", [.. Permission.All.Except(needed)]);
            await RefusedAsync(await SendAsync(others, method, address), HttpStatusCode.Forbidden, "missing-permission");
            using var right = await KeyAsync($"right-{seen}", needed);
            Assert.NotEqual(HttpStatusCode.Forbidden, (await SendAsync(right, method, address)).StatusCode);
        }
        Assert.True(seen >= 10);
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
        using var other = await KeyAsync("pipeline", [Permission.ApplicationsRead], organization: Contoso);
        Assert.Equal(["admin"], (await admin.GetFromJsonAsync<Key[]>("/api/v1/keys", Stop))!.Select(key => key.Name));
        await RefusedAsync(await admin.DeleteAsync("/api/v1/keys/pipeline", Stop), HttpStatusCode.NotFound, "unknown-key");
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/v1/me", Stop)).StatusCode);
    }

    [Fact]
    public async Task A_key_can_make_its_successor_but_never_a_stronger_one()
    {
        using var admin = await KeyAsync("admin", [Permission.AccessManage, Permission.ApplicationsRead]);
        var answer = await admin.PostAsJsonAsync("/api/v1/keys", new CreateKey("admin-2", [Permission.AccessManage]), Stop);
        Assert.Equal(HttpStatusCode.Created, answer.StatusCode);
        var created = (await answer.Content.ReadFromJsonAsync<CreatedKey>(Stop))!;
        Assert.Equal(("admin-2", "admin (key)"), (created.Key.Name, created.Key.CreatedBy));
        using var successor = Client(created.Secret);
        Assert.Equal(["admin", "admin-2"], (await successor.GetFromJsonAsync<Key[]>("/api/v1/keys", Stop))!.Select(key => key.Name));

        await RefusedAsync(await admin.PostAsJsonAsync("/api/v1/keys", new CreateKey("strong", [Permission.ApplicationsDeploy]), Stop), HttpStatusCode.Forbidden, "missing-permission");
        await RefusedAsync(await admin.PostAsJsonAsync("/api/v1/keys", new CreateKey("admin", [Permission.ApplicationsRead]), Stop), HttpStatusCode.Conflict, "name-taken");

        // After revoking, the name is free again.
        await successor.DeleteAsync("/api/v1/keys/admin", Stop);
        Assert.Equal(HttpStatusCode.Created, (await successor.PostAsJsonAsync("/api/v1/keys", new CreateKey("admin", [Permission.AccessManage]), Stop)).StatusCode);
    }

    [Fact]
    public async Task A_key_that_manages_access_lasts_90_days_at_most()
    {
        using var admin = await KeyAsync("admin", [Permission.AccessManage, Permission.ApplicationsRead]);
        async Task<HttpResponseMessage> CreateAsync(string name, string permission, int? days) =>
            await admin.PostAsJsonAsync("/api/v1/keys", new CreateKey(name, [permission], days is { } count ? DateTimeOffset.UtcNow.AddDays(count) : null), Stop);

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
        using var nobody = Portal.CreateClient();
        var actual = JsonSerializer.Serialize(await nobody.GetFromJsonAsync<JsonElement>("/api/v1/openapi.json", Stop),
            new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }) + "\n";
        var recorded = Path.Combine(AppContext.BaseDirectory, "Api", "openapi.json");
        if (File.Exists(recorded) && await File.ReadAllTextAsync(recorded, Stop) == actual) return;
        Directory.CreateDirectory(Path.GetDirectoryName(recorded)!);
        await File.WriteAllTextAsync(recorded + ".new", actual, Stop);
        Assert.Fail($"The API changed. Compare tests/Packboat.Tests/Api/openapi.json with {recorded}.new, and replace it if the change is meant.");
    }
}
