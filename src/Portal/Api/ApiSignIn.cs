using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Api;

/// <summary>Recognizes a program by the key in its Authorization header. Without one, it can also be somebody who is signed in to the portal.</summary>
internal sealed class ApiSignIn(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, PortalDb db)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public new const string Scheme = "Key";
    private const string Bearer = "Bearer ";
    private Refusal refusal = new(StatusCodes.Status401Unauthorized, "key-required", "Send a key in the header Authorization: Bearer packboat_…");

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (Request.Headers.Authorization.ToString() is not { Length: > 0 } header) return await SignInPersonAsync();
        var sent = header.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase) ? KeySecret.Read(header[Bearer.Length..].Trim()) : null;
        var key = sent is null ? null : await db.ApiKeys.AsNoTracking().SingleOrDefaultAsync(row => row.Id == sent.Value.Id, Context.RequestAborted);
        if (key is null || !CryptographicOperations.FixedTimeEquals(key.SecretHash, sent!.Value.Hash)) return Refuse("key-invalid", "This key doesn't exist.");

        var now = TimeProvider.GetUtcNow().UtcDateTime;
        if (key.RevokedUtc is not null) return Refuse(Revoked(key.Name).Code, Revoked(key.Name).Message);
        if (key.ExpiresUtc <= now) return Refuse("key-expired", $"The key {key.Name} expired on {key.ExpiresUtc:yyyy-MM-dd}.");

        // Writing it down for every request would cost more than most requests do.
        var minuteAgo = now.AddMinutes(-1);
        if (key.LastUsedUtc is null || key.LastUsedUtc < minuteAgo)
            await db.ApiKeys.Where(row => row.Id == key.Id).ExecuteUpdateAsync(set => set.SetProperty(row => row.LastUsedUtc, now), Context.RequestAborted);

        return Success(Caller.Of(key));
    }

    private async Task<AuthenticateResult> SignInPersonAsync()
    {
        // The pages of the portal always send this header.
        if (!Request.Headers.ContainsKey("X-CSRF")) return AuthenticateResult.NoResult();
        if (Context.User.Identity is not { IsAuthenticated: true }) return Refuse("signed-out", "Your session ended. Sign in again.");
        // Another website can make a browser send its cookie, but not this header. What changes something also needs the right token in it.
        if (!await Context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(Context)) return Refuse("session-changed", "Your session changed. Reload the page.");
        var (caller, refused) = await Caller.ReadPersonAsync(Context, Context.User, db);
        return caller is null ? Refuse(refused!.Code, refused.Message) : Success(caller);
    }

    private AuthenticateResult Success(Caller caller)
    {
        Context.Items[typeof(Caller)] = caller;
        return AuthenticateResult.Success(new(new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Name, caller.Name)], Scheme)), Scheme));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "Bearer";
        return refusal.AsResult().ExecuteAsync(Context);
    }

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        MissingPermission(PublicApi.Missing(Context)).AsResult().ExecuteAsync(Context);

    public static Refusal Revoked(string name) => new(StatusCodes.Status401Unauthorized, "key-revoked", $"The key {name} was revoked.");

    public static Refusal MissingPermission(IEnumerable<string> permissions) =>
        new(StatusCodes.Status403Forbidden, "missing-permission", $"You don't have {string.Join(" and ", permissions)}.");

    private AuthenticateResult Refuse(string code, string message)
    {
        refusal = refusal with { Code = code, Message = message };
        return AuthenticateResult.Fail(message);
    }
}
