using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Nuplane.Portal.Persistence;

public sealed record ReleaseDestination(Guid? RegistryId, string Host, string Repository)
{
    public string Image => $"{Host}/{Repository}";
}

public sealed partial class ContainerRegistryReleases(HttpClient http, PortalDb db, WorkspaceCredentials credentials,
    IConfiguration config, IHostEnvironment environment, CloudConnections cloud, AzureCloudAuthentication azure)
{
    private static readonly string[] ManifestTypes =
    [
        "application/vnd.oci.image.manifest.v1+json",
        "application/vnd.oci.image.index.v1+json",
        "application/vnd.docker.distribution.manifest.v2+json",
        "application/vnd.docker.distribution.manifest.list.v2+json"
    ];
    private const int ManifestLimit = 4 * 1024 * 1024;

    public async Task<ReleaseDestination?> ResolveAsync(ImageProject project, CancellationToken ct)
    {
        if (project.RegistryId is { } registry && project.Repository is { } repository)
        {
            var host = await db.Resources.AsNoTracking().Where(row => row.OrganizationId == project.OrganizationId &&
                row.Id == registry && row.Kind == ResourceKind.Registry).Select(row => row.Address).SingleOrDefaultAsync(ct);
            return host is null ? null : new(registry, host, repository);
        }

        if (!project.UsesLegacyBaseImage) return null;
        if (config["Azure:RegistryHost"] is { } azure && WorkspaceAddresses.IsRegistry(azure))
            return new(null, azure, $"{InstallationNamespace.Of(config)}/builds/{project.OrganizationId:N}/{project.Id:N}");
        return DevelopmentHost() is { } local
            ? new(null, local, $"{InstallationNamespace.Of(config)}/{project.OrganizationId:N}/{project.Id:N}") : null;
    }

    public async Task<ReleaseDestination> ResolvePromotionAsync(StablePromotion promotion, CancellationToken ct)
    {
        var separator = promotion.Destination.IndexOf('/');
        if (separator <= 0) throw new InvalidDataException("The saved registry destination is invalid.");
        var host = promotion.Destination[..separator];
        var repository = promotion.Destination[(separator + 1)..];
        if (!WorkspaceAddresses.IsRepository(repository))
            throw new InvalidDataException("The saved repository is invalid.");
        if (promotion.RegistryId is null && (host == DevelopmentHost()
                ? repository != $"{InstallationNamespace.Of(config)}/{promotion.OrganizationId:N}/{promotion.ProjectId:N}"
                : host != config["Azure:RegistryHost"] || repository != $"{InstallationNamespace.Of(config)}/builds/{promotion.OrganizationId:N}/{promotion.ProjectId:N}"))
            throw new InvalidDataException("The saved registry is outside the project destination.");
        if (promotion.RegistryId.HasValue && !await db.Resources.AsNoTracking().AnyAsync(row =>
            row.OrganizationId == promotion.OrganizationId && row.Id == promotion.RegistryId &&
            row.Kind == ResourceKind.Registry && row.Address == host, ct))
            throw new InvalidDataException("The saved registry is unavailable.");
        return new(promotion.RegistryId, host, repository);
    }

    public async Task<Connection> ConnectAsync(Guid organization, ReleaseDestination destination, bool write, CancellationToken ct)
    {
        if (!WorkspaceAddresses.IsRepository(destination.Repository)) throw new InvalidDataException("Invalid repository.");
        if (destination.Host == DevelopmentHost())
            return write && OciSources.BelongsToAnother(organization, destination.Repository)
                ? throw new InvalidDataException("The repository belongs to another workspace.")
                : new(http, new Uri($"http://{destination.Host}/v2/{destination.Repository}/manifests/"), null);
        if (!WorkspaceAddresses.IsRegistry(destination.Host)) throw new InvalidDataException("Invalid registry.");

        var host = destination.Host;
        var scope = $"repository:{destination.Repository}:" + (write ? "pull,push" : "pull");
        var resource = destination.RegistryId is { } registry
            ? await db.Resources.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == organization &&
                row.Id == registry && row.Kind == ResourceKind.Registry && row.Address == host, ct)
            : null;
        string bearer;
        if (resource?.Credential is not null)
        {
            var account = credentials.Read(resource);
            var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{account.Username}:{account.Password}"));
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://{host}/oauth2/token?service={host}&scope={Uri.EscapeDataString(scope)}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", auth);
            using var response = await http.SendAsync(request, ct);
            bearer = await ReadTokenAsync(response, "access_token", ct);
        }
        else
        {
            string refresh;
            if (resource?.CloudConnectionId is { } connectionId && await cloud.FindAsync(db, organization, connectionId, ct) is { } connection &&
                ManagedRegistry.IsRepository(config, destination.Repository))
                refresh = await ManagedRegistry.ExchangeAsync(http, host, connection.AzureScope().TenantId, azure.RegistryCredential(connection, write), ct);
            else if (destination.RegistryId is null && host == config["Azure:RegistryHost"])
            {
                var identity = AzureArtifactStore.ManagedIdentity(config, write ? "Azure:PublisherIdentityClientId" : "Azure:IdentityClientId");
                var tenant = config["Azure:TenantId"] ?? throw new InvalidOperationException("Set Azure:TenantId.");
                refresh = await ManagedRegistry.ExchangeAsync(http, host, tenant, identity, ct);
            }
            else throw new InvalidDataException("Registry credentials are unavailable.");
            using var form = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token", ["service"] = host, ["scope"] = scope, ["refresh_token"] = refresh
            });
            using var scoped = await http.PostAsync($"https://{host}/oauth2/token", form, ct);
            bearer = await ReadTokenAsync(scoped, "access_token", ct);
        }
        return new(http, new Uri($"https://{host}/v2/{destination.Repository}/manifests/"), bearer);
    }

    private string? DevelopmentHost() => environment.IsDevelopment() && config["Workspace:DevelopmentRegistry"] is { } host &&
        Uri.TryCreate($"http://{host}", UriKind.Absolute, out var uri) && uri.IsLoopback && uri.Authority == host ? host : null;

    private static async Task<string> ReadTokenAsync(HttpResponseMessage response, string property, CancellationToken ct)
    {
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        var found = json.TryGetProperty(property, out var token) || (property == "access_token" && json.TryGetProperty("token", out token));
        return found && token.GetString() is { Length: > 0 } value
            ? value : throw new InvalidDataException("The registry did not issue an access token.");
    }

    public static bool IsDigest(string? value) => value is not null && DigestPattern().IsMatch(value);
    [GeneratedRegex(@"\Asha256:[a-f0-9]{64}\z")]
    private static partial Regex DigestPattern();

    public sealed record Manifest(string Digest, string MediaType, byte[] Content);

    public sealed class Connection(HttpClient http, Uri endpoint, string? bearer)
    {
        public async Task<Manifest?> ReadAsync(string reference, CancellationToken ct)
        {
            if (!OciSources.Reference(reference)) throw new ArgumentException("Invalid manifest reference.", nameof(reference));
            using var request = Request(HttpMethod.Get, reference);
            foreach (var type in ManifestTypes) request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(type));
            request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            var typeName = response.Content.Headers.ContentType?.MediaType;
            if (typeName is null || !ManifestTypes.Contains(typeName))
                throw new InvalidDataException("The registry did not return a supported image manifest.");
            await response.Content.LoadIntoBufferAsync(ManifestLimit, ct);
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
            if (IsDigest(reference) && digest != reference)
                throw new InvalidDataException("The registry manifest bytes do not match the candidate digest.");
            return new(digest, typeName, bytes);
        }

        // A short-lived pull grant may be forwarded only to the loopback runner for this repository.
        public string? PullToken => bearer;

        public async Task<JsonDocument> ReadConfigAsync(string digest, HttpClient? publicDownloads, CancellationToken ct)
        {
            if (!IsDigest(digest)) throw new InvalidDataException("Invalid image configuration digest.");
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, "../blobs/" + digest));
            if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode is >= 300 and < 400)
            {
                // Distribution registries can return a signed CDN URL for a blob. Start an
                // anonymous request on the public-only transport; never copy registry headers.
                if (publicDownloads is null || response.Headers.Location is not { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 } location)
                    throw new InvalidDataException("Unsupported registry blob redirect.");
                using var redirected = await publicDownloads.GetAsync(location, HttpCompletionOption.ResponseHeadersRead, ct);
                return await Decode(redirected);
            }
            return await Decode(response);

            async Task<JsonDocument> Decode(HttpResponseMessage result)
            {
                result.EnsureSuccessStatusCode();
                await result.Content.LoadIntoBufferAsync(ManifestLimit, ct);
                var bytes = await result.Content.ReadAsByteArrayAsync(ct);
                if ("sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
                    throw new InvalidDataException("The image configuration does not match its digest.");
                return JsonDocument.Parse(bytes);
            }
        }

        // The preset pilot writes only to the operator's anonymous loopback registry.
        private void RequireLocal()
        {
            if (!endpoint.IsLoopback || endpoint.Scheme != "http" || bearer is not null)
                throw new InvalidDataException("A local registry is required.");
        }

        public async Task UploadLocalBlobAsync(string digest, Stream stream, long length, CancellationToken ct)
        {
            RequireLocal();
            if (!IsDigest(digest)) throw new InvalidDataException("Invalid blob digest.");
            using var head = new HttpRequestMessage(HttpMethod.Head, new Uri(endpoint, "../blobs/" + digest));
            using var existing = await http.SendAsync(head, ct);
            if (existing.StatusCode == HttpStatusCode.OK) return;
            if (existing.StatusCode != HttpStatusCode.NotFound) existing.EnsureSuccessStatusCode();

            var uploads = new Uri(endpoint, "../blobs/uploads/");
            using var start = await http.PostAsync(uploads, null, ct);
            start.EnsureSuccessStatusCode();
            if (start.Headers.Location is not { } location || !Uri.TryCreate(uploads, location, out var upload) ||
                !uploads.IsBaseOf(upload) || upload.UserInfo.Length != 0 || upload.Fragment.Length != 0)
                throw new InvalidDataException("Unexpected upload location.");
            using var body = new StreamContent(stream);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            body.Headers.ContentLength = length;
            using var response = await http.PutAsync(upload.AbsoluteUri + (upload.Query == "" ? "?" : "&") + "digest=" + digest, body, ct);
            response.EnsureSuccessStatusCode();
        }

        public async Task PublishLocalAsync(string tag, Manifest manifest, CancellationToken ct)
        {
            RequireLocal();
            if (!OciSources.Reference(tag) || IsDigest(tag)) throw new InvalidDataException("Invalid publication tag.");
            var existing = await ReadAsync(tag, ct);
            if (existing is null) await WriteAsync(tag, manifest, ct);
            else if (existing.Digest != manifest.Digest) throw new InvalidDataException("Publication already exists.");
            if (await ReadAsync(manifest.Digest, ct) is null) throw new InvalidDataException("Missing published manifest.");
        }

        public Task WriteStableAsync(Manifest manifest, CancellationToken ct) => WriteAsync("stable", manifest, ct);

        private async Task WriteAsync(string tag, Manifest manifest, CancellationToken ct)
        {
            using var request = Request(HttpMethod.Put, tag);
            request.Content = new ByteArrayContent(manifest.Content);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(manifest.MediaType);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
        }

        private HttpRequestMessage Request(HttpMethod method, string reference)
        {
            var request = new HttpRequestMessage(method, new Uri(endpoint, "./" + reference));
            if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            return request;
        }
    }
}
