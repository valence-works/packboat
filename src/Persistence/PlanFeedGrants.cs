using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace Nuplane.Portal.Persistence;

public sealed class PlanFeedGrants(WorkspaceCredentials credentials, IConfiguration config)
{
    public const string HeaderName = "X-Nuplane-Feed-Grant";
    public const string Route = "/internal/runner-feed";
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(90);

    public OperationInput Attach(OperationInput input)
    {
        if (input.Kind != OperationKind.Plan || input.DependencyFeedId is null) return input;
        if (!Uri.TryCreate(config["Runner:PortalEndpoint"], UriKind.Absolute, out var portal) ||
            !InternalAddress.Accepts(portal) || portal.AbsolutePath != "/" || portal.Query.Length != 0 || portal.Fragment.Length != 0)
            throw new InvalidOperationException("Set Runner:PortalEndpoint to the portal origin: an HTTPS address, or the name of its container.");

        var expiry = DateTimeOffset.UtcNow.Add(Lifetime).ToUnixTimeSeconds();
        var signature = Sign(input, expiry) ?? throw new InvalidOperationException("Configure the workspace key for runner feed access.");
        var route = $"{Route}/{input.OrganizationId:D}/{input.ProjectId:D}/{input.OperationId:D}/";
        return input with { FeedAccess = new(new Uri(portal, route), expiry.ToString(CultureInfo.InvariantCulture) + "." + Convert.ToHexString(signature)) };
    }

    public bool Allows(OperationInput input, string grant)
    {
        if (input.Kind != OperationKind.Plan || input.DependencyFeedId is null || grant.Length is not (>= 66 and <= 80)) return false;
        var separator = grant.IndexOf('.');
        if (separator <= 0 || !long.TryParse(grant.AsSpan(0, separator), NumberStyles.None, CultureInfo.InvariantCulture, out var expiry))
            return false;
        var now = DateTimeOffset.UtcNow;
        if (expiry <= now.ToUnixTimeSeconds() || expiry > now.Add(Lifetime).ToUnixTimeSeconds()) return false;
        var signature = Sign(input, expiry);
        return signature is not null && CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(grant[(separator + 1)..]), Encoding.ASCII.GetBytes(Convert.ToHexString(signature)));
    }

    private byte[]? Sign(OperationInput input, long expiry)
    {
        var key = credentials.ReadKey();
        if (key is null) return null;
        try
        {
            // Derive a separate signing key from the workspace key.
            var signingKey = HMACSHA256.HashData(key, "nuplane/runner-feed/signing/v1"u8);
            try
            {
                var scope = FormattableString.Invariant($"v1/{input.OrganizationId:N}/{input.ProjectId:N}/{input.OperationId:N}/{input.DependencyFeedId:N}/{expiry}");
                if (input.AdditionalFeedIds is { Length: > 0 } ids) scope += "/" + string.Join("/", ids.Select(id => id.ToString("N")));
                return HMACSHA256.HashData(signingKey, Encoding.UTF8.GetBytes(scope));
            }
            finally { CryptographicOperations.ZeroMemory(signingKey); }
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
