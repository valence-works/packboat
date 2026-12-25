using Microsoft.Extensions.Configuration;

namespace Nuplane.Portal.Persistence;

/// <summary>
/// The parts of an installation on one server talk to each other over a network that never leaves the machine. Their container names,
/// such as http://portal:8080/, have no dot and don't exist on the internet. Every other address needs HTTPS.
/// </summary>
public static class InternalAddress
{
    public static bool Accepts(Uri address) => address is { IsAbsoluteUri: true, UserInfo.Length: 0 } &&
        (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp &&
            (address.IsLoopback || address.HostNameType == UriHostNameType.Dns && !address.IdnHost.Contains('.')));

    /// <summary>Reads an address that secrets are sent to.</summary>
    public static Uri Require(IConfiguration configuration, string setting) =>
        Uri.TryCreate(configuration[setting], UriKind.Absolute, out var address) && Accepts(address) ? address
            : throw new InvalidOperationException($"Set {setting} to an HTTPS address, or to the name of a container on this server.");
}
