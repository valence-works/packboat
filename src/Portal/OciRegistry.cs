using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>The registry works, but Packboat can't run this image, or not on that platform.</summary>
internal sealed class UnsuitableImageException(string message) : Exception(message);

internal sealed partial class OciRegistry(IHttpClientFactory clients, ContainerRegistryReleases registries)
{
    internal const string PublicClient = "oci-public-distribution";
    private static readonly string[] Platforms = ["linux/amd64", "linux/arm64"];

    public async Task<ContainerRegistryReleases.Connection> OpenAsync(Guid org, OciSource source, string repository, string reference, CancellationToken ct)
    {
        if (!source.Contains(repository) || !OciSources.Reference(reference)) throw new InvalidDataException("Invalid repository or image reference for this source.");
        if (source.RegistryId is not null || OciSources.Local(source.Registry))
            return await registries.ConnectAsync(org, new(source.RegistryId, source.Registry, repository), false, ct);

        var http = clients.CreateClient(PublicClient);
        var host = source.Registry == "docker.io" ? "registry-1.docker.io" : source.Registry;
        var endpoint = new Uri($"https://{host}/v2/{repository}/manifests/");
        using var probe = new HttpRequestMessage(HttpMethod.Head, new Uri(endpoint, "./" + reference));
        using var response = await http.SendAsync(probe, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.Unauthorized) return new(http, endpoint, null);
        var challenge = response.Headers.WwwAuthenticate.FirstOrDefault(c => c.Scheme.Equals("Bearer", StringComparison.OrdinalIgnoreCase));
        var fields = challenge?.Parameter is { } parameters
            ? Challenge().Matches(parameters).ToLookup(m => m.Groups[1].Value, m => m.Groups[2].Value, StringComparer.OrdinalIgnoreCase) : null;
        if (!Uri.TryCreate(fields?["realm"].FirstOrDefault(), UriKind.Absolute, out var realm) || realm.Scheme != "https" ||
            !realm.IsDefaultPort || realm.UserInfo.Length != 0 || realm.Query.Length != 0 || realm.Fragment.Length != 0 ||
            !(realm.Host == host || host == "registry-1.docker.io" && realm.Host == "auth.docker.io"))
            throw new InvalidDataException("Unsupported registry authentication challenge.");
        var service = fields?["service"].FirstOrDefault() ?? host;
        if (!(service == host || host == "registry-1.docker.io" && service == "registry.docker.io"))
            throw new InvalidDataException("Unexpected registry token service.");
        var query = new UriBuilder(realm) { Query = "service=" + Uri.EscapeDataString(service) + "&scope=" + Uri.EscapeDataString($"repository:{repository}:pull") };
        using var reply = await http.GetAsync(query.Uri, HttpCompletionOption.ResponseHeadersRead, ct);
        reply.EnsureSuccessStatusCode();
        await reply.Content.LoadIntoBufferAsync(64 * 1024, ct);
        var json = await reply.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        if (!(json.TryGetProperty("token", out var token) || json.TryGetProperty("access_token", out token)) ||
            token.GetString() is not { Length: > 0 and <= 32768 } value || value.Any(char.IsControl))
            throw new InvalidDataException("The registry did not issue a pull token.");
        return new(http, endpoint, value);
    }

    /// <summary>Reads an image with the first source that has access. A registry can be in the workspace twice, each time with a token for another part of it.</summary>
    /// <param name="sources">At least one.</param>
    public static async Task<T> FromFirstAsync<T>(OciSource[] sources, Func<OciSource, Task<T>> read)
    {
        foreach (var source in sources[..^1])
            try { return await read(source); }
            catch (HttpRequestException error) when (error.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) { }
        return await read(sources[^1]);
    }

    // Reads whichever supported Linux build the image offers, trying the preferred platform first.
    public async Task<OciArtifact?> ReviewAnyAsync(Guid org, OciSource source, string repository, string reference, string? preferred,
        CancellationToken ct, Action<JsonElement>? inspect = null)
    {
        foreach (var platform in Platforms.OrderByDescending(p => p == preferred))
        {
            var (artifact, mismatch) = await TryReviewAsync(org, source, repository, reference, platform, ct, inspect);
            if (mismatch is null) return artifact;
        }
        throw new UnsuitableImageException("This image has no Linux build for AMD64 or ARM64.");
    }

    public async Task<OciArtifact?> ReviewAsync(Guid org, OciSource source, string repository, string reference, string platform, CancellationToken ct,
        Action<JsonElement>? inspect = null)
    {
        var (artifact, mismatch) = await TryReviewAsync(org, source, repository, reference, platform, ct, inspect);
        return mismatch is null ? artifact : throw new UnsuitableImageException(mismatch);
    }

    private async Task<(OciArtifact? Artifact, string? Mismatch)> TryReviewAsync(Guid org, OciSource source, string repository, string reference,
        string platform, CancellationToken ct, Action<JsonElement>? inspect)
    {
        var connection = await OpenAsync(org, source, repository, reference, ct);
        try { return await ReadAsync(connection, source, repository, reference, platform, ct, inspect); }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException("The registry returned unsupported image metadata.", error);
        }
    }

    private async Task<(OciArtifact? Artifact, string? Mismatch)> ReadAsync(ContainerRegistryReleases.Connection connection, OciSource source, string repository, string reference,
        string platform, CancellationToken ct, Action<JsonElement>? inspect)
    {
        var manifest = await connection.ReadAsync(reference, ct);
        if (manifest is null) return default;
        var sourceDigest = manifest.Digest;
        using var root = JsonDocument.Parse(manifest.Content);
        if (IsIndex(manifest.MediaType))
        {
            var matching = root.RootElement.GetProperty("manifests").EnumerateArray().FirstOrDefault(item =>
                item.TryGetProperty("platform", out var advertised) && Matches(advertised, platform) &&
                item.TryGetProperty("mediaType", out var media) && IsImage(media.GetString()));
            if (matching.ValueKind == JsonValueKind.Undefined) return (null, "The image index has no compatible platform manifest.");
            var digest = matching.GetProperty("digest").GetString();
            if (!ContainerRegistryReleases.IsDigest(digest)) throw new InvalidDataException("Invalid platform manifest digest.");
            manifest = await connection.ReadAsync(digest!, ct);
            if (manifest is null) return default;
        }
        if (!IsImage(manifest.MediaType)) throw new UnsuitableImageException("Expected a runnable image manifest.");
        using var image = JsonDocument.Parse(manifest.Content);
        var descriptor = image.RootElement.GetProperty("config");
        if (image.RootElement.GetProperty("schemaVersion").GetInt32() != 2 || image.RootElement.TryGetProperty("artifactType", out _) ||
            descriptor.GetProperty("mediaType").GetString() is not ("application/vnd.oci.image.config.v1+json" or "application/vnd.docker.container.image.v1+json"))
            throw new UnsuitableImageException("The selected artifact is not a runnable image.");
        using var config = await connection.ReadConfigAsync(descriptor.GetProperty("digest").GetString()!, clients.CreateClient(PublicClient), ct);
        if (!Matches(config.RootElement, platform)) return (null, "The image configuration is incompatible with the local Docker platform.");
        if (config.RootElement.TryGetProperty("config", out var details) && details.ValueKind == JsonValueKind.Object)
            inspect?.Invoke(details);
        return (new(source.Id, source.Registry, repository, reference, sourceDigest, manifest.Digest, platform, "Unknown"), null);
    }

    private static bool IsIndex(string type) => type is "application/vnd.oci.image.index.v1+json" or "application/vnd.docker.distribution.manifest.list.v2+json";
    private static bool IsImage(string? type) => type is "application/vnd.oci.image.manifest.v1+json" or "application/vnd.docker.distribution.manifest.v2+json";
    private static bool Matches(JsonElement descriptor, string platform)
    {
        if (!descriptor.TryGetProperty("os", out var os) || !descriptor.TryGetProperty("architecture", out var arch) ||
            $"{os.GetString()}/{arch.GetString()}" != platform) return false;
        var variant = descriptor.TryGetProperty("variant", out var field) ? field.GetString() : null;
        return string.IsNullOrEmpty(variant) || (platform, variant) is ("linux/arm64", "v8") or ("linux/amd64", "v1");
    }

    [GeneratedRegex("(?:^|,)\\s*([a-zA-Z]+)\\s*=\\s*\"([^\"]*)\"")]
    private static partial Regex Challenge();
}
