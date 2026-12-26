using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Azure.Core;

namespace Nuplane.Portal.Persistence;

public interface IHostedBerthObserver
{
    string Provider { get; }
    Task<HostedObservation> ObserveAsync(CloudConnection connection, CancellationToken ct);
}

// Version stays inside the protected review and worker journal. It does not expose ARM configuration.
public sealed record HostedObservation(string State, string? Revision, string? Image, string? Health, string? Endpoint, string? Version, string? Detail = null,
    string? ResourceVersion = null);
// A local reference to a provider-owned app. This record grants no provider permissions.
public sealed class HostedResourceRegistration
{
    public Guid OrganizationId { get; init; }
    public Guid Id { get; init; }
    public Guid FromProjectId { get; init; }
    public Guid ConnectionId { get; init; }
    public required string Provider { get; init; }
    public required string ResourceId { get; init; }
    public required string ScopeHash { get; init; }
    public required string ObservedVersion { get; init; }
    public Guid ActorId { get; init; }
    public required string Actor { get; init; }
    public DateTime ObservedUtc { get; init; }
    public DateTime RegisteredUtc { get; init; }
}

public sealed class HostedTargetException(string message) : Exception(message)
{
    /// <summary>Whether the same request can work a little later.</summary>
    public bool Temporary { get; init; }
}

public sealed class AzureHostedBerthObserver(HttpClient http, AzureCloudAuthentication authentication) : IHostedBerthObserver
{
    public string Provider => "azure";
    public async Task<HostedObservation> ObserveAsync(CloudConnection connection, CancellationToken ct)
    {
        var scope = connection.AzureScope();
        var target = scope.ContainerApp ?? throw new HostedTargetException("The Container App is not configured.");
        return await new AzureContainerApp(http).ObserveAsync(scope, target, authentication.ObservationCredential(connection), ct);
    }
}

public sealed record AzureAppSnapshot(JsonObject Body, EntityTagHeaderValue? Etag)
{
    public JsonObject Properties => Body["properties"] as JsonObject ?? throw new InvalidDataException("Azure returned no Container App properties.");
    public string? ReadyRevision => (string?)Properties["latestReadyRevisionName"];
    public string Version(string state, string revision, string image, string? health, bool failedLatest)
    {
        // Use the actual deployment configuration. ARM can reorder named lists or return a new
        // ETag on an equivalent response. The latest wire ETag is used separately for If-Match.
        var reviewed = new JsonArray((string?)Properties["latestRevisionName"], ReadyRevision, (string?)Properties["runningStatus"],
            (string?)Body["location"], (string?)Properties["environmentId"], (string?)Properties["managedEnvironmentId"], (string?)Properties["workloadProfileName"],
            Canonical(Body["identity"], "identity"), Canonical(Properties["configuration"], "configuration"),
            Canonical(Properties["template"], "template"), state, revision, image, health, failedLatest);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(reviewed.ToJsonString())));
    }
    private static JsonNode? Canonical(JsonNode? node, string path)
    {
        if (node is JsonObject obj) return new JsonObject(obj.OrderBy(field => field.Key, StringComparer.Ordinal)
            .Select(field => KeyValuePair.Create(field.Key, Canonical(field.Value, path + "." + field.Key))));
        if (node is not JsonArray array) return node?.DeepClone();
        var key = path switch
        {
            "configuration.secrets" or "configuration.ingress.customDomains" or "template.containers" or "template.volumes" => "name",
            "configuration.registries" => "server", "configuration.identitySettings" => "identity", _ => null
        };
        IEnumerable<JsonNode?> items = array;
        if (key is not null && array.All(item => item is JsonObject && item[key] is JsonValue))
            items = array.OrderBy(item => (string?)item![key], StringComparer.Ordinal);
        return new JsonArray(items.Select(item => Canonical(item, path + "[]")).ToArray());
    }
}

public sealed class AzureContainerApp(HttpClient http)
{
    private static readonly TokenRequestContext Arm = new(["https://management.azure.com/.default"]);

    public async Task<AzureAppSnapshot> TargetAsync(AzureCloudScope scope, ContainerAppTarget target, TokenCredential credential, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, scope.AppId(target), credential, null, null, ct);
        response.EnsureSuccessStatusCode();
        var body = await ReadAsync(response, ct);
        if (!string.Equals((string?)body["id"], scope.AppId(target), StringComparison.OrdinalIgnoreCase))
            throw new HostedTargetException("Azure returned a different Container App resource.");
        var snapshot = new AzureAppSnapshot(body, response.Headers.ETag);
        var properties = snapshot.Properties;
        if (!Guid.TryParse((string?)body["identity"]?["principalId"], out var principal) || principal != target.PullPrincipalId ||
            !Guid.TryParse((string?)body["identity"]?["tenantId"], out var tenant) || tenant != scope.TenantId ||
            !string.Equals((string?)properties["configuration"]?["activeRevisionsMode"], "Single", StringComparison.OrdinalIgnoreCase))
            throw new HostedTargetException("The Container App must use single-revision mode and its approved system-assigned identity.");
        _ = Container(properties["template"]!, target.Container);
        return snapshot;
    }

    public async Task<JsonObject?> RevisionAsync(string path, string name, TokenCredential credential, CancellationToken ct)
    {
        if (name.Length is 0 or > 128 || !name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
            throw new InvalidDataException("Azure returned an invalid revision name.");
        var revisionPath = path + "/revisions/" + name;
        using var response = await SendAsync(HttpMethod.Get, revisionPath, credential, null, null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        var body = await ReadAsync(response, ct);
        if (!string.Equals((string?)body["id"], revisionPath, StringComparison.OrdinalIgnoreCase))
            throw new HostedTargetException("Azure returned a different Container App revision.");
        return body["properties"] as JsonObject ?? throw new InvalidDataException("Azure returned no Container App revision properties.");
    }

    public async Task<HostedObservation> ObserveAsync(AzureCloudScope scope, ContainerAppTarget target, TokenCredential credential, CancellationToken ct)
    {
        var snapshot = await TargetAsync(scope, target, credential, ct);
        // A settled, independently verified app can be registered even with no readable release.
        var provisioning = (string?)snapshot.Properties["provisioningState"];
        var resourceVersion = provisioning is "Succeeded" or "Failed" or "Canceled"
            ? snapshot.Version("Resource", scope.AppId(target), target.Container, provisioning, false) : null;
        try
        {
            var observation = await ObserveAsync(scope, target, credential, snapshot, ct);
            return observation with { ResourceVersion = resourceVersion };
        }
        catch (HttpRequestException) when (resourceVersion is not null && !ct.IsCancellationRequested)
        {
            return new("Unavailable", null, null, null, null, null,
                "Azure verified the Container App, but its runtime revision could not be read.", resourceVersion);
        }
    }

    public async Task<HostedObservation> ObserveAsync(AzureCloudScope scope, ContainerAppTarget target, TokenCredential credential,
        AzureAppSnapshot snapshot, CancellationToken ct)
    {
        var current = snapshot.Properties;
        var ready = snapshot.ReadyRevision;
        var latest = (string?)current["latestRevisionName"];
        var settled = (string?)current["provisioningState"] is "Succeeded" or "Failed" or "Canceled";
        if ((string?)current["runningStatus"] is "Stopped" or "Stopping")
            return new("NotReady", null, null, null, null, null, "Azure reports that the Container App is stopped.");
        var path = scope.AppId(target);
        var revision = string.IsNullOrEmpty(ready) ? null : await RevisionAsync(path, ready, credential, ct);
        var latestRevision = latest == ready ? revision : settled && !string.IsNullOrEmpty(latest)
            ? await RevisionAsync(path, latest, credential, ct) : null;
        var failedLatest = settled && latestRevision is not null && TerminalFailure(latestRevision);
        var health = (string?)revision?["healthState"];
        var ingress = current["configuration"]?["ingress"];
        if (revision is not null && ready is not null && (bool?)revision["active"] == true && health == "Healthy" &&
            !TerminalFailure(revision) && (string?)revision["runningState"] != "Stopped" &&
            (ingress is null || revision["trafficWeight"] is null || (int?)revision["trafficWeight"] == 100))
        {
            var image = (string?)Container(revision["template"], target.Container)["image"];
            if (string.IsNullOrWhiteSpace(image)) throw new InvalidDataException("Azure returned no image for the ready revision.");
            var host = (string?)ingress?["fqdn"];
            var transport = ((string?)ingress?["transport"])?.ToLowerInvariant();
            var endpoint = (bool?)ingress?["external"] == true && transport is null or "auto" or "http" or "http2" &&
                Uri.CheckHostName(host) == UriHostNameType.Dns && host!.Contains('.') ? "https://" + host + "/" : null;
            var stable = settled && (latest == ready || failedLatest);
            var detail = failedLatest ? "The previous ready revision is serving after the newest revision failed." :
                stable ? null : "The previous ready revision is serving while Azure changes the app.";
            return new("Serving", ready, image, health, endpoint, stable ? snapshot.Version("Serving", ready, image, health, failedLatest) : null, detail);
        }
        if (failedLatest && latest is not null && (string?)Container(latestRevision!["template"], target.Container)["image"] is { Length: > 0 } failedImage)
        {
            var observedHealth = (string?)latestRevision["healthState"];
            return new("NotReady", latest, failedImage, observedHealth, null, snapshot.Version("NotReady", latest, failedImage, observedHealth, true),
                "Azure reports a failed revision. A reviewed deployment can replace this revision.");
        }
        return new("NotReady", null, null, health, null, null, "Azure has not confirmed an active serving revision or a stable failed revision.");
    }

    public async Task<DeploymentResult?> ObserveRolloutAsync(AzureCloudScope scope, ContainerAppTarget target, TokenCredential credential,
        string expectedRevision, string expectedImage, CancellationToken ct)
    {
        var current = (await TargetAsync(scope, target, credential, ct)).Properties;
        // An accepted replacement may take time to appear. A failed prior revision is precisely
        // the baseline a recovery is authorized to replace, not the outcome of that new rollout.
        if ((string?)current["latestRevisionName"] != expectedRevision) return null;
        if ((string?)current["provisioningState"] is "Failed" or "Canceled")
            throw new HostedTargetException("Azure reported that the requested Container App rollout failed.");
        var revision = await RevisionAsync(scope.AppId(target), expectedRevision, credential, ct);
        if (revision is null) return null;
        if ((string?)revision["provisioningState"] is "Failed" or "ProvisioningFailed" || (string?)revision["runningState"] is "Failed" or "Degraded")
            throw new HostedTargetException("The new Container App revision did not become healthy. Check its Azure logs.");
        if ((string?)current["latestReadyRevisionName"] != expectedRevision || (bool?)revision["active"] != true ||
            (string?)revision["healthState"] != "Healthy" || (string?)current["runningStatus"] is "Stopped" or "Stopping" ||
            current["configuration"]?["ingress"] is not null && revision["trafficWeight"] is { } traffic && (int)traffic != 100) return null;
        if ((string?)Container(revision["template"], target.Container)["image"] != expectedImage)
            throw new HostedTargetException("The ready Container App revision does not match the approved image digest.");
        return new(expectedRevision, expectedImage);
    }

    public async Task RequireBaselineAsync(AzureCloudScope scope, ContainerAppTarget target, TokenCredential credential,
        AzureAppSnapshot snapshot, DeploymentInput input, CancellationToken ct)
    {
        if (input.PreviousVersion is null) return; // A previously queued deployment from an earlier release.
        var observed = await ObserveAsync(scope, target, credential, snapshot, ct);
        if (observed.Version != input.PreviousVersion || observed.Revision != input.PreviousRevision)
            throw new HostedTargetException("The Container App changed after review. Review the current revision again.");
    }

    private static bool TerminalFailure(JsonObject revision) =>
        (string?)revision["provisioningState"] is "ProvisioningFailed" or "Failed" or "Canceled" ||
        (string?)revision["runningState"] is "Failed" or "Degraded" ||
        (string?)revision["healthState"] == "Unhealthy" && (string?)revision["runningState"] == "Running";

    public static JsonObject Container(JsonNode? template, string name) => template?["containers"]?.AsArray().OfType<JsonObject>()
        .SingleOrDefault(item => (string?)item["name"] == name) ?? throw new HostedTargetException("The configured container is missing from this Container App.");

    public async Task PatchAsync(string path, TokenCredential credential, JsonObject patch, EntityTagHeaderValue? etag, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Patch, path, credential, patch, etag, ct);
        if (response.StatusCode == HttpStatusCode.PreconditionFailed)
            throw new HostedTargetException("The Container App changed after review. Review the current revision again.");
        response.EnsureSuccessStatusCode();
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, TokenCredential credential, JsonObject? patch,
        EntityTagHeaderValue? etag, CancellationToken ct)
    {
        var token = await credential.GetTokenAsync(Arm, ct);
        using var request = new HttpRequestMessage(method, $"https://management.azure.com{path}?api-version=2025-01-01");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        if (etag is not null) request.Headers.IfMatch.Add(etag);
        if (patch is not null) request.Content = JsonContent.Create(patch);
        return await http.SendAsync(request, ct);
    }

    private static async Task<JsonObject> ReadAsync(HttpResponseMessage response, CancellationToken ct) =>
        await response.Content.ReadFromJsonAsync<JsonObject>(ct) ?? throw new InvalidDataException("Azure returned no Container App details.");
}
