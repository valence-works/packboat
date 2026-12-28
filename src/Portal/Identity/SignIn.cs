using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Identity;

/// <summary>
/// Signs people in with any OpenID Connect provider. Only the website uses this, because programs have keys.
/// It belongs to the server instead of a CShells feature: the session guards the whole site, and a provider sends people back to an address outside every shell.
/// </summary>
internal static class SignIn
{
    public const string EmailVerified = "email_verified";
    private const string UserName = "preferred_username";

    /// <summary>The address of the provider. Memberships refer to the issuer in its tokens, which some providers write differently.</summary>
    public static string? Authority(this IConfiguration configuration) => configuration["Identity:Authority"]?.TrimEnd('/') is { Length: > 0 } authority ? authority : null;

    /// <summary>What the provider calls this Packboat.</summary>
    private static string Client(this IConfiguration configuration) => configuration["Identity:ClientId"] is { Length: > 0 } client ? client : "nuplane-portal";

    /// <summary>What Packboat signs people in with now. After another provider or registration, everybody is a stranger.</summary>
    public static string Registration(this IConfiguration configuration) => $"{configuration.Authority()} {configuration.Client()}";

    public static void AddSignIn(this WebApplicationBuilder builder)
    {
        var (settings, local) = (builder.Configuration.GetSection("Identity"), builder.Environment.IsDevelopment());
        var authority = settings["Authority"] is { Length: > 0 } address ? address
            : throw new InvalidOperationException("Set Identity:Authority to the address of your OpenID Connect provider. To use Packboat only with keys, set Portal:Website to false.");
        if (!local && !authority.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Identity:Authority must be an HTTPS address.");
        // Not every provider says this in the standard claim. Entra has xms_edov.
        var verified = settings["VerifiedEmailClaim"] is { Length: > 0 } other ? other : EmailVerified;

        var groups = settings["GroupsClaim"] is { Length: > 0 } name ? name : "groups";

        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
            .AddCookie(options =>
            {
                options.Cookie.Name = InstallationNamespace.Of(builder.Configuration) + ".session";
                options.Cookie.HttpOnly = true;
                options.Cookie.SecurePolicy = local ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                options.Events.OnValidatePrincipal = context => SignedIn.RejectEndedAsync(context, builder.Configuration.Authority()!, builder.Configuration.Client());
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            })
            .AddOpenIdConnect(options =>
            {
                options.Authority = authority;
                options.ClientId = builder.Configuration.Client();
                options.ClientSecret = settings["ClientSecret"] ?? throw new InvalidOperationException("Set Identity:ClientSecret.");
                options.RequireHttpsMetadata = !(local && new Uri(authority).IsLoopback);
                if (settings["MetadataAddress"] is { Length: > 0 })
                {
                    // On one server the portal reads the keys and exchanges codes inside the machine. The browser and the issuer keep the public address.
                    var metadata = InternalAddress.Require(builder.Configuration, "Identity:MetadataAddress");
                    options.MetadataAddress = metadata.AbsoluteUri;
                    options.RequireHttpsMetadata = metadata.Scheme == Uri.UriSchemeHttps;
                }
                options.ResponseType = "code";
                options.UsePkce = true;
                options.MapInboundClaims = false;
                options.SaveTokens = true;
                options.Scope.Add("email");
                if (settings["GroupsScope"] is { Length: > 0 } scope) options.Scope.Add(scope);
                // Some providers, such as Duende IdentityServer, leave the email address out of the ID token.
                options.GetClaimsFromUserInfoEndpoint = settings.GetValue<bool>("ReadUserInfo");
                options.ClaimActions.MapUniqueJsonKey(UserName, UserName);
                options.ClaimActions.MapUniqueJsonKey(verified, verified);
                options.ClaimActions.MapJsonKey(groups, groups);
                options.Events.OnTokenValidated = context =>
                {
                    if (context.Principal?.Identity is ClaimsIdentity identity)
                    {
                        identity.AddClaim(new Claim(PortalFeature.IssuerClaim, context.SecurityToken.Issuer));
                        SignedIn.Mark(identity, builder.Configuration.Authority()!, builder.Configuration.Client(), TimeProvider.System.GetUtcNow());
                    }
                    return Task.CompletedTask;
                };
                options.Events.OnTicketReceived = async context =>
                {
                    // Keep the ID token for single sign-out. The portal itself uses its session cookie.
                    if (context.Properties is { } properties)
                    {
                        var idToken = properties.GetTokens().Where(token => token.Name == "id_token").ToArray();
                        properties.StoreTokens(idToken);
                    }
                    if (context.Principal?.Identity is not ClaimsIdentity identity) return;
                    SayWhetherVerified(identity, verified);
                    // Packboat writes them down, so they don't have to travel along with every request.
                    var claims = identity.FindAll(groups).ToArray();
                    foreach (var claim in claims) identity.RemoveClaim(claim);
                    await context.HttpContext.RequestServices.GetRequiredService<AccessControl>().SignInAsync(context.Principal, [.. claims.Select(claim => claim.Value)], context.HttpContext.RequestAborted);
                };
                options.Events.OnRedirectToIdentityProviderForSignOut = context =>
                {
                    // A provider without an address for signing out keeps its own session. Packboat's has ended.
                    if (!string.IsNullOrEmpty(context.ProtocolMessage.IssuerAddress)) return Task.CompletedTask;
                    context.Response.Redirect("/");
                    context.HandleResponse();
                    return Task.CompletedTask;
                };
            });
    }

    public static void MapSignIn(this IEndpointRouteBuilder app)
    {
        app.MapGet("/auth/login", (string? returnQuery) =>
        {
            var query = returnQuery is { Length: > 1 and <= 1024 } && returnQuery[0] == '?' &&
                !returnQuery.Contains('#') && !returnQuery.Any(char.IsControl) ? returnQuery : "";
            return Results.Challenge(new AuthenticationProperties { RedirectUri = "/" + query }, [OpenIdConnectDefaults.AuthenticationScheme]);
        });
        app.MapPost("/auth/logout", async (HttpContext context, IAntiforgery antiforgery) =>
        {
            if (!await antiforgery.IsRequestValidAsync(context)) return Results.BadRequest();
            return Results.SignOut(new AuthenticationProperties { RedirectUri = "/" },
                [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]);
        }).RequireAuthorization();
    }

    // The rest of Packboat only knows the standard claim.
    private static void SayWhetherVerified(ClaimsIdentity identity, string claim)
    {
        var answers = identity.FindAll(claim).Select(row => row.Value).ToArray();
        foreach (var old in identity.FindAll(EmailVerified).ToArray()) identity.RemoveClaim(old);
        // The ID token and the user info can both have an address, and then nobody knows which of the two was checked.
        var oneAddress = identity.FindAll("email").Select(row => row.Value).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
        var yes = oneAddress && answers.Length > 0 && answers.All(answer => answer == "1" || bool.TryParse(answer, out var value) && value);
        identity.AddClaim(new(EmailVerified, yes ? "true" : "false", ClaimValueTypes.Boolean));
    }
}
