using System.Net.Http.Json;
using System.Text.Json;

namespace Packboat.Cli;

internal static class StatusCommand
{
    /// <summary>Returns whether everything works, so a monitoring script can use it too.</summary>
    public static async Task<bool> RunAsync(CancellationToken ct)
    {
        var installation = Installation.Require();
        var address = PublicAddress.From(installation.Settings);
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        http.DefaultRequestHeaders.Add("User-Agent", "packboat");
        var newest = NewestAsync(http, ct);
        var azure = AzureCommand.StateAsync(installation, ct);
        var problem = await address.ProblemAsync(ct);
        var services = await new Compose(installation).StateAsync(ct);

        Console.WriteLine($"Packboat {installation.Settings["PACKBOAT_VERSION"]}");
        if (installation.Updating) Console.WriteLine("  An update didn't finish. Run: sudo packboat update");
        Console.WriteLine((problem, address.Https) switch
        {
            (null, HttpsFrom.Caddy) => $"  {address.Url} works",
            (null, _) => $"  Packboat works. Your proxy supplies {address.Url}, which is not checked here.",
            _ => $"  {address.Url} doesn't work: {problem}"
        });
        foreach (var service in services)
            Console.WriteLine($"  {service.Name,-18} {(service.Works ? "running" : service.Health is "" ? service.State : service.Health)}");
        var backup = new Backup(installation).Status;
        Console.WriteLine($"  {"last backup",-18} {(backup?.LastUtc is { } last ? $"{last:yyyy-MM-dd HH:mm} UTC at {backup.Place}" : "never")}{(backup?.Late ?? true ? ". Run: sudo packboat backup" : "")}");
        if (backup?.Damaged == true) Console.WriteLine($"  {"",-18} The check of the backups failed. To see why, run: sudo packboat backup");
        foreach (var (group, trouble) in await azure)
            Console.WriteLine($"  {"Azure",-18} {(trouble is null ? $"signed in to the resource group {group}" : $"{group}: {trouble} To renew the login, run: sudo packboat azure connect")}");
        Console.WriteLine($"  {"free disk space",-18} {Machine.FreeDisk(installation.Folder)} GB");
        Console.WriteLine(await newest switch
        {
            null => "  Couldn't check for a newer release.",
            { } version when Newer(version, installation.Settings["PACKBOAT_VERSION"]) => $"  Packboat {version} is available. To install it, run: sudo packboat update",
            _ => "  This is the newest release."
        });
        return !installation.Updating && problem is null && services.All(service => service.Works) && backup is not { Late: true } and not { Damaged: true } && (await azure).All(login => login.Problem is null);
    }

    internal static bool Newer(string available, string installed) => Machine.ParseVersion(available) > Machine.ParseVersion(installed);

    public static async Task<string?> NewestAsync(HttpClient http, CancellationToken ct)
    {
        try { return (await http.GetFromJsonAsync<JsonElement>("https://api.github.com/repos/valence-works/packboat/releases/latest", ct)).GetProperty("tag_name").GetString()?.TrimStart('v'); }
        catch (Exception error) when (error is HttpRequestException or JsonException or KeyNotFoundException or TaskCanceledException && !ct.IsCancellationRequested) { return null; }
    }
}
