using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Packboat.Cli;

/// <summary>Who supplies HTTPS. Caddy gets its own certificate, or a proxy in front of this server has one, such as Tailscale Serve.</summary>
internal enum HttpsFrom { Caddy, Proxy }

/// <summary>The name under which people open Packboat, such as packboat.example.com.</summary>
internal sealed partial record PublicAddress(string Name, HttpsFrom Https)
{
    public const int ProxyPort = 8080;

    public string Url => "https://" + Name;
    /// <summary>Such a name always means the computer itself. Caddy then makes a certificate that no browser trusts, which is enough to try Packboat.</summary>
    public bool OnlyThisComputer => Name.EndsWith(".localhost", StringComparison.Ordinal);

    public static PublicAddress Parse(string value, HttpsFrom https)
    {
        var name = value.Trim().ToLowerInvariant();
        if (name.StartsWith("https://", StringComparison.Ordinal)) name = name["https://".Length..].TrimEnd('/');
        return name.Length <= 200 && NamePattern().IsMatch(name) && !IPAddress.TryParse(name, out _) ? new(name, https)
            : throw new CommandException($"\"{value}\" is not a name that can get a certificate. Enter one such as packboat.example.com, without a port or path.");
    }

    public static PublicAddress From(Settings settings) => new(settings["PACKBOAT_ADDRESS"],
        settings["PACKBOAT_SITE"].StartsWith("https://", StringComparison.Ordinal) ? HttpsFrom.Caddy : HttpsFrom.Proxy);

    /// <summary>Where the server has to be free. Behind a proxy, only this server itself can reach the ports.</summary>
    public IPEndPoint[] Ports => Https == HttpsFrom.Caddy ? [new(IPAddress.Any, 80), new(IPAddress.Any, 443)] : [new(IPAddress.Loopback, ProxyPort), new(IPAddress.Loopback, 8443)];

    public void Save(Settings settings)
    {
        settings["PACKBOAT_ADDRESS"] = Name;
        settings["PACKBOAT_SITE"] = Https == HttpsFrom.Caddy ? Url : "http://:80";
        settings["PACKBOAT_HTTP_PORT"] = Https == HttpsFrom.Caddy ? "80" : "127.0.0.1:" + ProxyPort;
        settings["PACKBOAT_HTTPS_PORT"] = Https == HttpsFrom.Caddy ? "443" : "127.0.0.1:8443";
    }

    /// <summary>A certificate needs a name that already points to this server. Repeated attempts without one get blocked for a while.</summary>
    public async Task RequireNameAsync(CancellationToken ct)
    {
        if (Https == HttpsFrom.Proxy || OnlyThisComputer) return;
        try { await Dns.GetHostAddressesAsync(Name, ct); }
        catch (SocketException) { throw new CommandException($"The name {Name} doesn't point to a server yet. Add a DNS record for this server first."); }
    }

    /// <summary>Asks the website for a sign of life, through the front door but without leaving this server.</summary>
    public async Task<string?> ProblemAsync(CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, token) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try { await socket.ConnectAsync(IPAddress.Loopback, Https == HttpsFrom.Caddy ? 443 : ProxyPort, token); }
                catch { socket.Dispose(); throw; }
                return new NetworkStream(socket, ownsSocket: true);
            }
        };
        if (OnlyThisComputer) handler.SslOptions.RemoteCertificateValidationCallback = (_, _, _, _) => true;
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        try
        {
            using var response = await http.GetAsync((Https == HttpsFrom.Caddy ? Url : "http://" + Name) + "/health", ct);
            return response.IsSuccessStatusCode ? null : $"it answers with HTTP {(int)response.StatusCode}";
        }
        catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.SecureConnectionError) { return "it has no valid certificate yet"; }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return "it doesn't answer"; }
    }

    /// <summary>Waits a few minutes at most, because getting a certificate takes a moment.</summary>
    /// <returns>What is still wrong, or null.</returns>
    public async Task<string?> WaitAsync(CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            if (await ProblemAsync(ct) is not { } problem) return null;
            if (attempt == 24) return problem;
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
    }

    [GeneratedRegex(@"\A(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z](?:[a-z0-9-]{0,61}[a-z0-9])\z")]
    private static partial Regex NamePattern();
}
