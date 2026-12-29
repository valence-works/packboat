using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Registry;

/// <summary>
/// Exercises the real metadata resolver with organization-owned credentials in SQLite.
/// All HTTP traffic, including the private token service, stays in memory.
/// </summary>
public sealed class OciRegistryTests : IAsyncLifetime
{
    private const string ManifestType = "application/vnd.oci.image.manifest.v1+json";
    private const string IndexType = "application/vnd.oci.image.index.v1+json";
    private const string ConfigType = "application/vnd.oci.image.config.v1+json";
    private static readonly string ForeignDigest = "sha256:" + new string('8', 64);
    private static readonly OciSource Public = new("public", "Published registry", "public.example", "samples");
    private static readonly IWebHostEnvironment HostEnvironment = WebApplication.CreateBuilder().Environment;

    private readonly Guid _org = Guid.NewGuid();
    private readonly Guid _resource = Guid.NewGuid();
    private readonly string _secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
    private readonly string _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    private readonly IConfiguration _config;
    private readonly WorkspaceCredentials _credentials;
    private readonly OciSource _private;
    private readonly SqliteConnection _sqlite = new("Data Source=:memory:");
    private readonly SqlitePortalDb _db;
    private readonly List<string> _calls = [];
    private readonly byte[] _imageConfig = JsonSerializer.SerializeToUtf8Bytes(new { os = "linux", architecture = "amd64" });
    private readonly byte[] _manifest;
    private readonly byte[] _index;
    private readonly HttpClient _http;
    private readonly OciRegistry _registry;
    private Fault _fault;

    private enum Fault { None, CorruptConfig, DeniedCredentials, ForeignChallenge }

    public OciRegistryTests()
    {
        _config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Workspace:CredentialKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["Oci:Sources:review:OrganizationId"] = _org.ToString(), ["Oci:Sources:review:Registry"] = "review.azurecr.io",
            ["Oci:Sources:review:RegistryId"] = _resource.ToString(), ["Oci:Sources:review:Namespace"] = "team",
        }).Build();
        _credentials = new(_config);
        _private = OciSources.For(_org, null, _config).Single();
        _manifest = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 2, mediaType = ManifestType,
            config = new { mediaType = ConfigType, digest = Digest(_imageConfig) }, layers = Array.Empty<object>() });
        _index = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 2, mediaType = IndexType, manifests = new[] {
            new { mediaType = ManifestType, digest = ForeignDigest, platform = new { os = "linux", architecture = "arm64" } },
            new { mediaType = ManifestType, digest = Digest(_manifest), platform = new { os = "linux", architecture = "amd64" } } } });
        _db = new(new DbContextOptionsBuilder<SqlitePortalDb>().UseSqlite(_sqlite).Options);
        _http = new(new RoutingHandler(Respond));
        _registry = Resolver(_http);
    }

    public async ValueTask InitializeAsync()
    {
        await _sqlite.OpenAsync();
        await _db.Database.EnsureCreatedAsync();
        _db.Organizations.Add(new Organization { Id = _org, Name = "Fixture", Slug = "fixture" });
        _db.Resources.Add(new WorkspaceResource { Id = _resource, OrganizationId = _org, Kind = ResourceKind.Registry, Address = "review.azurecr.io",
            Name = "Private registry", NameKey = "PRIVATE REGISTRY", Credential = _credentials.Protect(_org, _resource, "reader", _secret) });
        await _db.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _db.DisposeAsync();
        await _sqlite.DisposeAsync();
    }

    [Fact]
    public async Task Resolves_a_private_tag_to_the_requested_platform()
    {
        var artifact = await Review(_private, "team/api", "stable");
        Check(artifact is { Verification: "Unknown", Ticket: null });
        Check(artifact!.Digest == Digest(_manifest) && artifact.SourceDigest == Digest(_index) && artifact.Registry == _private.Registry);
        Check(_calls.Contains("cdn.example/image-config") && !_calls.Any(c => c.EndsWith(ForeignDigest)));
    }

    [Fact]
    public async Task Resolves_a_single_platform_image_anonymously()
    {
        var artifact = await Review(Public, "samples/web", "single");
        Check(artifact is not null && artifact.Digest == artifact.SourceDigest && artifact.Image == "public.example/samples/web");
    }

    [Fact]
    public async Task Returns_nothing_for_an_unknown_tag() =>
        Check(await Review(Public, "samples/web", "missing") is null);

    [Fact]
    public async Task Rejects_requests_outside_the_grant_before_any_call()
    {
        await Assert.ThrowsAnyAsync<InvalidDataException>(() => Review(_private, "team2/api", "stable"));
        await Assert.ThrowsAnyAsync<InvalidDataException>(() => Review(_private, "team/api", "../tags"));
        await Assert.ThrowsAnyAsync<InvalidDataException>(() => Review(_private, "team/api", "stable", org: Guid.NewGuid()));
        Check(_calls.Count == 0);
    }

    [Theory]
    [InlineData("single", "linux/arm64")] // The only image is for another platform.
    [InlineData("stable", "linux/s390x")] // The index has no such platform.
    public async Task Rejects_a_platform_the_image_does_not_provide(string tag, string platform) =>
        await Assert.ThrowsAsync<UnsuitableImageException>(() => Review(_private, "team/api", tag, platform));

    [Fact]
    public async Task Rejects_a_listed_image_with_other_content_than_its_digest() =>
        await Assert.ThrowsAsync<InvalidDataException>(() => Review(_private, "team/api", "stable", "linux/arm64"));

    // Designing has no deployment target, so it accepts any supported platform and still pins the index.
    [Fact]
    public async Task Design_review_picks_a_supported_platform_and_pins_the_index()
    {
        var artifact = await ReviewAny(_private, "team/api", "stable");
        Check(artifact is { Platform: "linux/amd64" } && artifact.SourceDigest == Digest(_index) && artifact.Digest == Digest(_manifest));
    }

    [Fact]
    public async Task Design_review_falls_back_from_a_platform_the_image_does_not_provide()
    {
        var artifact = await ReviewAny(_private, "team/api", "single", "linux/arm64");
        Check(artifact is { Platform: "linux/amd64" } && artifact.SourceDigest == Digest(_manifest));
    }

    [Fact]
    public async Task Design_review_returns_nothing_for_an_unknown_tag() =>
        Check(await ReviewAny(Public, "samples/web", "missing") is null);

    [Fact]
    public async Task Rejects_corrupt_config_bytes()
    {
        _fault = Fault.CorruptConfig;
        await Assert.ThrowsAnyAsync<InvalidDataException>(() => Review(_private, "team/api", "stable"));
        await Assert.ThrowsAnyAsync<InvalidDataException>(() => ReviewAny(_private, "team/api", "stable"));
    }

    [Fact]
    public async Task Reports_denied_credentials()
    {
        _fault = Fault.DeniedCredentials;
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => Review(_private, "team/api", "stable"));
    }

    [Fact]
    public async Task Never_follows_a_token_challenge_to_another_host()
    {
        _fault = Fault.ForeignChallenge;
        await Assert.ThrowsAnyAsync<InvalidDataException>(() => Review(Public, "samples/web", "stable"));
        Check(!_calls.Any(c => c.StartsWith("other.example")));
    }

    // Reads metadata from Docker Hub, so it runs only on request. See docs/testing.md.
    [Fact(Explicit = true)]
    public async Task Official_Orchard_image_matches_the_curated_release()
    {
        using var http = new HttpClient(WorkspaceNetwork.CreateHandler(HostEnvironment, _config, developmentLoopback: false));
        var template = DeploymentTemplates.ById("orchard-core")!;
        var reference = template.Definition.Artifact;
        var artifact = await Resolver(http).ReviewAsync(_org, template.Source, template.Source.Namespace, reference.Reference, reference.Platform,
            TestContext.Current.CancellationToken);
        Check(artifact is not null && template.MatchesArtifact(artifact));
    }

    [Theory(Explicit = true)]
    [InlineData("quay.io", "keycloak/keycloak", "26.6")]
    [InlineData("ghcr.io", "umami-software/umami", "postgresql-latest")]
    [InlineData("mcr.microsoft.com", "dotnet/aspnet", "10.0")]
    public async Task Reads_an_image_from_a_public_registry(string registry, string repository, string tag)
    {
        using var http = new HttpClient(WorkspaceNetwork.CreateHandler(HostEnvironment, _config, developmentLoopback: false));
        var source = OciSources.For(_org, null, Settings.Of(("Oci:PublicDockerHub", "true"))).Single(source => source.Registry == registry);
        Assert.NotNull(await Resolver(http).ReviewAsync(_org, source, repository, tag, "linux/amd64", TestContext.Current.CancellationToken));
    }

    private Task<OciArtifact?> Review(OciSource source, string repository, string tag, string platform = "linux/amd64", Guid? org = null) =>
        _registry.ReviewAsync(org ?? _org, source, repository, tag, platform, TestContext.Current.CancellationToken);

    private Task<OciArtifact?> ReviewAny(OciSource source, string repository, string tag, string? preferredPlatform = null) =>
        _registry.ReviewAnyAsync(_org, source, repository, tag, preferredPlatform, TestContext.Current.CancellationToken);

    private OciRegistry Resolver(HttpClient http) => new(new ClientFactory(http),
        new ContainerRegistryReleases(http, _db, _credentials, _config, HostEnvironment, new(_config, [], _credentials), new(HostEnvironment)));

    private HttpResponseMessage Respond(HttpRequestMessage request)
    {
        var uri = request.RequestUri!;
        _calls.Add(uri.Host + uri.AbsolutePath);
        var auth = request.Headers.Authorization;
        if (uri.AbsolutePath == "/oauth2/token")
        {
            Check(uri.Host == _private.Registry && auth?.Scheme == "Basic" &&
                auth.Parameter == Convert.ToBase64String(Encoding.UTF8.GetBytes("reader:" + _secret)));
            Check(Uri.UnescapeDataString(uri.Query).Contains("scope=repository:team/api:pull", StringComparison.Ordinal) &&
                !uri.Query.Contains("push", StringComparison.Ordinal));
            return _fault == Fault.DeniedCredentials ? new(HttpStatusCode.Forbidden)
                : Bytes(JsonSerializer.SerializeToUtf8Bytes(new { access_token = _token }), "application/json");
        }
        if (uri.Host == "cdn.example")
        {
            // Registry credentials must not follow the redirect.
            Check(auth is null && uri.AbsolutePath == "/image-config");
            return Bytes(_fault == Fault.CorruptConfig ? [1, 2, 3] : _imageConfig, ConfigType);
        }
        if (uri.Host == _private.Registry) Check(auth?.Scheme == "Bearer" && auth.Parameter == _token);
        else Check(uri.Host == Public.Registry && auth is null);
        if (request.Method == HttpMethod.Head)
        {
            if (_fault != Fault.ForeignChallenge) return new(HttpStatusCode.OK);
            var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            challenge.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer", "realm=\"https://other.example/token\",service=\"public.example\""));
            return challenge;
        }
        var path = uri.AbsolutePath;
        if (path.EndsWith("/manifests/missing")) return new(HttpStatusCode.NotFound);
        if (path.EndsWith("/manifests/stable")) return Bytes(_index, IndexType);
        if (path.EndsWith("/manifests/single") || path.EndsWith("/manifests/" + Digest(_manifest)) || path.EndsWith("/manifests/" + ForeignDigest))
            return Bytes(_manifest, ManifestType);
        Check(path.EndsWith("/blobs/" + Digest(_imageConfig)));
        var redirect = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
        redirect.Headers.Location = new Uri("https://cdn.example/image-config?signature=fixture");
        return redirect;
    }

    private static string Digest(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static HttpResponseMessage Bytes(byte[] data, string media)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
        response.Content.Headers.ContentType = new(media);
        return response;
    }

    private sealed class ClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }
}
