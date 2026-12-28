using System.Text.Json;
using Nuplane.Portal.Persistence;
using Packboat.Cli;
using Packboat.Client;

namespace Packboat.Tests.Cli;

public sealed class KeyTests
{
    [Fact]
    public void The_command_understands_what_the_portal_says_about_keys()
    {
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        Key[] keys = [new("old", "packboat_abc", ["applications:read"], null, null, "the server", now.AddYears(-2), now.AddYears(-1), now.AddYears(-1)),
            new("pipeline", "packboat_def", ["images:build", "applications:deploy"], ["webshop-api"], ["demo", "test"], "admin", now, now.AddDays(365), null)];
        Assert.Equal([
            "old       expired 2025-12-26, last used 2025-12-26, made by the server: applications:read",
            "pipeline  until 2027-12-26, never used, made by admin: images:build, applications:deploy, only project webshop-api, only environment demo and test"
        ], KeyCommands.Lines(Said("acme", keys), now));
        Assert.Equal(["acme: old       expired", "contoso: pipeline  until"],
            KeyCommands.Lines([.. Said("acme", keys[0]), .. Said("contoso", keys[1])], now).Select(line => line[..line.IndexOf(" 20", StringComparison.Ordinal)]));

        static OrganizationKey[] Said(string organization, params Key[] keys) => JsonSerializer.Deserialize<OrganizationKey[]>(
            PortalJson.Encode(keys.Select(key => new Nuplane.Portal.InstallationCommands.OrganizationKey(organization, key))), JsonSerializerOptions.Web)!;
    }

    [Fact]
    public async Task Waiting_for_another_command_never_ends_up_in_what_a_script_catches()
    {
        var folder = Directory.CreateTempSubdirectory().FullName;
        var (output, error) = (Console.Out, Console.Error);
        using StringWriter caught = new(), shown = new();
        try
        {
            using var busy = await Packboat.Cli.Installation.LockAsync(folder, TestContext.Current.CancellationToken);
            Console.SetOut(caught);
            Console.SetError(shown);
            using var stop = new CancellationTokenSource();
            var waiting = Packboat.Cli.Installation.LockAsync(folder, stop.Token);
            await stop.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }
        finally
        {
            Console.SetOut(output);
            Console.SetError(error);
            Directory.Delete(folder, recursive: true);
        }
        Assert.Contains("Waiting for another packboat command", shown.ToString());
        Assert.DoesNotContain("Waiting for another packboat command", caught.ToString());
    }
}
