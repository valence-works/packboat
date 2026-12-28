using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Nuplane.Portal.Identity;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Invitations;

public sealed class InvitationEmailTests
{
    private const string Module = "CShells:Shells:api:Features:Keycloak";
    private static readonly Dictionary<string, string> Keycloak = new()
    {
        ["Identity:Authority"] = "https://id.example/realms/acme", ["InvitationEmail:PortalOrigin"] = "https://packboat.example", ["InvitationEmail:KeycloakClientSecret"] = "secret"
    };

    [Fact]
    public async Task Someone_new_confirms_the_address_and_chooses_a_password_with_the_same_link()
    {
        string? actions = null;
        var made = false;
        using var keycloak = new RoutingHandler(request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/realms/acme/protocol/openid-connect/token": return Json("""{"access_token":"token"}""");
                case "/admin/realms/acme/users/new/credentials": return Json("[]");
                case "/admin/realms/acme/users/new/execute-actions-email":
                    actions = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                    return new(HttpStatusCode.NoContent);
                case "/admin/realms/acme/users" when request.Method == HttpMethod.Post:
                    made = true;
                    return new(HttpStatusCode.Created);
                case "/admin/realms/acme/users":
                    return Json(made ? """[{"id":"new","email":"bo@example.com","requiredActions":["UPDATE_PASSWORD"],"attributes":{"nuplane-invite-provisioned":["true"]}}]""" : "[]");
                default: return new(HttpStatusCode.NotFound);
            }
        });
        await using var portal = new PortalHost
        {
            More = new(Keycloak) { [Module] = "true" },
            // The module registers its own way to reach Keycloak later, so this replaces it at the very end.
            Change = services => services.PostConfigure<HttpClientFactoryOptions>(nameof(IInvitationAccounts), options =>
                options.HttpMessageHandlerBuilderActions.Add(handler => handler.PrimaryHandler = keycloak))
        };
        var organization = new Organization { Id = Guid.NewGuid(), Name = "Acme", Slug = "acme" };
        await portal.SaveAsync(organization, new Membership { OrganizationId = organization.Id, Issuer = PortalHost.Issuer, Subject = "owner" }.Give([BuiltInRole.Owner]));
        var owner = await portal.SignInAsync("owner");

        owner.DefaultRequestHeaders.Add("X-Organization", organization.Slug);

        var answer = await owner.PostAsJsonAsync("/api/v1/invitations", new { email = "bo@example.com", roles = new[] { "developer" } }, TestContext.Current.CancellationToken);

        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.DoesNotContain("\"sentAt\":null", await answer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(["VERIFY_EMAIL", "UPDATE_PASSWORD"], JsonSerializer.Deserialize<string[]>(actions!)!);
    }

    [Fact]
    public async Task A_portal_that_should_make_accounts_but_cant_doesnt_start()
    {
        await using var portal = new PortalHost { More = Keycloak };
        var error = Assert.Throws<InvalidOperationException>(() => portal.CreateClient());
        Assert.Contains(Module, error.Message);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, null, "application/json") };
}
