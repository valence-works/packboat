using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Identity;

namespace Nuplane.Portal.Persistence;

/// <summary>What the portal itself does with Azure to prepare a deployment. The worker does the rest.</summary>
public interface IAzureApplicationAccess
{
    /// <param name="signIn">Whether Packboat signs in to this registry itself.</param>
    bool CanPull(string registry, bool signIn);

    /// <summary>Writes a value straight to the environment's Key Vault. Packboat keeps only the address it returns.</summary>
    /// <returns>The address of exactly this version, so a rollback uses the old value again.</returns>
    Task<string> WriteSecretAsync(CloudConnection connection, AzureEnvironment environment, string name, string value, CancellationToken ct);
}

public sealed class AzureApplicationAccess(HttpClient http, AzureCloudAuthentication authentication) : IAzureApplicationAccess
{
    private static readonly TokenRequestContext Vault = new(["https://vault.azure.net/.default"]);

    // Azure never gets Packboat's registry passwords. An Azure registry can admit the identity of the environment instead.
    public bool CanPull(string registry, bool signIn) =>
        !OciSources.Local(registry) && (!signIn || registry.EndsWith(".azurecr.io", StringComparison.Ordinal));

    public async Task<string> WriteSecretAsync(CloudConnection connection, AzureEnvironment environment, string name, string value, CancellationToken ct)
    {
        var address = new Uri(new Uri(environment.VaultUri), $"secrets/{name}");
        using var request = new HttpRequestMessage(HttpMethod.Put, address + "?api-version=7.4") { Content = JsonContent.Create(new { value }) };
        using var response = await SendAsync(connection, request, ct);
        // Key Vault repeats the request in some errors, so its text must not reach a log or a page.
        if (!response.IsSuccessStatusCode)
            throw new HostedTargetException($"The Key Vault did not accept the secret (HTTP {(int)response.StatusCode}). Check the permissions of this cloud connection.")
                { Temporary = (int)response.StatusCode is 429 or >= 500 };
        var id = (string?)(await response.Content.ReadFromJsonAsync<JsonObject>(ct))?["id"];
        return id?.StartsWith(address + "/", StringComparison.OrdinalIgnoreCase) == true ? id
            : throw new InvalidDataException("Key Vault returned another secret.");
    }

    private async Task<HttpResponseMessage> SendAsync(CloudConnection connection, HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (await authentication.SecretCredential(connection).GetTokenAsync(Vault, ct)).Token);
            return await http.SendAsync(request, ct);
        }
        catch (Exception error) when (error is HttpRequestException or AuthenticationFailedException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new HostedTargetException("Packboat could not sign in to the Key Vault or reach it. Check the cloud connection and try again.") { Temporary = true };
        }
    }
}
