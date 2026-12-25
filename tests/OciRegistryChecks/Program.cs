using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;

if (args is ["--protected-reader"])
{
    await ProtectedReader.CheckAsync();
    return;
}

// Exercise the real metadata resolver with scoped SQLite credentials and controlled
// Distribution responses. All HTTP traffic, including the private token service, stays in memory.
TemplateChecks.Run();
ResourceChecks.Run();
DefinitionChecks.Run();
ServiceMetadataChecks.Run();
EnvironmentSettingChecks.Run();
await ApplicationReleaseChecks.RunAsync();
var org = Guid.NewGuid();
var other = Guid.NewGuid();
var resource = Guid.NewGuid();
var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
    ["Workspace:CredentialKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    ["Oci:Sources:review:OrganizationId"] = org.ToString(), ["Oci:Sources:review:Registry"] = "review.azurecr.io",
    ["Oci:Sources:review:RegistryId"] = resource.ToString(), ["Oci:Sources:review:Namespace"] = "team",
}).Build();
var env = WebApplication.CreateBuilder().Environment;
using var sqlite = new SqliteConnection("Data Source=:memory:");
await sqlite.OpenAsync();
await using var db = new SqlitePortalDb(new DbContextOptionsBuilder<SqlitePortalDb>().UseSqlite(sqlite).Options);
await db.Database.EnsureCreatedAsync();
var credentials = new WorkspaceCredentials(config);
var secret = Convert.ToBase64String(RandomNumberGenerator.GetBytes(18));
db.Organizations.Add(new Organization { Id = org, Name = "Fixture", Slug = "fixture" });
db.Resources.Add(new WorkspaceResource { Id = resource, OrganizationId = org, Kind = ResourceKind.Registry, Address = "review.azurecr.io",
    Name = "Private registry", NameKey = "PRIVATE REGISTRY", Credential = credentials.Protect(org, resource, "reader", secret) });
await db.SaveChangesAsync();
var defaults = new ConfigurationBuilder().AddInMemoryCollection().Build();
var hub = OciSources.For(org, "127.0.0.1:5000", defaults).Single(s => s.Id == "docker-hub");
Check(hub.Registry == "docker.io" && hub.RegistryId is null && hub.Contains("library/mongo") && hub.Contains("team/app"));
Check(!OciSources.For(org, null, defaults).Any());
defaults["Oci:PublicDockerHub"] = "false";
Check(OciSources.For(org, "127.0.0.1:5000", defaults).All(s => s.Id != "docker-hub"));
Check(OciSources.For(org, "127.0.0.1:5000", config).All(s => s.Id != "docker-hub"));
var settings = new ContainerSettings("unless-stopped", "mongodb", "USER", "PASSWORD", new("mongo-data", "/data/db", Guid.NewGuid(), "New"));
Check(settings.IsValid() && settings.Matches([new("USER", "admin"), new("PASSWORD", "local-example", true)]));
Check(!settings.Matches([new("USER", "admin"), new("PASSWORD", "line1\nline2", true)]));
Check(!settings.Matches([new("USER", "admin"), new("PASSWORD", "", true)]));
Check(!settings.Matches([new("USER", "admin"), new("USER", "other", true)]));
Check(!(settings with { Restart = "invalid" }).IsValid() && !(settings with { User = "--privileged" }).IsValid());
Check(!ContainerSettings.ValidVolumeName("../data") && !ContainerSettings.ValidMount("/other/../data") &&
    !ContainerSettings.ValidMount("/proc/sys") && !ContainerSettings.ValidMount("/data,source=x") && !ContainerSettings.ValidMount("/"));
Check(ContainerVolume.DockerName(org, "data") != ContainerVolume.DockerName(other, "data"));
var service = settings with { ServiceName = "notes-2", Dependency = new("db", Guid.NewGuid()) };
Check(service.IsValid() && !(service with { ServiceName = null }).IsValid() && !(service with { ServiceName = "db" }).IsValid());
Check(!(service with { Dependency = new("db", Guid.Empty) }).IsValid());
foreach (var alias in new[] { "", "../db", "other/db", "DB", "localhost", "-db", "db-", "a.b", new string('a', 49) })
    Check(!ContainerSettings.ValidService(alias));
var grant = OciSources.For(org, null, config).Single();
Check(!OciSources.For(other, null, config).Any() && grant.Contains("team/api") && !grant.Contains("team2/api") && !grant.Contains("team/../other"));
var publicSource = new OciSource("public", "Published registry", "public.example", "samples");
var grantToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
const string img = "application/vnd.oci.image.manifest.v1+json", idx = "application/vnd.oci.image.index.v1+json", cfg = "application/vnd.oci.image.config.v1+json";
var validConfig = JsonSerializer.SerializeToUtf8Bytes(new { os = "linux", architecture = "amd64" });
var configDigest = Digest(validConfig);
var child = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 2, mediaType = img, config = new { mediaType = cfg, digest = configDigest }, layers = Array.Empty<object>() });
var digest = Digest(child);
var foreignDigest = "sha256:" + new string('8', 64);
var index = JsonSerializer.SerializeToUtf8Bytes(new { schemaVersion = 2, mediaType = idx, manifests = new[] {
    new { mediaType = img, digest = foreignDigest, platform = new { os = "linux", architecture = "arm64" } },
    new { mediaType = img, digest, platform = new { os = "linux", architecture = "amd64" } } } });
var calls = new List<string>();
string scenario = "normal";
using var http = new HttpClient(new RoutingHandler(request => {
    var uri = request.RequestUri!;
    calls.Add(uri.Host + uri.AbsolutePath);
    var auth = request.Headers.Authorization;
    if (uri.AbsolutePath == "/oauth2/token")
    {
        Check(uri.Host == grant.Registry && auth?.Scheme == "Basic" && auth.Parameter == Convert.ToBase64String(Encoding.UTF8.GetBytes("reader:" + secret)));
        Check(Uri.UnescapeDataString(uri.Query).Contains("scope=repository:team/api:pull", StringComparison.Ordinal) && !uri.Query.Contains("push", StringComparison.Ordinal));
        return scenario == "denied" ? new(HttpStatusCode.Forbidden) : Bytes(JsonSerializer.SerializeToUtf8Bytes(new { access_token = grantToken }), "application/json");
    }
    if (uri.Host == "cdn.example")
    {
        Check(auth is null && uri.AbsolutePath == "/image-config");
        return Bytes(scenario == "corrupt" ? [1,2,3] : validConfig, cfg);
    }
    if (uri.Host == grant.Registry) Check(auth?.Scheme == "Bearer" && auth.Parameter == grantToken);
    else Check(uri.Host == publicSource.Registry && auth is null);
    if (request.Method == HttpMethod.Head)
    {
        if (scenario == "foreign challenge")
        {
            var challenge = new HttpResponseMessage(HttpStatusCode.Unauthorized);
            challenge.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer", "realm=\"https://other.example/token\",service=\"public.example\""));
            return challenge;
        }
        return new(HttpStatusCode.OK);
    }
    if (uri.AbsolutePath.EndsWith("/manifests/missing")) return new(HttpStatusCode.NotFound);
    if (uri.AbsolutePath.EndsWith("/manifests/stable")) return Bytes(index, idx);
    if (uri.AbsolutePath.EndsWith("/manifests/single") || uri.AbsolutePath.EndsWith("/manifests/" + digest)) return Bytes(child, img);
    if (uri.AbsolutePath.EndsWith("/manifests/" + foreignDigest)) return Bytes(child, img);
    Check(uri.AbsolutePath.EndsWith("/blobs/" + configDigest));
    var redirect = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
    redirect.Headers.Location = new Uri("https://cdn.example/image-config?signature=fixture");
    return redirect;
}));
var registry = new OciRegistry(new ClientFactory(http), new ContainerRegistryReleases(http, db, credentials, config, env, new(config, []), new(config, env)));
if (args.Contains("--upstream-orchard", StringComparer.Ordinal))
{
    // Metadata-only qualification can run on any host. Native compatibility is checked
    // independently by the production review and launch endpoints.
    using var upstream = new HttpClient(WorkspaceNetwork.CreateHandler(env, config, developmentLoopback: false));
    var resolver = new OciRegistry(new ClientFactory(upstream), new ContainerRegistryReleases(upstream, db, credentials, config, env, new(config, []), new(config, env)));
    var template = DeploymentTemplates.ById("orchard-core")!;
    var source = template.Source;
    var artifact = await resolver.ReviewAsync(org, source, source.Namespace, template.Definition.Artifact.Reference, template.Definition.Artifact.Platform, default);
    Check(artifact is not null && template.MatchesArtifact(artifact));
    Console.WriteLine("Official Orchard index, platform manifest and config match the curated release.");
}
var priv = await registry.ReviewAsync(org, grant, "team/api", "stable", "linux/amd64", default);
Check(priv is { Verification: "Unknown", Ticket: null } && priv.Digest == digest && priv.SourceDigest == Digest(index) && priv.Registry == grant.Registry);
Check(calls.Contains("cdn.example/image-config") && !calls.Any(c => c.EndsWith(foreignDigest)));
var callsBeforeDenied = calls.Count;
await Reject<InvalidDataException>(() => registry.ReviewAsync(org, grant, "team2/api", "stable", "linux/amd64", default));
await Reject<InvalidDataException>(() => registry.ReviewAsync(org, grant, "team/api", "../tags", "linux/amd64", default));
Check(calls.Count == callsBeforeDenied);
var single = await registry.ReviewAsync(org, publicSource, "samples/web", "single", "linux/amd64", default);
Check(single is not null && single.Digest == single.SourceDigest && single.Image == "public.example/samples/web");
Check(await registry.ReviewAsync(org, publicSource, "samples/web", "missing", "linux/amd64", default) is null);
await Reject<InvalidDataException>(() => registry.ReviewAsync(org, grant, "team/api", "single", "linux/arm64", default));
await Reject<InvalidDataException>(() => registry.ReviewAsync(org, grant, "team/api", "stable", "linux/arm64", default));
await Reject<InvalidDataException>(() => registry.ReviewAsync(org, grant, "team/api", "stable", "linux/s390x", default));
// Designing has no deployment target, so inspection accepts any supported build and still pins the index.
var described = await registry.ReviewAnyAsync(org, grant, "team/api", "stable", null, default);
Check(described is { Platform: "linux/amd64" } && described.SourceDigest == Digest(index) && described.Digest == digest);
var fallback = await registry.ReviewAnyAsync(org, grant, "team/api", "single", "linux/arm64", default);
Check(fallback is { Platform: "linux/amd64" } && fallback.SourceDigest == digest);
Check(await registry.ReviewAnyAsync(org, publicSource, "samples/web", "missing", null, default) is null);
var facts = ImageFacts.Read(JsonSerializer.SerializeToElement(new
{
    Env = new[] { "PASSWORD=image-default", "PATH=/bin", "bad name=x", "PATH=/usr/bin" },
    ExposedPorts = new Dictionary<string, object> { ["8080/tcp"] = new(), ["53/udp"] = new(), ["70000/tcp"] = new() },
    Volumes = new Dictionary<string, object> { ["/data"] = new(), ["/proc/sys"] = new() }, Labels = new { token = "label-secret" },
}));
Check(facts.Variables.SequenceEqual(["PASSWORD", "PATH"]) && facts.Ports.SequenceEqual([8080]) && facts.Volumes.SequenceEqual(["/data"]));
Check(PortalJson.Encode(facts) is var sent && !sent.Contains("image-default") && !sent.Contains("label-secret"));
scenario = "corrupt";
await Reject<InvalidDataException>(() => registry.ReviewAnyAsync(org, grant, "team/api", "stable", null, default));
await Reject<InvalidDataException>(() => registry.ReviewAsync(org, grant, "team/api", "stable", "linux/amd64", default));
scenario = "denied";
await Reject<HttpRequestException>(() => registry.ReviewAsync(org, grant, "team/api", "stable", "linux/amd64", default));
var before = calls.Count;
await Reject<InvalidDataException>(() => registry.ReviewAsync(other, grant, "team/api", "stable", "linux/amd64", default));
Check(calls.Count == before);
scenario = "foreign challenge";
await Reject<InvalidDataException>(() => registry.ReviewAsync(org, publicSource, "samples/web", "stable", "linux/amd64", default));
Check(!calls.Any(x => x.StartsWith("other.example")));
Console.WriteLine("OCI metadata checks passed: encrypted org-owned private registry token, scope, anonymous registry, immutable platform child, corrupt bytes, unavailable tag, denied credentials and anonymous CDN redirect.");

static string Digest(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
static HttpResponseMessage Bytes(byte[] data, string media) {
    var result = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) };
    result.Content.Headers.ContentType = new(media); return result;
}
static void Check(bool value) { if (!value) throw new Exception("Unexpected OCI registry or credential behavior."); }
static async Task Reject<T>(Func<Task> action) where T : Exception {
    try { await action(); } catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}.");
}
sealed class RoutingHandler(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken ct) => Task.FromResult(handle(message));
}
sealed class ClientFactory(HttpClient client) : IHttpClientFactory { public HttpClient CreateClient(string name) => client; }
