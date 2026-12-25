using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Hosting;

/// <summary>
/// Exercises the production ARM reader with the wire shapes returned by the Container App and revision APIs.
/// Every test starts from a healthy app with one ready revision.
/// </summary>
public sealed class AzureContainerAppTests : IDisposable
{
    private const string Ready = "hosted--release1";
    private const string Rolling = "hosted--rolling";
    private const string Image = "workload.azurecr.io/nuplane/api@sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private readonly ContainerAppTarget _target = new("hosted", "apps", "service", Guid.NewGuid());
    private readonly AzureCloudScope _scope;
    private readonly string _path;
    private readonly JsonObject _app;
    private readonly JsonObject _properties;
    private readonly JsonObject _config;
    private readonly JsonObject _ingress;
    private readonly JsonObject _revisionBody;
    private readonly JsonObject _revision;
    private readonly JsonObject _rollingRevision;
    private readonly List<string> _calls = [];
    private readonly TestCredential _token = new();
    private readonly HttpClient _http;
    private readonly AzureContainerApp _client;
    private EntityTagHeaderValue _etag = new("\"initial\"");
    private string? _forbidden;
    private bool _revisionMissing;

    public AzureContainerAppTests()
    {
        _scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "registry-rg", "westeurope", _target, false, null, null);
        _path = _scope.AppId(_target);
        _ingress = new() { ["external"] = true, ["transport"] = "auto", ["fqdn"] = "hosted.env.example" };
        _config = new()
        {
            ["activeRevisionsMode"] = "Single", ["ingress"] = _ingress,
            ["secrets"] = new JsonArray(new JsonObject { ["name"] = "a" }, new JsonObject { ["name"] = "b" }),
            ["registries"] = new JsonArray(new JsonObject { ["server"] = "a.example" }, new JsonObject { ["server"] = "b.example" }),
            ["identitySettings"] = new JsonArray(new JsonObject { ["identity"] = "first" }, new JsonObject { ["identity"] = "second" })
        };
        _properties = new()
        {
            ["runningStatus"] = "Running", ["provisioningState"] = "Succeeded",
            ["latestRevisionName"] = Ready, ["latestReadyRevisionName"] = Ready,
            ["configuration"] = _config, ["template"] = Template("example/can-change:latest")
        };
        _app = new() { ["id"] = _path, ["properties"] = _properties, ["identity"] = new JsonObject {
            ["principalId"] = _target.PullPrincipalId.ToString(), ["tenantId"] = _scope.TenantId.ToString() } };
        _revision = new() { ["active"] = true, ["healthState"] = "Healthy", ["runningState"] = "Running",
            ["provisioningState"] = "Provisioned", ["trafficWeight"] = 100, ["template"] = Template(Image) };
        _revisionBody = new() { ["id"] = _path + "/revisions/" + Ready, ["properties"] = _revision };
        _rollingRevision = new() { ["active"] = false, ["runningState"] = "Activating", ["healthState"] = "None",
            ["provisioningState"] = "Provisioning", ["template"] = Template("workload:other") };
        _http = new(new RoutingHandler(Respond));
        _client = new(_http);
    }

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task Observes_the_ready_revision_with_one_app_and_one_revision_read()
    {
        Check(await Read() is { State: "Serving", Revision: Ready, Image: Image, Health: "Healthy",
            Endpoint: "https://hosted.env.example/", Version.Length: 64, ResourceVersion.Length: 64 });
        Check(_calls.SequenceEqual([_path, _path + "/revisions/" + Ready]));
    }

    [Fact]
    public async Task Rollout_completes_when_the_requested_revision_is_ready() =>
        Check(await Rollout(Ready) == new DeploymentResult(Ready, Image));

    [Fact]
    public async Task Failed_provisioning_fails_only_the_revision_it_belongs_to()
    {
        _properties["provisioningState"] = "Failed";
        Check(await Rollout("hosted--replacement") is null);
        await Assert.ThrowsAnyAsync<HostedTargetException>(() => Rollout(Ready));
    }

    [Fact]
    public async Task Denied_revision_read_hides_details_but_keeps_the_resource_version()
    {
        var initial = await Read();
        _forbidden = _path + "/revisions/" + Ready;
        var restricted = await Read();
        Check(restricted is { State: "Unavailable", Endpoint: null, Revision: null, Version: null });
        Check(restricted.ResourceVersion == initial.ResourceVersion);
    }

    [Fact]
    public async Task Denied_app_read_is_reported()
    {
        _forbidden = _path;
        var error = await Assert.ThrowsAnyAsync<HttpRequestException>(Read);
        Check(error.StatusCode == HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Version_ignores_the_etag_and_the_order_of_unordered_lists()
    {
        var initial = await Read();
        foreach (var field in new[] { "secrets", "registries", "identitySettings" })
            _config[field] = new JsonArray(_config[field]!.AsArray().Reverse().Select(row => row?.DeepClone()).ToArray());
        _etag = new("\"changed-wire-order\"");
        var reordered = await Read();
        Check(reordered.Version == initial.Version && reordered.ResourceVersion == initial.ResourceVersion);
    }

    [Fact]
    public async Task Version_changes_with_the_order_of_container_arguments()
    {
        var command = _properties["template"]!["containers"]![1]!;
        command["args"] = new JsonArray("first", "second");
        var ordered = await Read();
        command["args"] = new JsonArray("second", "first");
        Check((await Read()).Version != ordered.Version);
    }

    [Fact]
    public async Task Version_changes_with_ingress_and_secret_configuration()
    {
        var initial = await Read();
        _ingress["external"] = false;
        Check((await Read()).Version != initial.Version);
        _ingress["external"] = true;
        _ingress["transport"] = "http2";
        var transport = await Read();
        Check(transport.Version != initial.Version);
        _config["secrets"]![0]!["keyVaultUrl"] = "https://example.vault.azure.net/secrets/replacement";
        Check((await Read()).Version != transport.Version);
    }

    [Fact]
    public async Task Keeps_serving_the_ready_revision_during_and_after_a_failed_rollout()
    {
        var initial = await Read();
        _properties["latestRevisionName"] = Rolling;
        Check(await Read() is { State: "Serving", Revision: Ready, Image: Image, Version: null });
        _rollingRevision["runningState"] = "Failed";
        Check(await Read() is { State: "Serving", Revision: Ready, Version: not null } failed && failed.Version != initial.Version);
    }

    [Fact]
    public async Task Failed_first_revision_is_not_ready_and_can_be_replaced()
    {
        _properties["latestRevisionName"] = Rolling;
        _properties["latestReadyRevisionName"] = null;
        _rollingRevision["runningState"] = "Failed";
        var failed = await Read();
        Check(failed is { State: "NotReady", Revision: Rolling, Endpoint: null, Version: not null });
        _rollingRevision["template"] = Template("workload:new-failed");
        Check((await Read()).Version != failed.Version);
    }

    [Theory]
    [InlineData("external", false)]
    [InlineData("transport", "Tcp")]
    [InlineData("fqdn", "invalid host")]
    public async Task Hides_an_endpoint_a_browser_cannot_open(string field, object value)
    {
        _ingress[field] = JsonValue.Create(value);
        Check(await Read() is { State: "Serving", Endpoint: null });
    }

    [Theory]
    [InlineData("healthState", "Unhealthy")]
    [InlineData("trafficWeight", 0)]
    [InlineData("active", false)]
    public async Task Revision_that_cannot_serve_is_not_ready(string field, object value)
    {
        _revision[field] = JsonValue.Create(value);
        Check(await Read() is { State: "NotReady", Endpoint: null });
    }

    [Fact]
    public async Task Missing_revision_is_not_ready()
    {
        _revisionMissing = true;
        Check((await Read()).State == "NotReady");
    }

    [Fact]
    public async Task Unhealthy_revision_can_be_recovered_until_its_configuration_changes()
    {
        _revision["healthState"] = "Unhealthy";
        var recovery = await Read();
        Check(recovery is { State: "NotReady", Revision: Ready, Health: "Unhealthy", Endpoint: null, Version: not null });
        var intent = new DeploymentInput(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Image, Image.Split('@')[1], recovery.Version, recovery.Revision);
        await RequireBaseline(intent);
        _config["secrets"]![0]!["keyVaultUrl"] = "https://example.vault.azure.net/secrets/replacement";
        await Assert.ThrowsAnyAsync<HostedTargetException>(() => RequireBaseline(intent));
    }

    [Fact]
    public async Task Stopped_app_is_read_without_its_revision()
    {
        var initial = await Read();
        _calls.Clear();
        _properties["runningStatus"] = "Stopped";
        var stopped = await Read();
        Check(stopped is { State: "NotReady", Revision: null, Image: null, Endpoint: null, Version: null, ResourceVersion.Length: 64 });
        Check(stopped.ResourceVersion != initial.ResourceVersion);
        Check(_calls.SequenceEqual([_path]));
        _properties["provisioningState"] = "Updating";
        Check((await Read()).ResourceVersion is null);
    }

    [Fact]
    public async Task Rejects_multiple_revision_mode()
    {
        _config["activeRevisionsMode"] = "Multiple";
        await Assert.ThrowsAnyAsync<HostedTargetException>(Read);
    }

    [Fact]
    public async Task Rejects_an_app_with_another_identity()
    {
        _app["identity"]!["principalId"] = Guid.NewGuid().ToString();
        await Assert.ThrowsAnyAsync<HostedTargetException>(Read);
    }

    [Fact]
    public async Task Rejects_a_revision_with_another_id()
    {
        _revisionBody["id"] = _path + "/revisions/other";
        await Assert.ThrowsAnyAsync<HostedTargetException>(Read);
    }

    [Fact]
    public async Task Rejects_a_revision_without_the_approved_container()
    {
        _revision["template"] = new JsonObject { ["containers"] = new JsonArray() };
        await Assert.ThrowsAnyAsync<HostedTargetException>(Read);
    }

    private Task<HostedObservation> Read() => _client.ObserveAsync(_scope, _target, _token, TestContext.Current.CancellationToken);

    private Task<DeploymentResult?> Rollout(string revision) =>
        _client.ObserveRolloutAsync(_scope, _target, _token, revision, Image, TestContext.Current.CancellationToken);

    private async Task RequireBaseline(DeploymentInput intent)
    {
        var ct = TestContext.Current.CancellationToken;
        var snapshot = await _client.TargetAsync(_scope, _target, _token, ct);
        await _client.RequireBaselineAsync(_scope, _target, _token, snapshot, intent, ct);
    }

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        Check(request.Method == HttpMethod.Get && request.Content is null);
        Check(request.RequestUri!.Host == "management.azure.com" && request.RequestUri.Query == "?api-version=2025-01-01");
        Check(request.Headers.Authorization is { Scheme: "Bearer", Parameter: "fixture-only" });
        var resource = request.RequestUri.AbsolutePath;
        _calls.Add(resource);
        if (resource == _forbidden) return new(HttpStatusCode.Forbidden);
        if (resource == _path) return new(HttpStatusCode.OK) { Content = JsonContent.Create(_app), Headers = { ETag = _etag } };
        if (resource == _path + "/revisions/" + Rolling) return new(HttpStatusCode.OK)
            { Content = JsonContent.Create(new JsonObject { ["id"] = resource, ["properties"] = _rollingRevision.DeepClone() }) };
        Check(resource == _path + "/revisions/" + Ready);
        return _revisionMissing ? new(HttpStatusCode.NotFound) : new(HttpStatusCode.OK) { Content = JsonContent.Create(_revisionBody) };
    }

    private static JsonObject Template(string selected) => new() { ["containers"] = new JsonArray(
        new JsonObject { ["name"] = "sidecar", ["image"] = "sidecar:other" }, new JsonObject { ["name"] = "service", ["image"] = selected }) };

    private sealed class TestCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext request, CancellationToken ct) =>
            request.Scopes.SequenceEqual(["https://management.azure.com/.default"])
                ? new("fixture-only", DateTimeOffset.UtcNow.AddMinutes(2)) : throw new InvalidOperationException("Unexpected token scope.");

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext request, CancellationToken ct) =>
            ValueTask.FromResult(GetToken(request, ct));
    }
}
