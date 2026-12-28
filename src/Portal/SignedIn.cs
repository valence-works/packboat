using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>Remembers when someone signed in, so a session can be ended from the server. The time of the cookie itself moves along while it is used.</summary>
internal static class SignedIn
{
    private const string At = "signed_in_at", With = "signed_in_with", As = "signed_in_as";

    public static void Mark(ClaimsIdentity identity, string authority, string client, DateTimeOffset now) =>
        identity.AddClaims([new(At, now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)), new(With, authority), new(As, client)]);

    public static async Task RejectEndedAsync(CookieValidatePrincipalContext context, string authority, string client)
    {
        var db = context.HttpContext.RequestServices.GetRequiredService<PortalDb>();
        if (context.Principal is null || IsWith(context.Principal, authority, client) && !await IsEndedAsync(db, context.Principal, context.HttpContext.RequestAborted)) return;
        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// Whoever may no longer sign in with the provider of before must not stay signed in. The same goes for another registration there, because some providers
    /// then give everyone another ID. A session from before this was remembered only has the issuer.
    /// </summary>
    internal static bool IsWith(ClaimsPrincipal person, string authority, string client) =>
        (person.FindFirstValue(With) ?? person.FindFirstValue(PortalFeature.IssuerClaim))?.TrimEnd('/') == authority && (person.FindFirstValue(As) ?? client) == client;

    internal static async Task<bool> IsEndedAsync(PortalDb db, ClaimsPrincipal person, CancellationToken ct)
    {
        var subject = person.FindFirstValue("sub");
        var ended = await db.EndedSessions.Where(row => row.Subject == subject).Select(row => (DateTime?)row.EndedUtc).SingleOrDefaultAsync(ct);
        // A session from before this time was remembered is an old one.
        return ended is { } moment && (!long.TryParse(person.FindFirstValue(At), CultureInfo.InvariantCulture, out var at) ||
            DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime <= moment);
    }
}
