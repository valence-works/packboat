using Azure.Core;

namespace Packboat.Tests.Support;

internal sealed class SimulatedCredential(DateTimeOffset? expires = null) : TokenCredential
{
    public override AccessToken GetToken(TokenRequestContext context, CancellationToken ct) => new("simulated", expires ?? DateTimeOffset.MaxValue);
    public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext context, CancellationToken ct) => new(GetToken(context, ct));
}
