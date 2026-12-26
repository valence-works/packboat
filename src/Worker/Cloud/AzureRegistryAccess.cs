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
    private const string RoleAssignments = "/providers/Microsoft.Authorization/roleAssignments";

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

    /// <summary>Takes back the access that Packboat gave to registries that no app needs any more. What a person gave stays.</summary>
    /// <param name="used">The registries that an app of this environment can still pull from.</param>
    public async Task WithdrawAsync(IReadOnlySet<string> used, CancellationToken ct)
    {
        var principal = await PrincipalAsync(ct);
        foreach (var row in await azure.PagesAsync($"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}{RoleAssignments}", Assignments, ct, $"&$filter=principalId eq '{principal}'"))
        {
            if ((string?)row["id"] is not { } id || (string?)row["properties"]?["scope"] is not { } registry ||
                !new[] { AcrPull, RepositoryReader }.Any(role => id.EndsWith(Name(registry, principal, role), StringComparison.OrdinalIgnoreCase)) ||
                (string?)(await azure.ReadAsync(registry, Registries, ct))?["properties"]?["loginServer"] is not { } host || used.Contains(host)) continue;
            using var response = await azure.SendAsync(HttpMethod.Delete, AzureManagement.Url(id, Assignments), null, ct);
            await AzureManagement.RequireAsync(response, $"take the access to {host} away", ct);
        }
    }

    private async Task<string> PrincipalAsync(CancellationToken ct) => (string?)(await azure.ReadAsync(environment.AppsIdentityId, Identities, ct))?["properties"]?["principalId"]
        ?? throw new CloudOperationException("The identity of this environment no longer exists in Azure.");

    /// <summary>The same name every time, so a repeated request changes nothing, and Packboat recognizes what it gave.</summary>
    private static string Name(string registry, string principal, string role) =>
        new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{registry}/{principal}/{role}".ToLowerInvariant()))[..16]).ToString();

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
        var principal = await PrincipalAsync(ct);

        var list = id + RoleAssignments;
        var existing = (await azure.PagesAsync(list, Assignments, ct, $"&$filter=principalId eq '{principal}'"))
            .FirstOrDefault(row => ((string?)row["properties"]?["roleDefinitionId"])?.EndsWith(role, StringComparison.OrdinalIgnoreCase) == true);
        if (existing is not null)
        {
            given[host] = (DateTimeOffset?)existing["properties"]?["createdOn"];
            return;
        }
        using var response = await azure.SendAsync(HttpMethod.Put, AzureManagement.Url($"{list}/{Name(id, principal, role)}", Assignments), new()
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
