using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// Lets the apps of an environment pull images from the container registries that share its cloud connection. Another registry
/// needs that access from whoever manages it.
/// </summary>
internal sealed class AzureRegistryAccess(AzureManagement azure, AzureCloudScope scope, AzureEnvironment environment, TimeProvider clock)
{
    // Azure ignores the first role on a registry with repository permissions, and the second one on any other.
    private const string AcrPull = "7f951dda-4ed3-4680-a7ca-43fe172d538d", RepositoryReader = "b93aa761-3e63-49ed-ac28-beffa264f7ac";
    private const string Registries = "2025-11-01", Identities = "2023-01-31", Assignments = "2022-04-01";

    private readonly Dictionary<string, DateTimeOffset?> given = [];
    private readonly Dictionary<string, string> refused = [];

    /// <summary>When the access to the registry of this image was given. Azure can need a few minutes before it works.</summary>
    public DateTimeOffset? Since(string image) => given.GetValueOrDefault(Host(image));
    /// <summary>The registry of this image, when Packboat may not give access to it. A person can have done that in another way, so it is not an error yet.</summary>
    public string? Refused(string image) => refused.GetValueOrDefault(Host(image));

    public async Task GrantAsync(AzureRelease release, CancellationToken ct)
    {
        foreach (var host in release.Services.Select(service => Host(service.Image)).Where(IsAzure).Distinct()) await GrantAsync(host, ct);
    }

    private static string Host(string image) => image.Split('/')[0];

    public static bool IsAzure(string host) => host.EndsWith(".azurecr.io", StringComparison.Ordinal);

    private async Task GrantAsync(string host, CancellationToken ct)
    {
        // A name has only letters and digits. Azure can put a hyphen and a code behind it in the address.
        var name = host[..host.IndexOfAny(['.', '-'])];
        var id = scope.RegistryId(name);
        if (await azure.ReadAsync(id, Registries, ct) is not { } registry ||
            !host.Equals((string?)registry["properties"]?["loginServer"], StringComparison.OrdinalIgnoreCase)) return;
        var role = (string?)registry["properties"]?["roleAssignmentMode"] == "AbacRepositoryPermissions" ? RepositoryReader : AcrPull;
        var principal = (string?)(await azure.ReadAsync(environment.AppsIdentityId, Identities, ct))?["properties"]?["principalId"]
            ?? throw new CloudOperationException("The identity of this environment no longer exists in Azure.");

        var list = $"{id}/providers/Microsoft.Authorization/roleAssignments";
        var existing = (await azure.PagesAsync(list, Assignments, ct, $"&$filter=principalId eq '{principal}'"))
            .FirstOrDefault(row => ((string?)row["properties"]?["roleDefinitionId"])?.EndsWith(role, StringComparison.OrdinalIgnoreCase) == true);
        if (existing is not null)
        {
            given[host] = (DateTimeOffset?)existing["properties"]?["createdOn"];
            return;
        }
        // The same name every time, so a repeated request changes nothing.
        var assignment = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{id}/{principal}/{role}".ToLowerInvariant()))[..16]);
        using var response = await azure.SendAsync(HttpMethod.Put, AzureManagement.Url($"{list}/{assignment}", Assignments), new()
        {
            ["properties"] = new JsonObject
            {
                ["roleDefinitionId"] = $"{scope.SubscriptionPath}/providers/Microsoft.Authorization/roleDefinitions/{role}",
                ["principalId"] = principal, ["principalType"] = "ServicePrincipal"
            }
        }, ct);
        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            refused[host] = name;
            return;
        }
        await AzureManagement.RequireAsync(response, $"let this environment pull images from {name}", ct);
        given[host] = clock.GetUtcNow();
    }
}
