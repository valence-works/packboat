using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Azure.Core;

namespace Nuplane.Portal.Persistence;

/// <summary>Writes secret values to an environment's Key Vault. Packboat keeps only the address of the version it wrote.</summary>
public sealed class AzureSecrets(HttpClient http)
{
    private static readonly TokenRequestContext Vault = new(["https://vault.azure.net/.default"]);

    /// <returns>The address of exactly this version, so a rollback uses the old value again.</returns>
    public async Task<string> WriteAsync(AzureEnvironment environment, string name, string value, TokenCredential credential, CancellationToken ct)
    {
        var address = new Uri(new Uri(environment.VaultUri), $"secrets/{name}");
        using var request = new HttpRequestMessage(HttpMethod.Put, address + "?api-version=7.4") { Content = JsonContent.Create(new { value }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (await credential.GetTokenAsync(Vault, ct)).Token);
        using var response = await http.SendAsync(request, ct);
        // Key Vault repeats the request in some errors, so its text must not reach a log or a page.
        if (!response.IsSuccessStatusCode)
            throw new HostedTargetException($"The Key Vault did not accept the secret (HTTP {(int)response.StatusCode}). Check the permissions of this cloud connection.");
        var id = (string?)(await response.Content.ReadFromJsonAsync<JsonObject>(ct))?["id"];
        return id?.StartsWith(address + "/", StringComparison.OrdinalIgnoreCase) == true ? id
            : throw new InvalidDataException("Key Vault returned another secret.");
    }
}
