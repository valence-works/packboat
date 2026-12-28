using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Packboat.Tests.Support;

/// <summary>An OpenID Connect provider that signs one person in, and says about them what the test wants.</summary>
internal sealed class SimulatedProvider(Dictionary<string, object> inToken, Dictionary<string, object>? inUserInfo = null) : HttpMessageHandler
{
    private readonly RsaSecurityKey _key = new(RSA.Create(2048)) { KeyId = "test" };
    private string? _nonce;

    /// <summary>What a browser does: go to the provider, sign in there and come back.</summary>
    internal async Task<HttpClient> SignInAsync(PortalHost portal)
    {
        var ct = TestContext.Current.CancellationToken;
        var browser = portal.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new("https://localhost") });
        var asked = QueryHelpers.ParseQuery((await browser.GetAsync("/auth/login", ct)).Headers.Location!.Query);
        _nonce = asked["nonce"];
        using var answer = new FormUrlEncodedContent([new("code", "code"), new("state", asked["state"])]);
        var back = await browser.PostAsync("/signin-oidc", answer, ct);
        Assert.Equal((HttpStatusCode.Redirect, "/"), (back.StatusCode, back.Headers.Location?.OriginalString));
        return browser;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        object? answer = request.RequestUri!.AbsolutePath switch
        {
            // It has no address for signing out, as not every provider does.
            "/.well-known/openid-configuration" => new
            {
                issuer = PortalHost.Issuer, authorization_endpoint = PortalHost.Issuer + "/authorize", token_endpoint = PortalHost.Issuer + "/token",
                userinfo_endpoint = PortalHost.Issuer + "/userinfo", jwks_uri = PortalHost.Issuer + "/keys"
            },
            "/keys" => new { keys = new[] { Key() } },
            "/token" => new { access_token = "access", token_type = "Bearer", id_token = Token() },
            "/userinfo" => inUserInfo is null ? null : new Dictionary<string, object>(inUserInfo) { ["sub"] = "bo" },
            _ => null
        };
        return Task.FromResult(answer is null ? new(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(answer), null, "application/json") });
    }

    private object Key()
    {
        var key = _key.Rsa.ExportParameters(false);
        return new { kty = "RSA", use = "sig", kid = _key.KeyId, n = Base64UrlEncoder.Encode(key.Modulus), e = Base64UrlEncoder.Encode(key.Exponent) };
    }

    private string Token() => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
    {
        Issuer = PortalHost.Issuer, Audience = "nuplane-portal", Expires = DateTime.UtcNow.AddMinutes(5),
        Claims = new Dictionary<string, object>(inToken) { ["sub"] = inToken.GetValueOrDefault("sub", "bo"), ["nonce"] = _nonce! },
        SigningCredentials = new(_key, SecurityAlgorithms.RsaSha256)
    });

    protected override void Dispose(bool disposing)
    {
        _key.Rsa.Dispose();
        base.Dispose(disposing);
    }
}
