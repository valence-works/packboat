using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>The file shares of an environment. Each folder that a service keeps is a share of its own, and Packboat never deletes one.</summary>
internal sealed class AzureFolders(AzureManagement azure, AzureCloudScope scope, AzureEnvironment environment)
{
    private const string Storage = "2023-05-01", Apps = "2025-01-01", Mark = "packboat";
    /// <summary>Azure allows 200 snapshots per share, and people can make their own.</summary>
    private const int Kept = 20;
    private string Account => $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/providers/Microsoft.Storage/storageAccounts/{environment.StorageAccount ??
        throw new CloudOperationException("This environment has no file storage. Create a new environment.")}";
    private string Shares => $"{Account}/fileServices/default/shares";

    /// <summary>Makes sure that the share exists and that apps in the environment can use it.</summary>
    public async Task PrepareAsync(string share, CancellationToken ct)
    {
        if (await azure.ReadAsync($"{Shares}/{share}", Storage, ct) is null)
        {
            using var created = await azure.SendAsync(HttpMethod.Put, AzureManagement.Url($"{Shares}/{share}", Storage), new() { ["properties"] = new JsonObject() }, ct);
            await AzureManagement.RequireAsync(created, "create a file share", ct);
        }
        // Azure gives the key to the environment, which hands no app more than its own share. Asking for it every time follows a changed key.
        using var keys = await azure.SendAsync(HttpMethod.Post, AzureManagement.Url($"{Account}/listKeys", Storage), null, ct);
        await AzureManagement.RequireAsync(keys, "open the file storage", ct);
        var key = (string?)(await keys.Content.ReadFromJsonAsync<JsonObject>(ct))?["keys"]?[0]?["value"] ?? throw new InvalidDataException("Azure returned no storage key.");
        using var connected = await azure.SendAsync(HttpMethod.Put, AzureManagement.Url($"{environment.EnvironmentId}/storages/{share}", Apps), new()
        {
            ["properties"] = new JsonObject
            {
                ["azureFile"] = new JsonObject
                {
                    ["accountName"] = environment.StorageAccount, ["accountKey"] = key, ["shareName"] = share, ["accessMode"] = "ReadWrite"
                }
            }
        }, ct);
        await AzureManagement.RequireAsync(connected, "connect the file share", ct);
    }

    /// <summary>Keeps the files as they are now. A person can restore them in Azure.</summary>
    public async Task SnapshotAsync(string share, CancellationToken ct)
    {
        if (await azure.ReadAsync($"{Shares}/{share}", Storage, ct) is null) return;
        using var made = await azure.SendAsync(HttpMethod.Put, AzureManagement.Url($"{Shares}/{share}", Storage) + "&$expand=snapshots",
            new() { ["properties"] = new JsonObject { ["metadata"] = new JsonObject { [Mark] = "update" } } }, ct);
        await AzureManagement.RequireAsync(made, "make a snapshot of the files", ct);
        // Azure leaves the metadata out unless somebody asks for it.
        var mine = (await azure.PagesAsync(Shares, Storage, ct, $"&$expand=snapshots,metadata&$filter=startswith(name, {share})"))
            .Where(row => (string?)row["name"] == share && row["properties"]?["metadata"]?[Mark] is not null)
            .Select(row => (string?)row["properties"]?["snapshotTime"]).OfType<string>().OrderDescending(StringComparer.Ordinal);
        foreach (var old in mine.Skip(Kept))
        {
            using var removed = await azure.SendAsync(HttpMethod.Delete, AzureManagement.Url($"{Shares}/{share}", Storage), null, ct, ("x-ms-snapshot", old));
            // A repeated request finds nothing when the answer to the first one got lost.
            if (removed.StatusCode != HttpStatusCode.NotFound) await AzureManagement.RequireAsync(removed, "remove an old snapshot", ct);
        }
    }
}
