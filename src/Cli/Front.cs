namespace Packboat.Cli;

/// <summary>The way from the outside to Packboat.</summary>
internal static class Front
{
    /// <summary>Waits for the certificate, and explains what is still missing. Packboat itself works by then, so this is never an error.</summary>
    public static async Task ReportAsync(PublicAddress address, CancellationToken ct)
    {
        Console.WriteLine();
        if (address.Https == HttpsFrom.Proxy)
        {
            Console.WriteLine($"Packboat listens on this server only, at http://127.0.0.1:{PublicAddress.ProxyPort}. Let your proxy forward {address.Url} to it.");
            Console.WriteLine($"With Tailscale: sudo tailscale serve --bg {PublicAddress.ProxyPort}");
            return;
        }
        Console.WriteLine($"Waiting for {address.Url}");
        string? problem = null;
        for (var attempt = 0; attempt < 24; attempt++)
        {
            try
            {
                problem = await address.ProblemAsync(ct);
                if (problem is null) return;
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
            catch (OperationCanceledException) { throw new CommandException("Packboat itself is ready. To check its address again, run: sudo packboat status"); }
        }
        Console.WriteLine($"Warning: {address.Url} doesn't work yet, because {problem}. Check that {address.Name} points to this server and that ports 80 and 443 are open.");
        Console.WriteLine("Packboat keeps trying. To follow it, run: sudo packboat status");
    }
}
