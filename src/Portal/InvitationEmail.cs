using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal sealed class InvitationEmail(IConfiguration configuration, IHttpClientFactory clients,
    TimeProvider clock, ILogger<InvitationEmail> logger)
{
    internal const string ManagerClient = "nuplane-invitations";
    internal const string ReturnPath = "/invite/return";
    private const string Provisioned = "nuplane-invite-provisioned";
    private const string UpdatePassword = "UPDATE_PASSWORD";
    private readonly IConfiguration settings = configuration.GetSection("InvitationEmail");

    internal bool Enabled => !string.IsNullOrWhiteSpace(settings["PortalOrigin"]);

    internal async Task<bool> SendAsync(OrganizationInvitation invitation, string organization, string token, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            var portal = new Uri(Required("PortalOrigin"));
            if ((portal.Scheme != Uri.UriSchemeHttps && !(portal.Scheme == Uri.UriSchemeHttp && portal.IsLoopback)) ||
                !string.IsNullOrEmpty(portal.UserInfo) || portal.PathAndQuery != "/" || !string.IsNullOrEmpty(portal.Fragment))
                throw new InvalidOperationException("Set InvitationEmail:PortalOrigin to a trusted origin.");

            using var http = clients.CreateClient(nameof(InvitationEmail));
            await SignInAsync(http, timeout.Token);
            var user = await FindAccountAsync(http, invitation.Email, timeout.Token);
            if (user is null)
                user = await CreateAccountAsync(http, invitation.Email, timeout.Token);

            if (await NeedsPasswordAsync(http, user, timeout.Token))
            {
                var returnUrl = new Uri(portal, ReturnPath + "/#invite=" + token).AbsoluteUri;
                var lifespan = Math.Clamp((int)(invitation.ExpiresUtc - clock.GetUtcNow().UtcDateTime).TotalSeconds, 1, 1800);
                var path = QueryHelpers.AddQueryString(AdminPath($"users/{Uri.EscapeDataString(user.Id)}/execute-actions-email"),
                    new Dictionary<string, string?> { ["client_id"] = ManagerClient, ["redirect_uri"] = returnUrl, ["lifespan"] = lifespan.ToString(System.Globalization.CultureInfo.InvariantCulture) });
                // Whoever opens the link has this mailbox. Keycloak 26.8 and later only record that when it is one of the actions, and an invitation needs it.
                using var sent = await http.PutAsJsonAsync(path, new[] { "VERIFY_EMAIL", UpdatePassword }, timeout.Token);
                sent.EnsureSuccessStatusCode();
            }
            else
            {
                var link = new Uri(portal, "/#invite=" + token);
                using var message = new MailMessage(new MailAddress(Required("Sender"), "Packboat"), new MailAddress(invitation.Email))
                {
                    Subject = "Your invitation to Packboat",
                    Body = $"You were invited to join {organization} in Packboat as {invitation.Role}.\n\n"
                        + $"Sign in with the email address that received this invitation.\n\n{link}\n\n"
                        + $"This invitation expires on {invitation.ExpiresUtc:yyyy-MM-dd} (UTC)."
                };
                using var smtp = new SmtpClient(Required("SmtpHost"), settings.GetValue("SmtpPort", 587))
                {
                    EnableSsl = true,
                    Credentials = new NetworkCredential(Required("SmtpUsername"), Required("SmtpPassword"))
                };
                await smtp.SendMailAsync(message, timeout.Token);
            }
            return true;
        }
        catch (Exception error) when (error is HttpRequestException or SmtpException or IOException or
            InvalidOperationException or OperationCanceledException or FormatException or JsonException)
        {
            // Invitation URLs, recipient addresses and provider credentials must not enter application logs.
            logger.LogWarning("Invitation email {InvitationId} was not confirmed ({ErrorType}, {ProviderStatus}).", invitation.Id,
                error.GetType().Name, (error as HttpRequestException)?.StatusCode);
            return false;
        }
    }

    private async Task SignInAsync(HttpClient http, CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = ManagerClient,
            ["client_secret"] = Required("KeycloakClientSecret")
        });
        using var response = await http.PostAsync(RequiredAuthority().TrimEnd('/') + "/protocol/openid-connect/token", form, ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (!body.TryGetProperty("access_token", out var access) || access.GetString() is not { Length: > 0 } accessToken)
            throw new InvalidOperationException("Keycloak did not issue an invitation service token.");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    }

    private async Task<Account?> FindAccountAsync(HttpClient http, string email, CancellationToken ct)
    {
        var path = QueryHelpers.AddQueryString(AdminPath("users"),
            new Dictionary<string, string?> { ["email"] = email, ["exact"] = "true", ["max"] = "2" });
        var matches = await http.GetFromJsonAsync<Account[]>(path, ct) ?? [];
        return matches.SingleOrDefault(user => string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<Account> CreateAccountAsync(HttpClient http, string email, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync(AdminPath("users"), new
        {
            Username = email.ToLowerInvariant(), Email = email, Enabled = true, EmailVerified = false,
            RequiredActions = new[] { UpdatePassword },
            Attributes = new Dictionary<string, string[]> { [Provisioned] = ["true"] }
        }, ct);
        if (response.StatusCode != HttpStatusCode.Conflict)
            response.EnsureSuccessStatusCode();
        var account = await FindAccountAsync(http, email, ct)
            ?? throw new InvalidOperationException("The invited Keycloak account could not be resolved.");
        if (response.IsSuccessStatusCode && !IsInvitationAccount(account))
            throw new InvalidOperationException("Keycloak did not persist the invitation provisioning marker.");
        return account;
    }

    private async Task<bool> NeedsPasswordAsync(HttpClient http, Account user, CancellationToken ct)
    {
        if (!IsInvitationAccount(user) || user.RequiredActions?.Contains(UpdatePassword, StringComparer.Ordinal) != true)
            return false;
        var credentials = await http.GetFromJsonAsync<JsonElement[]>(AdminPath($"users/{Uri.EscapeDataString(user.Id)}/credentials"), ct);
        return credentials is { Length: 0 };
    }

    private static bool IsInvitationAccount(Account user) =>
        user.Attributes?.TryGetValue(Provisioned, out var value) == true && value is ["true"];

    private string AdminPath(string path)
    {
        var authority = new Uri(RequiredAuthority());
        var segments = authority.AbsolutePath.Trim('/').Split('/');
        if (segments is not ["realms", { Length: > 0 } realm])
            throw new InvalidOperationException("Set Identity:Authority to a Keycloak realm URL.");
        return new Uri(authority, "/admin/realms/" + realm + "/" + path).AbsoluteUri;
    }

    private string Required(string key) => settings[key] is { Length: > 0 } value ? value
        : throw new InvalidOperationException($"Set InvitationEmail:{key}.");
    private string RequiredAuthority() => configuration["Identity:Authority"] ?? throw new InvalidOperationException("Set Identity:Authority.");

    private sealed record Account(string Id, string? Email, string[]? RequiredActions, Dictionary<string, string[]>? Attributes);
}
