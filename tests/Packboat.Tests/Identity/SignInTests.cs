using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Identity;

/// <summary>Someone who was invited signs in with a provider, from the first page to joining the organization.</summary>
public sealed class SignInTests
{
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("the standard claim", null, """{"email":"bo@example.com","email_verified":true}""", null, true)]
    [InlineData("an address that nobody checked", null, """{"email":"bo@example.com","email_verified":false}""", null, false)]
    [InlineData("a provider that says nothing", null, """{"email":"bo@example.com"}""", null, false)]
    [InlineData("Entra", "xms_edov", """{"email":"bo@example.com","xms_edov":true}""", null, true)]
    [InlineData("Entra, which can also say it like this", "xms_edov", """{"email":"bo@example.com","xms_edov":"1"}""", null, true)]
    [InlineData("the claim that isn't the chosen one", "xms_edov", """{"email":"bo@example.com","email_verified":true}""", null, false)]
    [InlineData("a provider that keeps the ID token small", null, "{}", """{"email":"bo@example.com","email_verified":true}""", true)]
    [InlineData("a provider that contradicts itself", null, """{"email":"bo@example.com"}""", """{"email":"other@example.com","email_verified":true}""", false)]
    public async Task Someone_joins_with_the_verified_address_that_was_invited(string _, string? claim, string token, string? userInfo, bool joins)
    {
        using var provider = new SimulatedProvider(Claims(token)!, Claims(userInfo));
        await using var portal = new PortalHost
        {
            Provider = provider,
            More = new() { ["Identity:VerifiedEmailClaim"] = claim ?? "", ["Identity:ReadUserInfo"] = userInfo is null ? "false" : "true" }
        };
        var secret = await InviteAsync(portal);
        var browser = await provider.SignInAsync(portal);
        await StartSessionAsync(browser);

        var answer = await browser.PostAsJsonAsync("/api/invitations/redeem", new { Token = secret }, Stop);

        Assert.Equal(joins ? HttpStatusCode.OK : HttpStatusCode.Forbidden, answer.StatusCode);
    }

    [Fact]
    public async Task Signing_out_works_with_a_provider_that_has_no_address_for_it()
    {
        using var provider = new SimulatedProvider(Claims("{}")!);
        await using var portal = new PortalHost { Provider = provider };
        var browser = await provider.SignInAsync(portal);
        await StartSessionAsync(browser);

        var answer = await browser.PostAsync("/auth/logout", null, Stop);

        Assert.Equal((HttpStatusCode.Redirect, "/"), (answer.StatusCode, answer.Headers.Location?.OriginalString));
        Assert.Equal(HttpStatusCode.Unauthorized, (await browser.GetAsync("/api/session", Stop)).StatusCode);
    }

    [Theory]
    [InlineData("Authority", "https://another.test", HttpStatusCode.Unauthorized)]
    [InlineData("ClientId", "another-registration", HttpStatusCode.Unauthorized)]
    [InlineData("ClientSecret", "a-new-secret", HttpStatusCode.OK)]
    public async Task Another_provider_or_registration_ends_the_sessions_of_the_one_before(string setting, string value, HttpStatusCode after)
    {
        using var provider = new SimulatedProvider(Claims("{}")!);
        await using var portal = new PortalHost { Provider = provider };
        var browser = await provider.SignInAsync(portal);
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/api/session", Stop)).StatusCode);

        portal.Services.GetRequiredService<IConfiguration>()["Identity:" + setting] = value;

        Assert.Equal(after, (await browser.GetAsync("/api/session", Stop)).StatusCode);
    }

    [Fact]
    public void A_session_from_before_packboat_remembered_the_registration_ends()
    {
        var person = new ClaimsPrincipal(new ClaimsIdentity([new(PortalFeature.IssuerClaim, "https://id.example/realms/acme")]));
        Assert.False(SignedIn.IsWith(person, "https://id.example/realms/acme", "packboat"));
        SignedIn.Mark((ClaimsIdentity)person.Identity!, "https://id.example/realms/acme", "packboat", DateTimeOffset.UtcNow);
        Assert.True(SignedIn.IsWith(person, "https://id.example/realms/acme", "packboat"));
    }

    [Theory]
    [InlineData("Bo", "Bo")]
    [InlineData("pipeline (key)", null)]
    [InlineData("pipeline (KEY) ", null)]
    public void A_name_like_that_of_a_key_doesnt_get_into_the_history(string name, string? shown) =>
        Assert.Equal(shown, OrganizationAccess.DisplayName(new(new ClaimsIdentity([new("preferred_username", name)]))));

    private static async Task<string> InviteAsync(PortalHost portal)
    {
        var secret = new string('a', 43);
        var organization = new Organization { Id = Guid.NewGuid(), Name = "Acme", Slug = "acme" };
        await portal.SaveAsync(organization, new OrganizationInvitation
        {
            Id = Guid.NewGuid(), OrganizationId = organization.Id, Email = "bo@example.com", Roles = [BuiltInRole.Developer], InvitedByIssuer = PortalHost.Issuer, InvitedBySubject = "owner",
            TokenHash = Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(secret))), CreatedUtc = DateTime.UtcNow, ExpiresUtc = DateTime.UtcNow.AddDays(7)
        });
        return secret;
    }

    private static async Task StartSessionAsync(HttpClient browser)
    {
        var session = await browser.GetFromJsonAsync<JsonElement>("/api/session", Stop);
        browser.DefaultRequestHeaders.Add("X-CSRF", session.GetProperty("csrfToken").GetString());
    }

    private static Dictionary<string, object>? Claims(string? json) => json is null ? null
        : JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!.ToDictionary(row => row.Key, row => row.Value.ValueKind == JsonValueKind.String ? (object)row.Value.GetString()! : row.Value.GetBoolean());
}
