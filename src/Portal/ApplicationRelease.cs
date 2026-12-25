using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using Nuplane.Portal.Persistence;
using static Nuplane.Portal.Persistence.ContainerRegistryReleases;

namespace Nuplane.Portal;

// An application is a set of named images. They can all target the same platform.
internal sealed record ApplicationRelease(Guid BuildId, string Preset, string Revision, string[] Capabilities,
    string Repository, ApplicationRelease.Image[] Images, Dictionary<string, string> Evidence)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Application { get; init; }

    internal sealed record Image(string Id, string Platform, string Reference, string ArchiveSha256);
    private sealed record Accepted(Guid Org, Guid Project, PresetSelection Selection);
    private sealed record Package(string Id, string Version, string Sha512);
    private const string ManifestType = "application/vnd.oci.image.manifest.v1+json";
    internal const string ConfigType = "application/vnd.packboat.application.release.v1+json";
    private static string Digest(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static byte[] Json(object value) => JsonSerializer.SerializeToUtf8Bytes(value, PortalJson.Options);
    internal static string ConfigDigest(ApplicationRelease release) => Digest(Json(release));
    private static string Field(JsonElement element, string key) =>
        element.GetProperty(key).GetString() ?? throw new InvalidDataException();

    internal sealed record Prepared(ApplicationRelease Release, Manifest Manifest, Dictionary<string, byte[]> Blobs)
    {
        public string Reference => Release.Repository + "@" + Manifest.Digest;
    }

    internal sealed record Imported(Guid BuildId, Guid Org, Guid Project, string Title, string Requirements, string Receipt);

    // Studio imports have a verified receipt, lock and requirements without a separate Keelchart plan.
    internal static Prepared PrepareImport(string directory, Guid org, Guid project, Guid id, string repository)
    {
        var source = PortalJson.Decode<Imported>(File.ReadAllText(Path.Combine(directory, "import.json")));
        var output = Path.Combine(directory, "output");
        var files = new Dictionary<string, byte[]>
        {
            ["distribution.lock.json"] = File.ReadAllBytes(Path.Combine(directory, "distribution.lock.json")),
            ["build-receipt.json"] = File.ReadAllBytes(Path.Combine(output, "build-receipt.json")),
            ["application-requirements.json"] = File.ReadAllBytes(Path.Combine(output, "application-requirements.json"))
        };
        var receipt = JsonSerializer.Deserialize<JsonElement>(files["build-receipt.json"]);
        var requirements = JsonSerializer.Deserialize<JsonElement>(files["application-requirements.json"]);
        var locked = JsonSerializer.Deserialize<JsonElement>(files["distribution.lock.json"]);
        var image = receipt.GetProperty("targets").EnumerateArray().Single();
        var target = requirements.GetProperty("targets").EnumerateArray().Single();
        var pin = locked.GetProperty("targets").EnumerateArray().Single();
        var name = Field(image, "name");
        var digest = Field(image, "imageManifestDigest");
        if (source.Org != org || source.Project != project || source.BuildId != id ||
            source.Requirements != Digest(files["application-requirements.json"]) || source.Receipt != Digest(files["build-receipt.json"]) ||
            Field(receipt, "lockSha256") != Digest(files["distribution.lock.json"]) || Field(receipt, "recipeSha256") != Field(locked, "recipeSha256") ||
            !WorkspaceAddresses.IsRepository(name) || name.Contains('/') || Field(image, "archive") != name + ".oci.tar" ||
            Field(target, "id") != name || Field(pin, "name") != name || Field(pin, "platform") != Field(image, "platform") ||
            !IsDigest(digest) || digest != Field(target, "imageDigest") || Field(image, "platform") != Field(target, "platform"))
            throw new InvalidDataException();
        return Pack(id, Field(requirements, "application"), Field(requirements.GetProperty("mapping"), "revision"), [],
            repository, [new(name, Field(image, "platform"), repository + "@" + digest, Field(image, "archiveSha256"))], files);
    }

    internal static Prepared Prepare(string directory, Guid org, Guid project, Guid id, string repository)
    {
        var job = PortalJson.Decode<RunnerReply>(File.ReadAllText(Path.Combine(directory, "result.json")));
        var accepted = PortalJson.Decode<Accepted>(File.ReadAllText(Path.Combine(directory, "accepted.json")));
        var selection = accepted.Selection;
        if (accepted.Org != org || accepted.Project != project || selection.ReviewId != id ||
            job.ExecutionId != id.ToString("N") || job.State != "Succeeded" || job.Result?.Plan is not { } verified)
            throw new InvalidDataException();

        var output = Path.Combine(directory, "output");
        var files = new Dictionary<string, byte[]>
        {
            ["plan.json"] = File.ReadAllBytes(Path.Combine(directory, "plan.json")),
            ["distribution.lock.json"] = File.ReadAllBytes(Path.Combine(directory, "distribution.lock.json")),
            ["build-receipt.json"] = File.ReadAllBytes(Path.Combine(output, "build-receipt.json"))
        };
        const string requirements = "application-requirements.json";
        string? application = null;
        if (ReadRequirements(output, verified) is { } bytes)
        {
            files[requirements] = bytes;
            application = Field(JsonSerializer.Deserialize<JsonElement>(bytes), "application");
        }

        var plan = JsonSerializer.Deserialize<JsonElement>(files["plan.json"]);
        var intent = plan.GetProperty("intent");
        var preset = intent.GetProperty("preset");
        var locked = JsonSerializer.Deserialize<JsonElement>(files["distribution.lock.json"]);
        var receipt = JsonSerializer.Deserialize<JsonElement>(files["build-receipt.json"]);
        if (Field(preset, "id") != selection.Preset ||
            !intent.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()).SequenceEqual(selection.Capabilities) ||
            Field(receipt, "lockSha256") != Digest(files["distribution.lock.json"]) ||
            Field(receipt, "recipeSha256") != Field(locked, "recipeSha256")) throw new InvalidDataException();

        var targets = plan.GetProperty("targets").EnumerateArray().ToDictionary(t => Field(t, "id"));
        var resolved = locked.GetProperty("targets").EnumerateArray().ToDictionary(t => Field(t, "name"));
        var built = receipt.GetProperty("targets").EnumerateArray().ToDictionary(t => Field(t, "name"));
        var images = verified.EnumerateArray().ToDictionary(t => Field(t, "id"));
        if (targets.Count == 0 || targets.Count != resolved.Count || targets.Count != built.Count || targets.Count != images.Count)
            throw new InvalidDataException();
        static IEnumerable<Package> Packages(JsonElement target) =>
            target.GetProperty("packages").Deserialize<Package[]>(PortalJson.Options)!.OrderBy(p => p.Id, StringComparer.Ordinal);
        var pins = new List<Image>();
        foreach (var (name, target) in targets)
        {
            var image = built[name];
            var digest = Field(image, "imageManifestDigest");
            var archive = Field(image, "archiveSha256");
            if (!WorkspaceAddresses.IsRepository(name) || name.Contains('/') || Field(image, "archive") != name + ".oci.tar" ||
                !IsDigest(digest) || digest != Field(images[name], "manifestDigest") || archive != Field(images[name], "archiveSha256") ||
                new[] { resolved[name], target }.Any(t => Field(t, "platform") != Field(image, "platform") ||
                    Field(t, "baseImage") != Field(image, "baseImage") || !Packages(t).SequenceEqual(Packages(image))))
                throw new InvalidDataException();
            pins.Add(new(name, Field(image, "platform"), repository + "@" + digest, archive));
        }

        return Pack(id, selection.Preset, Field(preset, "revision"), selection.Capabilities, repository, pins.ToArray(), files, application);
    }

    internal static byte[]? ReadRequirements(string output, JsonElement verified)
    {
        var path = Path.Combine(output, "application-requirements.json");
        var expected = verified.EnumerateArray().Select(i =>
            i.TryGetProperty("requirementsSha256", out var pin) ? pin.GetString() : null).Distinct().Single();
        if (expected is null && !File.Exists(path)) return null;
        if (expected is null || !File.Exists(path)) throw new InvalidDataException();
        var bytes = File.ReadAllBytes(path);
        if (Digest(bytes) != expected) throw new InvalidDataException();
        return bytes;
    }

    private static Prepared Pack(Guid id, string preset, string revision, string[] capabilities, string repository,
        Image[] images, Dictionary<string, byte[]> files, string? application = null)
    {
        var evidence = files.ToDictionary(f => f.Key, f => Digest(f.Value));
        var release = new ApplicationRelease(id, preset, revision, capabilities, repository, images, evidence) { Application = application };
        var config = Json(release);
        var blobs = files.ToDictionary(f => evidence[f.Key], f => f.Value);
        blobs.Add(Digest(config), config);
        var manifest = Json(new
        {
            schemaVersion = 2, mediaType = ManifestType,
            config = new { mediaType = ConfigType, digest = Digest(config), size = config.Length },
            layers = files.Select(f => new
            {
                mediaType = "application/json", digest = evidence[f.Key], size = f.Value.Length,
                annotations = new Dictionary<string, string> { ["org.opencontainers.image.title"] = f.Key }
            })
        });
        return new(release, new(Digest(manifest), ManifestType, manifest), blobs);
    }

    internal static async Task PushAsync(Prepared prepared, string directory, Connection registry, CancellationToken ct)
    {
        foreach (var image in prepared.Release.Images)
        {
            await using var file = File.OpenRead(Path.Combine(directory, "output", image.Id + ".oci.tar"));
            if ("sha256:" + Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct)) != image.ArchiveSha256)
                throw new InvalidDataException();
            file.Position = 0;
            var expected = image.Reference.Split('@')[1];
            using var reader = new TarReader(file, leaveOpen: true);
            byte[]? manifest = null;
            const string prefix = "blobs/sha256/";
            while (await reader.GetNextEntryAsync(cancellationToken: ct) is { } entry)
            {
                if (!entry.Name.StartsWith(prefix, StringComparison.Ordinal) || entry.DataStream is not { } stream) continue;
                var digest = "sha256:" + entry.Name[prefix.Length..];
                if (digest != expected) await registry.UploadLocalBlobAsync(digest, stream, entry.Length, ct);
                else
                {
                    if (entry.Length > 4 * 1024 * 1024) throw new InvalidDataException();
                    manifest = new byte[entry.Length];
                    await stream.ReadExactlyAsync(manifest, ct);
                }
            }
            if (manifest is null || Digest(manifest) != expected) throw new InvalidDataException();
            // Retention tags keep child manifests reachable even with registry garbage collection.
            await registry.PublishLocalAsync("image-" + expected[7..], new(expected, ManifestType, manifest), ct);
        }

        foreach (var (digest, bytes) in prepared.Blobs)
            await registry.UploadLocalBlobAsync(digest, new MemoryStream(bytes), bytes.Length, ct);
        await registry.PublishLocalAsync($"release-{prepared.Release.BuildId:N}", prepared.Manifest, ct);
    }
}
