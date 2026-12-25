using System.Buffers.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nuplane.Portal.Persistence;

/// <summary>What a rollout needs to know about an environment that Pulumi created. It holds identifiers, never credentials.</summary>
/// <param name="StorageAccount">Holds the files of applications. Environments from before this existed have none.</param>
public sealed record AzureEnvironment(string EnvironmentId, string Domain, string NetworkId, string LogWorkspaceId,
    string VaultUri, string AppsIdentityId, Guid AppsIdentityClientId, string? StorageAccount = null,
    AzureDatabaseServer? Databases = null)
{
    /// <summary>The value of <see cref="ServiceEnvironment.ExecutionTargetId"/> for an environment in Azure.</summary>
    public static string TargetId(Guid environment) => Prefix + environment.ToString("D");
    public static bool IsTarget(string? target) => target?.StartsWith(Prefix, StringComparison.Ordinal) == true;
    private const string Prefix = "azure/";
}

/// <summary>The PostgreSQL server that the applications of an environment share.</summary>
/// <param name="SetupIdentityId">Administers the server. Only the short job that creates databases and logins gets it, never an application.</param>
/// <param name="SetupUser">The name of that identity, which is also its login.</param>
public sealed record AzureDatabaseServer(string Host, string SetupIdentityId, Guid SetupClientId, string SetupUser);

/// <summary>Fixed Azure names for one environment, so a review can show them and a repeated run finds the same resources.</summary>
public sealed record AzureEnvironmentNames(string Environment, string Network, string Logs, string Vault, string AppsIdentity, string Files,
    string Databases, string SetupIdentity, string DatabaseZone)
{
    public const string AppsSubnet = "apps", DatabaseSubnet = "databases";

    public static AzureEnvironmentNames For(string name, Guid environment)
    {
        // Key Vault allows 24 characters, starting with a letter, without two hyphens in a row.
        var slug = Regex.Replace(name.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        slug = slug[..Math.Min(slug.Length, 12)].Trim('-');
        var key = $"{(slug.Length > 0 ? slug : "env")}-{environment.ToString("N")[..8]}";
        return new($"pb-{key}", $"pb-{key}-network", $"pb-{key}-logs", $"pb-{key}", $"pb-{key}-apps",
            // A storage account allows only letters and digits, and its name is unique in all of Azure.
            $"pb{key.Replace("-", "")}",
            // Azure asks for a private name that ends like this and differs from the server's own.
            $"pb-{key}-databases", $"pb-{key}-database-setup", $"pb-{key}.private.postgres.database.azure.com");
    }

    public string EnvironmentId(AzureCloudScope scope) =>
        $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/providers/Microsoft.App/managedEnvironments/{Environment}";
}

/// <summary>The directory object that Azure sees when Packboat uses a cloud connection.</summary>
public sealed record AzurePrincipal(Guid Id, bool IsUser)
{
    /// <summary>Reads the claims without validating the token. It came from the credential itself and grants nothing here.</summary>
    public static AzurePrincipal FromToken(string token)
    {
        var parts = token.Split('.');
        if (parts.Length != 3) throw new InvalidDataException("Azure returned an unreadable access token.");
        using var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1]));
        var principal = claims.RootElement.GetProperty("oid").GetGuid();
        // Azure sets idtyp to "app" only when a token is requested that way, but a user token always carries delegated scopes.
        return new(principal, claims.RootElement.TryGetProperty("scp", out _));
    }
}
