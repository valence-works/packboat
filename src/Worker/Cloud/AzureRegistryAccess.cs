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

    /// <summary>When the newest access was given. Azure can need a few minutes before it works.</summary>
    public DateTimeOffset? Since { get; private set; }
    /// <summary>A registry that Packboat may not give access to. A person can have done that in another way, so it is not an error yet.</summary>
    public string? Refused { get; private set; }

    public async Task GrantAsync(AzureRelease release, CancellationToken ct)
    {
        foreach (var host in release.Services.Select(service => service.Image.Split('/')[0]).Where(IsAzure).Distinct()) await GrantAsync(host, ct);
    }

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
        var given = (await azure.PagesAsync(list, Assignments, ct, $"&$filter=principalId eq '{principal}'"))
            .FirstOrDefault(row => ((string?)row["properties"]?["roleDefinitionId"])?.EndsWith(role, StringComparison.OrdinalIgnoreCase) == true);
        if (given is not null)
        {
            Remember((DateTimeOffset?)given["properties"]?["createdOn"]);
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
            Refused = name;
            return;
        }
        await AzureManagement.RequireAsync(response, $"let this environment pull images from {name}", ct);
        Remember(clock.GetUtcNow());
    }

    private void Remember(DateTimeOffset? given) => Since = given > Since || Since is null ? given : Since;
}
