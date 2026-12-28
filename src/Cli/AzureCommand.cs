using System.Text.Json;
using Packboat.CloudAccess;

namespace Packboat.Cli;

/// <summary>What the database knows about in Azure. An application is the ID of its environment and its own.</summary>
internal sealed record KnownInAzure(string[] Environments, string[] Databases, string[] Applications, string[] Registries, string[] Mails, string[] Connections);

internal static class AzureCommand
{
    public const string SecretVariable = "PACKBOAT_AZURE_SECRET";

    public static async Task ConnectAsync(string? given, string? organization, CancellationToken ct)
    {
        // The questions come before the lock, because making a login can take a while and a backup shouldn't wait for that.
        var connections = new AzureConnections(Installation.Require());
        if (given is null) Console.WriteLine(Instructions(PublicAddress.From(Installation.Require().Settings).Name, connections.All));
        var login = Questions.Ask(given, "--login", "Login:", ReadLogin);
        connections.Existing(login);
        var secret = Questions.Secret(SecretVariable, "Secret:");

        Console.WriteLine("Trying the login");
        using var http = Http();
        var account = new AzureAccount(http, login, secret);
        var (principal, region) = await WaitAsync(async () => (await account.SignInAsync(ct), await account.CheckAsync(ct)), ct);

        var (only, installation) = await Installation.ChangeAsync(finished: true, ct);
        using var _ = only;
        connections = new AzureConnections(installation);
        var existing = connections.Existing(login);
        var compose = new Compose(installation);
        if (existing is not null) connections.Renew(existing, secret);
        else if ((await KnownAsync(installation, ct)).Connections.Contains($"{login.Subscription}/{login.Group}", StringComparer.OrdinalIgnoreCase))
            throw new CommandException($"Somebody already connected Packboat to the resource group {login.Group} through its API. To give it a new secret, use the API again.");
        else connections.Add(login, secret, principal, region, (await compose.ChangeDatabaseAsync("organization", null, ct, organization)).Trim());
        // A new login restarts the worker, and that must not cut off a deployment.
        var worker = new Worker(compose);
        try
        {
            await worker.StopAsync(ct);
            connections.Save();
            await compose.StartAsync(ct);
        }
        catch
        {
            await worker.ResumeAsync();
            throw;
        }
        Console.WriteLine(existing is null
            ? $"\nPackboat can now work in the resource group {login.Group} ({region}). Create a registry under Settings and an environment under Environments."
            : $"""

                Packboat now uses the new secret for the resource group {login.Group}. The old one works until it expires.
                To end it now, look up its keyId and delete it:
                az ad app credential list --id {login.Client} --output table
                az ad app credential delete --id {login.Client} --key-id <keyId of the old one>
                """);
        await ReportUnknownAsync(installation, ct, restored: false);
    }

    internal static AzureLogin ReadLogin(string text) => AzureLogin.Read(text) ??
        throw new CommandException($"That is not an Azure login. It looks like {AzureLogin.Form}, where the first three are IDs. The group name can have letters, digits, dots, hyphens and underscores.");

    /// <summary>Someone who just made the login would otherwise see an error that solves itself.</summary>
    private static async Task<T> WaitAsync<T>(Func<Task<T>> action, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddMinutes(3);
        for (var said = false; ; said = true)
        {
            try { return await action(); }
            catch (AzureException error) when (error.Problem == AzureProblem.Early && DateTime.UtcNow < deadline)
            {
                if (!said) Console.WriteLine($"{error.Message} A new login needs a few minutes, so Packboat tries again for a while.");
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
            }
        }
    }

    /// <summary>Whether each login still works, because a secret expires.</summary>
    public static async Task<(string Group, string? Problem)[]> StateAsync(Installation installation, CancellationToken ct)
    {
        using var http = Http();
        return await Task.WhenAll(new AzureConnections(installation).All.Select(async connection =>
        {
            var account = new AzureAccount(http, connection.Login, connection.Secret);
            try
            {
                await account.SignInAsync(ct);
                await account.CheckAsync(ct);
                return (connection.Login.Group, (string?)null);
            }
            catch (AzureException error) { return (connection.Login.Group, error.Message + (error.Problem == AzureProblem.Expired ? " To renew the login, run: sudo packboat azure connect" : "")); }
        }));
    }

    /// <summary>After a restore, Azure can have what was made after the backup. Packboat doesn't manage that any more, and nobody else would tell.</summary>
    public static async Task ReportUnknownAsync(Installation installation, CancellationToken ct, bool restored = true)
    {
        var connections = new AzureConnections(installation).All;
        if (connections.Length == 0) return;
        var known = await KnownAsync(installation, ct);
        using var http = Http();
        foreach (var connection in connections)
        {
            var account = new AzureAccount(http, connection.Login, connection.Secret);
            try
            {
                await account.SignInAsync(ct);
                if (Unknown(await account.ListAsync(ct), known) is not { Length: > 0 } unknown) continue;
                Console.WriteLine($"\nThe resource group {connection.Login.Group} in Azure has more than this Packboat knows about:");
                foreach (var line in unknown) Console.WriteLine($"  {line}");
                Console.WriteLine(AboutUnknown(restored));
            }
            catch (AzureException error)
            {
                Console.WriteLine($"\nWarning: couldn't compare Packboat with the resource group {connection.Login.Group}. {error.Message}\nTo give Packboat a login that works, run: sudo packboat azure connect");
            }
        }
    }

    private static async Task<KnownInAzure> KnownAsync(Installation installation, CancellationToken ct) =>
        JsonSerializer.Deserialize<KnownInAzure>(await new Compose(installation).ChangeDatabaseAsync("list-cloud", null, ct), JsonSerializerOptions.Web)!;

    internal static string AboutUnknown(bool restored) => "Packboat doesn't manage these and leaves them alone. " + (restored
        ? "They were made after the backup that was restored, or another Packboat manages them. The first kind keeps running and costing money, so delete it in the Azure portal when you don't need it. Everything of one environment has the same tag packboat-environment."
        : "Most likely another Packboat does.");

    internal static string[] Unknown(IEnumerable<AzureResource> resources, KnownInAzure known) => [.. resources.Select(resource =>
    {
        var environment = resource.Tag("packboat-environment");
        return resource.Type.ToLowerInvariant() switch
        {
            "microsoft.app/managedenvironments" when environment is not null && !known.Environments.Contains(environment) => $"environment {resource.Name}",
            "microsoft.dbforpostgresql/flexibleservers" when environment is not null && !known.Databases.Contains(environment) => $"PostgreSQL server {resource.Name}",
            "microsoft.app/containerapps" when resource.Tag("packboat-application") is { } application && !known.Applications.Contains($"{environment}/{application}") =>
                $"application service {resource.Name}",
            "microsoft.containerregistry/registries" when resource.Tag("managed-by") == "packboat" && !known.Registries.Contains(resource.Name) => $"container registry {resource.Name}",
            // The action group comes before the test and goes after it, so a worker that stopped halfway can leave only that.
            "microsoft.insights/webtests" or "microsoft.insights/actiongroups" when resource.Tag("managed-by") == "packboat" && !known.Mails.Contains(resource.Name) =>
                $"e-mail when a site is down {resource.Name} (a test, an alert rule and an action group can have this name)",
            _ => null
        };
    }).OfType<string>().Distinct().Order(StringComparer.Ordinal)];

    private static HttpClient Http() => new() { Timeout = TimeSpan.FromSeconds(30) };

    internal static string Instructions(string address, AzureConnection[] connections) => $"""
        Packboat needs a login of its own for Azure, which can only work in one resource group.
        Open https://shell.azure.com as someone who may create logins, choose Bash, change the first two lines if you like, and paste this:

        {Installation.Read("azure-login.sh").Replace("{address}", address, StringComparison.Ordinal).TrimEnd()}

        It ends with a login and a secret. The secret works for a year.

        """ + string.Concat(connections.Select(connection => $"""

        To get a new secret for the resource group {connection.Login.Group}, paste this instead:
        az ad app credential reset --id {connection.Login.Client} --append --years 1 --query password --output tsv
        Its login is {connection.Login}

        """));
}
