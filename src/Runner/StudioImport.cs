using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

// Operator-owned, placement-local configuration. No client-supplied URL, filename or Docker arguments.
internal sealed record StudioImport(string Origin, Guid Recipe, string PlanDigest)
{
    private sealed record Edition(Guid Id);
    private sealed record Target(string ImageManifestDigest, string ArchiveSha256);
    private sealed record Receipt(Target[] Targets);
    private sealed record Build(Guid Id, Edition Edition, DateTimeOffset CreatedAt, string Status, bool Archived,
        Receipt? Receipt, string? RequirementsDigest);

    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 4 * 1024 * 1024
    };

    internal static StudioImport? Read(string folder)
    {
        var path = Path.Combine(folder, "studio.json");
        if (!File.Exists(path)) return null;
        var source = JsonSerializer.Deserialize<StudioImport>(File.ReadAllBytes(path), JsonSerializerOptions.Web)!;
        if (!Uri.TryCreate(source.Origin, UriKind.Absolute, out var url) || url.Scheme != "http" ||
            url.Host != "127.0.0.1" || source.Origin != url.GetLeftPart(UriPartial.Authority))
            throw new InvalidDataException();
        return source;
    }

    private bool Approved(Build build, string digest) => build is { Archived:false, Status:"Verified" } &&
        build.Edition.Id == Recipe && build.RequirementsDigest == PlanDigest &&
        build.Receipt?.Targets is [var target] && target.ImageManifestDigest == digest &&
        ContainerRegistryReleases.IsDigest(target.ArchiveSha256);

    internal static string Grant(string folder, Guid database) => Path.Combine(folder, $"grant-{database:N}.json");

    internal async Task<ImportOptions> OptionsAsync(string folder, string digest, CancellationToken ct)
    {
        var databases = Directory.GetFiles(folder, "grant-*.json").Select(path =>
        {
            var id = Guid.ParseExact(Path.GetFileNameWithoutExtension(path)[6..], "N");
            using var grant = JsonDocument.Parse(File.ReadAllBytes(path));
            var store = grant.RootElement.GetProperty("stores").EnumerateArray().Single();
            if (store.GetProperty("identity").GetProperty("id").GetGuid() != id) throw new InvalidDataException();
            return new DatabaseOption(id, store.GetProperty("database").GetString()!);
        }).OrderBy(d => d.Name).ToArray();
        var recipeUrl = $"{Origin}/#/recipes/{Recipe:D}";
        try
        {
            var builds = await Client.GetFromJsonAsync<Build[]>(Origin + "/api/builds", ct);
            return new(recipeUrl, builds!.Where(b => Approved(b, digest)).OrderByDescending(b => b.CreatedAt)
                .Take(20).Select(b => new StudioBuild(b.Id, b.CreatedAt)).ToArray(), databases, false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return new(recipeUrl, [], databases, true);
        }
    }

    internal async Task<(byte[] Manifest, string Archive)> ResolveAsync(Guid id, string digest, CancellationToken ct)
    {
        var url = $"{Origin}/api/builds/{id:D}";
        var build = await Client.GetFromJsonAsync<Build>(url, ct);
        if (build?.Id != id || !Approved(build, digest)) throw new InvalidDataException();
        var manifest = await Client.GetByteArrayAsync(url + "/downloads/requirements", ct);
        if (manifest.Length is 0 or > 16384) throw new InvalidDataException();
        return (manifest, build.Receipt!.Targets[0].ArchiveSha256);
    }

    internal async Task LoadAsync(Guid id, string archive, string digest, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        using var response = await Client.GetAsync($"{Origin}/api/builds/{id:D}/downloads/oci",
            HttpCompletionOption.ResponseHeadersRead, limit.Token);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is not (> 0 and <= 1073741824)) throw new InvalidDataException();
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite,
            Share = FileShare.None, Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var file = new FileStream(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName()), options);
        await response.Content.CopyToAsync(file, limit.Token);
        file.Position = 0;
        if ("sha256:" + Convert.ToHexStringLower(await SHA256.HashDataAsync(file, limit.Token)) != archive)
            throw new InvalidDataException();
        // The approved image may already be cached. Verify the archive itself names that image.
        file.Position = 0;
        using (var tar = new TarReader(file, leaveOpen: true))
        {
            var found = false;
            while (await tar.GetNextEntryAsync(cancellationToken: limit.Token) is { } entry)
            {
                if (entry.Name != "index.json") continue;
                if (found || entry.Length > 65536 || entry.DataStream is null) throw new InvalidDataException();
                using var index = await JsonDocument.ParseAsync(entry.DataStream, cancellationToken: limit.Token);
                if (!index.RootElement.TryGetProperty("manifests", out var manifests) ||
                    manifests.ValueKind != JsonValueKind.Array || manifests.GetArrayLength() != 1 ||
                    !manifests[0].TryGetProperty("digest", out var descriptor) || descriptor.GetString() != digest)
                    throw new InvalidDataException();
                found = true;
            }
            if (!found) throw new InvalidDataException();
        }
        file.Position = 0;
        if (!(await LocalBerths.DockerAsync(["image", "load", "--quiet"], limit.Token, file)).Success)
            throw new InvalidDataException();
    }
}
