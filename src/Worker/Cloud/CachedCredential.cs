using Azure.Core;

namespace Nuplane.Portal.Worker;

/// <summary>Keeps one token until shortly before it expires. The Azure command line, for one, starts a program for every token.</summary>
/// <param name="source">Makes the credential again for each new token, so a changed secret is picked up.</param>
internal sealed class CachedCredential(Func<TokenCredential> source) : TokenCredential
{
    private readonly SemaphoreSlim turn = new(1);
    private (string Scopes, AccessToken Token)? known;

    public override async ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct)
    {
        await turn.WaitAsync(ct);
        try
        {
            var scopes = string.Join(' ', context.Scopes);
            if (known is not { } saved || saved.Scopes != scopes || saved.Token.ExpiresOn < DateTimeOffset.UtcNow.AddMinutes(5))
                known = saved = (scopes, await source().GetTokenAsync(context, ct));
            return saved.Token;
        }
        finally { turn.Release(); }
    }

    public override AccessToken GetToken(TokenRequestContext context, CancellationToken ct) => GetTokenAsync(context, ct).AsTask().GetAwaiter().GetResult();
}
