using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Nuplane.Portal;
using Packboat.Tests.Support;

namespace Packboat.Tests.Invitations;

public sealed class InvitationEmailTests
{
    [Fact]
    public async Task Someone_new_confirms_the_address_and_chooses_a_password_with_the_same_link()
    {
        string? actions = null;
        var made = false;
        using var keycloak = new HttpClient(new RoutingHandler(request =>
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
        }));
        var email = new InvitationEmail(Settings.Of(("Identity:Authority", "https://id.example/realms/acme"), ("InvitationEmail:PortalOrigin", "https://packboat.example"),
            ("InvitationEmail:KeycloakClientSecret", "secret")), new Clients(keycloak), TimeProvider.System, NullLogger<InvitationEmail>.Instance);

        Assert.True(await email.SendAsync(new() { Email = "bo@example.com", TokenHash = "", InvitedByIssuer = "", InvitedBySubject = "", ExpiresUtc = DateTime.UtcNow.AddDays(7) },
            "Acme", "token", TestContext.Current.CancellationToken));
        Assert.Equal(["VERIFY_EMAIL", "UPDATE_PASSWORD"], JsonSerializer.Deserialize<string[]>(actions!)!);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, null, "application/json") };

    private sealed class Clients(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
}
