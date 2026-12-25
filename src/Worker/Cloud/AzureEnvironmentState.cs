using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Azure.Core;

namespace Nuplane.Portal.Worker;

/// <summary>
/// Asks Azure how far a Container Apps environment is. Azure keeps creating one after the worker stops, and keeps a failed
/// one under its name. Pulumi's saved state shows neither.
/// </summary>
internal sealed class AzureEnvironmentState(HttpClient http, TimeSpan interval)
{
    private static readonly TokenRequestContext Arm = new(["https://management.azure.com/.default"]);

    /// <summary>Waits while Azure works on the environment. Returns whether it exists, and throws when Azure could not create it.</summary>
    public async Task<bool> SettleAsync(string id, TokenCredential credential, CancellationToken ct)
    {
        while (await ReadAsync(id, credential, ct) is { } properties)
        {
            switch ((string?)properties["provisioningState"])
            {
                case "Succeeded": return true;
                case "Failed" or "Canceled":
                    var name = id[(id.LastIndexOf('/') + 1)..];
                    throw new CloudOperationException($"Azure could not create the Container Apps environment {name}. " +
                        $"Delete it in the Azure portal, then try again.{((string?)properties["deploymentErrors"] is { Length: > 0 } reason ? $" Azure says: {reason}" : "")}");
            }
            await Task.Delay(interval, ct);
        }
        return false;
    }

    public async Task<bool> ExistsAsync(string id, TokenCredential credential, CancellationToken ct) => await ReadAsync(id, credential, ct) is not null;

    private async Task<JsonNode?> ReadAsync(string id, TokenCredential credential, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://management.azure.com{id}?api-version=2025-01-01");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (await credential.GetTokenAsync(Arm, ct)).Token);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>(ct))?["properties"] ??
            throw new InvalidDataException("Azure returned no Container Apps environment.");
    }
}
