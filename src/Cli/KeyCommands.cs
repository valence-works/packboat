using System.Text.Json;

namespace Packboat.Cli;

/// <summary>What the portal's own program tells about a key.</summary>
internal sealed record ApiKey(string Name, string[] Permissions, string[]? Projects, string[]? Environments, string CreatedBy, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt);
internal sealed record OrganizationKey(string Organization, ApiKey Key);
internal sealed record CreatedApiKey(ApiKey Key, string Secret);

/// <summary>Keys for the API. Whoever is root here can always make one, so nobody gets locked out.</summary>
internal static class KeyCommands
{
    /// <summary>Only the key itself goes to the standard output, so a script can catch it.</summary>
    public static async Task CreateAsync(string? givenName, string[] permissions, string? role, string[] projects, string[] environments, int? days, string? organization, CancellationToken ct)
    {
        var name = Questions.Ask(givenName, "--name", "Name of the key, such as first-key:", Questions.Text);
        var (compose, only) = await OpenAsync(ct);
        using var _ = only;
        var created = Read<CreatedApiKey>(await compose.ChangeDatabaseAsync("create-key",
            new
            {
                name, permissions = permissions.Length > 0 ? permissions : null, role, expiresAt = days is { } count ? DateTimeOffset.UtcNow.AddDays(count) : (DateTimeOffset?)null,
                projects = projects.Length > 0 ? projects : null, environments = environments.Length > 0 ? environments : null
            }, ct, organization));
        await Console.Error.WriteLineAsync($"The key {created.Key.Name} works until {created.Key.ExpiresAt:yyyy-MM-dd}. Keep it like a password. Packboat doesn't show it again:");
        Console.WriteLine(created.Secret);
    }

    public static async Task ListAsync(string? organization, CancellationToken ct)
    {
        var keys = await ReadAsync(new Compose(Installation.Require()), organization, ct);
        Console.WriteLine(keys.Length == 0 ? "There are no keys." : string.Join('\n', Lines(keys, DateTimeOffset.UtcNow)));
    }

    public static async Task RevokeAsync(string name, string? organization, CancellationToken ct)
    {
        var (compose, only) = await OpenAsync(ct);
        using var _ = only;
        await compose.ChangeDatabaseAsync("revoke-key", name, ct, organization);
        Console.WriteLine($"The key {name} doesn't work any more.");
    }

    /// <summary>A backup also has the keys that were revoked after it was made.</summary>
    public static async Task ReportRestoredAsync(Installation installation, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var keys = (await ReadAsync(new Compose(installation), null, ct)).Where(row => row.Key.ExpiresAt > now).ToArray();
        if (keys.Length == 0) return;
        Console.WriteLine("\nThese keys work again, also when you revoked one after this backup:");
        // There can be more organizations than the ones with a key, and then revoking one needs its name.
        foreach (var line in Lines(keys, now, several: true)) Console.WriteLine($"  {line}");
        Console.WriteLine("Check them. To revoke one, run: sudo packboat key revoke <name> --organization <organization>");
    }

    internal static IEnumerable<string> Lines(OrganizationKey[] rows, DateTimeOffset now, bool several = false)
    {
        var width = rows.Max(row => row.Key.Name.Length);
        // With one organization, everybody knows which one it is.
        several |= rows.DistinctBy(row => row.Organization).Count() > 1;
        return from row in rows let key = row.Key select $"{(several ? row.Organization + ": " : "")}{key.Name.PadRight(width)}  {(key.ExpiresAt > now ? "until" : "expired")} {key.ExpiresAt:yyyy-MM-dd}, " +
            $"{(key.LastUsedAt is { } used ? $"last used {used:yyyy-MM-dd}" : "never used")}, made by {key.CreatedBy}: {string.Join(", ", key.Permissions)}{Only("project", key.Projects)}{Only("environment", key.Environments)}";

        static string Only(string kind, string[]? names) => names switch
        {
            null => "",
            [] => $", but no {kind}, because it no longer exists",
            _ => $", only {kind} {string.Join(" and ", names)}"
        };
    }

    private static async Task<OrganizationKey[]> ReadAsync(Compose compose, string? organization, CancellationToken ct) => Read<OrganizationKey[]>(await compose.ChangeDatabaseAsync("list-keys", null, ct, organization));

    private static T Read<T>(string output) => JsonSerializer.Deserialize<T>(output, JsonSerializerOptions.Web)!;

    /// <summary>Never during an update, because one that goes back would undo the change.</summary>
    private static async Task<(Compose Compose, IDisposable Lock)> OpenAsync(CancellationToken ct)
    {
        var (only, installation) = await Installation.ChangeAsync(finished: true, ct);
        return (new(installation), only);
    }
}
