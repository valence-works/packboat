using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Identity;

public sealed class WithoutWebsiteTests
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Packboat_works_with_only_keys_and_nobody_who_signs_people_in()
    {
        await using var portal = new PortalHost { Website = false };
        var organization = new Organization { Id = Guid.NewGuid(), Name = "Acme", Slug = "acme" };
        await portal.SaveAsync(organization);
        await using var scope = portal.Services.CreateAsyncScope();
        var (key, _) = await Keys.CreateAsync(scope.ServiceProvider.GetRequiredService<PortalDb>(), organization.Id, new("robot", [Permission.ApplicationsRead, Permission.AccessManage]), Permission.All, "the server", DateTime.UtcNow, Stop);
        var client = portal.CreateClient(new() { AllowAutoRedirect = false });

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", Stop)).StatusCode);
        Assert.Contains("/api/v1", await client.GetStringAsync("/", Stop));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/applications", Stop)).StatusCode);
        foreach (var address in new[] { "/api/session", "/api/organizations", "/auth/login", "/signin-oidc", "/invite/return", "/index.html" })
            Assert.Equal((address, HttpStatusCode.NotFound), (address, (await client.GetAsync(address, Stop)).StatusCode));

        client.DefaultRequestHeaders.Authorization = new("Bearer", key!.Secret);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/applications", Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v1/keys", new { name = "second", permissions = new[] { Permission.ApplicationsRead } }, Stop)).StatusCode);
    }

    [Fact]
    public async Task A_website_without_a_provider_doesnt_start_and_says_what_to_do()
    {
        await using var portal = new PortalHost { More = new() { ["Identity:Authority"] = "" } };
        var error = Assert.Throws<InvalidOperationException>(() => portal.CreateClient());
        Assert.Contains("Portal:Website", error.Message);
    }
}
