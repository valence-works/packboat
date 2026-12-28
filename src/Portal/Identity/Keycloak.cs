using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CShells.Features;
using Microsoft.AspNetCore.WebUtilities;

namespace Nuplane.Portal.Identity;

/// <summary>Lets Packboat make accounts in Keycloak for people who are invited. Signing in with Keycloak works without it.</summary>
[ShellFeature("Keycloak")]
public sealed class KeycloakFeature : IShellFeature
{
    /// <inheritdoc />
    public void ConfigureServices(IServiceCollection services) => services.AddHttpClient<IInvitationAccounts, KeycloakAccounts>().RemoveAllLoggers()
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

    /// <summary>Without this check, people get an invitation but no account, and nobody notices.</summary>
    internal static void RequireWhenConfigured(IServiceProvider shell, IConfiguration configuration)
    {
        if (configuration["InvitationEmail:KeycloakClientSecret"] is { Length: > 0 } && configuration["InvitationEmail:PortalOrigin"] is { Length: > 0 } &&
            !shell.GetRequiredService<IServiceProviderIsService>().IsService(typeof(IInvitationAccounts)))
            throw new InvalidOperationException("Set CShells:Shells:api:Features:Keycloak to true to make accounts for people who are invited, or remove InvitationEmail:KeycloakClientSecret.");
    }
}

internal sealed class KeycloakAccounts(HttpClient http, IConfiguration configuration, TimeProvider clock) : IInvitationAccounts
{
    private const string ManagerClient = "nuplane-invitations";
    private const string Provisioned = "nuplane-invite-provisioned";
    private const string UpdatePassword = "UPDATE_PASSWORD";

    public async Task<bool> InviteAsync(string email, Uri returnTo, DateTime expiresUtc, CancellationToken ct)
    {
        await SignInAsync(ct);
        var user = await FindAccountAsync(email, ct) ?? await CreateAccountAsync(email, ct);
        if (!await NeedsPasswordAsync(user, ct)) return false;

        var lifespan = Math.Clamp((int)(expiresUtc - clock.GetUtcNow().UtcDateTime).TotalSeconds, 1, 1800);
        var path = QueryHelpers.AddQueryString(AdminPath($"users/{Uri.EscapeDataString(user.Id)}/execute-actions-email"),
            new Dictionary<string, string?> { ["client_id"] = ManagerClient, ["redirect_uri"] = returnTo.AbsoluteUri, ["lifespan"] = lifespan.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        // Whoever opens the link has this mailbox. Keycloak 26.8 and later only record that when it is one of the actions, and an invitation needs it.
        using var sent = await http.PutAsJsonAsync(path, new[] { "VERIFY_EMAIL", UpdatePassword }, ct);
        sent.EnsureSuccessStatusCode();
        return true;
    }

    private async Task SignInAsync(CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = ManagerClient,
            ["client_secret"] = configuration["InvitationEmail:KeycloakClientSecret"] is { Length: > 0 } secret ? secret : throw new InvalidOperationException("Set InvitationEmail:KeycloakClientSecret.")
        });
        using var response = await http.PostAsync(Authority + "/protocol/openid-connect/token", form, ct);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (!body.TryGetProperty("access_token", out var access) || access.GetString() is not { Length: > 0 } accessToken)
            throw new InvalidOperationException("Keycloak did not issue an invitation service token.");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
    }

    private async Task<Account?> FindAccountAsync(string email, CancellationToken ct)
    {
        var path = QueryHelpers.AddQueryString(AdminPath("users"),
            new Dictionary<string, string?> { ["email"] = email, ["exact"] = "true", ["max"] = "2" });
        var matches = await http.GetFromJsonAsync<Account[]>(path, ct) ?? [];
        return matches.SingleOrDefault(user => string.Equals(user.Email, email, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<Account> CreateAccountAsync(string email, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync(AdminPath("users"), new
        {
            Username = email.ToLowerInvariant(), Email = email, Enabled = true, EmailVerified = false,
            RequiredActions = new[] { UpdatePassword },
            Attributes = new Dictionary<string, string[]> { [Provisioned] = ["true"] }
        }, ct);
        if (response.StatusCode != HttpStatusCode.Conflict)
            response.EnsureSuccessStatusCode();
        var account = await FindAccountAsync(email, ct)
            ?? throw new InvalidOperationException("The invited Keycloak account could not be resolved.");
        if (response.IsSuccessStatusCode && !IsInvitationAccount(account))
            throw new InvalidOperationException("Keycloak did not persist the invitation provisioning marker.");
        return account;
    }

    private async Task<bool> NeedsPasswordAsync(Account user, CancellationToken ct)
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
        var authority = new Uri(Authority);
        var segments = authority.AbsolutePath.Trim('/').Split('/');
        if (segments is not ["realms", { Length: > 0 } realm])
            throw new InvalidOperationException("Set Identity:Authority to a Keycloak realm URL.");
        return new Uri(authority, "/admin/realms/" + realm + "/" + path).AbsoluteUri;
    }

    private string Authority => configuration.Authority() ?? throw new InvalidOperationException("Set Identity:Authority.");

    private sealed record Account(string Id, string? Email, string[]? RequiredActions, Dictionary<string, string[]>? Attributes);
}
