using System.Net;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// Creates the databases of an application. Only the private network reaches the server, so a short job inside
/// the environment does the work. Packboat never deletes a database.
/// </summary>
internal sealed class AzureDatabases(AzureManagement azure, AzureCloudScope scope, AzureEnvironment environment)
{
    private const string Version = "2025-01-01";
    // The same image as a database on a local server.
    private static readonly string Image = $"docker.io/{DatabaseProviders.Postgres.Repository}@{DatabaseProviders.Postgres.Digest}";
    private static readonly Lazy<string> Script = new(() =>
    {
        using var reader = new StreamReader(typeof(AzureDatabases).Assembly.GetManifestResourceStream("create-databases.sh")!);
        return reader.ReadToEnd();
    });

    /// <summary>Makes sure that every service of the new release can sign in. Nothing runs when the serving release has the same databases.</summary>
    public async Task PrepareAsync(AzureApplicationInput input, CancellationToken ct)
    {
        var release = input.Release!;
        var databases = Databases(release);
        if (databases.All(Databases(input.Current).Contains)) return;
        var server = environment.Databases ?? throw new CloudOperationException("This environment has no PostgreSQL server. A workspace owner can add one.");
        var name = $"databases-{release.Id:N}"[..32];
        var job = $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/providers/Microsoft.App/jobs/{name}";
        // An interrupted run may have left it behind.
        await DeleteAsync(job, ct);
        try { await RunAsync(job, name, Job(server, input, databases), ct); }
        finally { await TryDeleteAsync(job); }
    }

    private static (AzureDatabase Database, AzureSecret Password)[] Databases(AzureRelease? release) =>
        [.. (release?.Services ?? []).SelectMany(service => service.Database is { } database ? new[] { (database, service.Secrets.Single(secret => secret.Name == database.Password)) } : [])];

    private JsonObject Job(AzureDatabaseServer server, AzureApplicationInput input, (AzureDatabase Database, AzureSecret Password)[] databases) => new()
    {
        ["location"] = scope.Location,
        ["tags"] = new JsonObject { ["managed-by"] = "packboat", ["packboat-environment"] = input.EnvironmentId.ToString("D") },
        ["identity"] = new JsonObject
        {
            // One identity reads the passwords, the other may change the server. Applications only ever get the first.
            ["type"] = "UserAssigned", ["userAssignedIdentities"] = new JsonObject { [environment.AppsIdentityId] = new JsonObject(), [server.SetupIdentityId] = new JsonObject() }
        },
        ["properties"] = new JsonObject
        {
            ["environmentId"] = environment.EnvironmentId, ["workloadProfileName"] = "Consumption",
            ["configuration"] = new JsonObject
            {
                ["triggerType"] = "Manual", ["manualTriggerConfig"] = new JsonObject { ["parallelism"] = 1, ["replicaCompletionCount"] = 1 },
                ["replicaTimeout"] = 180, ["replicaRetryLimit"] = 2,
                ["secrets"] = new JsonArray([.. databases.Select(row => new JsonObject
                {
                    ["name"] = Secret(row.Database), ["keyVaultUrl"] = row.Password.Id, ["identity"] = environment.AppsIdentityId
                })])
            },
            ["template"] = new JsonObject
            {
                ["containers"] = new JsonArray(new JsonObject
                {
                    ["name"] = "setup", ["image"] = Image, ["command"] = new JsonArray("sh", "-c", Script.Value),
                    ["resources"] = new JsonObject { ["cpu"] = 0.25, ["memory"] = "0.5Gi" },
                    ["env"] = new JsonArray([
                        Variable("PGHOST", server.Host), Variable("PGUSER", server.SetupUser), Variable("PGSSLMODE", "require"), Variable("PGCONNECT_TIMEOUT", "15"),
                        Variable("CLIENT_ID", server.SetupClientId.ToString("D")),
                        Variable("DATABASES", string.Join(' ', databases.Select(row => row.Database.Name))),
                        .. databases.Select(row => new JsonObject { ["name"] = "PASSWORD_" + row.Database.Name, ["secretRef"] = Secret(row.Database) })])
                })
            }
        }
    };

    private static JsonObject Variable(string name, string value) => new() { ["name"] = name, ["value"] = value };
    private static string Secret(AzureDatabase database) => database.Name.Replace('_', '-');

    private async Task RunAsync(string job, string name, JsonObject body, CancellationToken ct)
    {
        using (var created = await azure.SendAsync(HttpMethod.Put, AzureManagement.Url(job, Version), body, ct)) await AzureManagement.RequireAsync(created, "prepare the database", ct);
        while (true)
        {
            var state = (string?)(await azure.ReadAsync(job, Version, ct))?["properties"]?["provisioningState"];
            if (state == "Succeeded") break;
            if (state is null or "Failed" or "Canceled") throw new CloudOperationException("Azure could not create the job that prepares the database.");
            await Task.Delay(azure.Interval, ct);
        }
        using (var started = await azure.SendAsync(HttpMethod.Post, AzureManagement.Url($"{job}/start", Version), null, ct)) await AzureManagement.RequireAsync(started, "prepare the database", ct);
        while (true)
        {
            var runs = (await azure.PagesAsync($"{job}/executions", Version, ct)).Select(run => (string?)run["properties"]?["status"] ?? (string?)run["status"]).ToArray();
            if (runs.Contains("Succeeded")) return;
            // Azure may take a moment to list the run. Repeating the start call can also give two of them.
            if (runs.Length > 0 && runs.All(status => status is "Failed" or "Stopped" or "Degraded"))
                throw new CloudOperationException($"The database could not be prepared. The logs of {name} in Azure tell why.");
            await Task.Delay(azure.Interval, ct);
        }
    }

    private async Task DeleteAsync(string job, CancellationToken ct)
    {
        if (await azure.ReadAsync(job, Version, ct) is null) return;
        using var response = await azure.SendAsync(HttpMethod.Delete, AzureManagement.Url(job, Version), null, ct);
        if (response.StatusCode != HttpStatusCode.NotFound) await AzureManagement.RequireAsync(response, "clean up after preparing the database", ct);
        while (await azure.ReadAsync(job, Version, ct) is not null) await Task.Delay(azure.Interval, ct);
    }

    /// <summary>A job that stays behind does nothing by itself, so it must not fail a deployment.</summary>
    private async Task TryDeleteAsync(string job)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try { await DeleteAsync(job, limit.Token); }
        catch (Exception error) when (error is CloudOperationException or OperationCanceledException) { }
    }
}
