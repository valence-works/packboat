using System.Security.Cryptography;
using Nuplane.Portal.Persistence;
using ValenceWorks.Rivetline;

namespace Nuplane.Portal.Runner;

internal sealed class RivetlineBuildProvider : IImageBuildProvider
{
    // Stock profile layout from examples/StudioHello at Rivetline v1.0.0.
    // The source identifies the assembly template. The lock binds the per-job settings and archives.
    private const string TemplateRevision = "0c251edf3e4ff1825e05666535254152a0d40ca0";
    private const string Dockerfile = """
        FROM rivetline-base
        COPY --from=rivetline-packages /*.nupkg /app/profile/packages/
        COPY --from=rivetline-packages /nuplane.lock.json /profile-desired.json /app/profile/
        COPY shells.json /app/profile/shells.json

        """;

    public async Task<BuiltImage> BuildAsync(ImageBuildRequest request, IProgress<string> progress, CancellationToken ct)
    {
        var root = request.Directory;
        var context = Directory.CreateDirectory(Path.Combine(root, "profile")).FullName;
        var settings = await File.ReadAllBytesAsync(Path.Combine(root, "shells.json"), ct);
        if (Convert.ToHexString(SHA256.HashData(settings)) != request.ShellSettingsSha256)
            throw new InvalidDataException("The shell settings differ from the approved plan.");
        await File.WriteAllBytesAsync(Path.Combine(context, "shells.json"), settings, ct);
        await File.WriteAllTextAsync(Path.Combine(context, "Dockerfile"), Dockerfile, ct);

        // Only the baked subset goes into the image. Host-supplied dependencies stay in the NuGet snapshot.
        var inventory = new
        {
            schemaVersion = "2.0",
            packages = request.Packages.Select(p => new { p.Id, p.Version, hash = "sha512:" + p.Sha512 })
        };
        await File.WriteAllTextAsync(Path.Combine(root, "inventory.json"), PortalJson.Encode(inventory), ct);
        var recipe = new
        {
            schemaVersion = 1,
            source = new { repository = "https://github.com/valence-works/rivetline", revision = TemplateRevision },
            targets = new[] { new
            {
                name = "application", request.Platform, request.BaseImage, context = "profile",
                packageInventory = "inventory.json", packageFeed = "feed",
                allowPrerelease = request.Packages.Any(p => p.Version.Contains('-'))
            } }
        };
        var path = Path.Combine(root, "distribution.recipe.json");
        await File.WriteAllTextAsync(path, PortalJson.Encode(recipe), ct);
        var output = Path.Combine(root, "distribution");
        var build = await new DistributionBuilder().BuildAsync(
            new DistributionBuildRequest(path, output, Progress: new BuildProgress(progress)), ct);
        if (build.Receipt.Targets is not [{ Name: "application", Archive: "application.oci.tar" } target] ||
            target.BaseImage != request.BaseImage || target.Platform != request.Platform ||
            !target.Packages.Select(p => new BakedPackage(p.Id, p.Version, p.Sha512))
                .SequenceEqual(request.Packages.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("The Rivetline receipt differs from the approved profile.");
        progress.Report($"Rivetline {build.Receipt.BuilderVersion} assembled {target.ImageManifestDigest} with lock {build.Receipt.LockSha256}.");
        return new(Path.Combine(output, target.Archive), target.ImageManifestDigest, target.ConfigDigest, target.ArchiveSha256);
    }

    public async Task<BuiltImage[]> BuildLockedAsync(LockedImageRequest request, IProgress<string> progress, CancellationToken ct)
    {
        var build = await new DistributionBuilder().BuildAsync(new DistributionBuildRequest(
            Path.Combine(request.Directory, "recipe.json"), request.Output,
            Path.Combine(request.Directory, "distribution.lock.json"), RequireLock: true, Progress: new BuildProgress(progress)), ct);
        var receipt = build.Receipt;
        if (receipt.RecipeSha256 != request.RecipeHash || receipt.LockSha256 != request.LockHash ||
            receipt.Targets.Count != request.Targets.Length)
            throw new InvalidDataException("The built distribution differs from the review.");

        var images = new List<BuiltImage>();
        foreach (var expected in request.Targets)
        {
            var target = receipt.Targets.Single(t => t.Name == expected.Id);
            if (target.BaseImage != expected.BaseImage || target.Platform != expected.Platform ||
                target.Archive != expected.Id + ".oci.tar" || Path.GetFileName(target.Archive) != target.Archive ||
                !target.Packages.Select(p => new BakedPackage(p.Id, p.Version, p.Sha512))
                    .SequenceEqual(expected.Packages.OrderBy(p => p.Id, StringComparer.OrdinalIgnoreCase)))
                throw new InvalidDataException("The built target differs from the review.");
            images.Add(new(Path.Combine(request.Output, target.Archive), target.ImageManifestDigest,
                target.ConfigDigest, target.ArchiveSha256));
        }
        progress.Report($"Rivetline {receipt.BuilderVersion} built {images.Count} images from {receipt.LockSha256}.");
        return images.ToArray();
    }

    private sealed class BuildProgress(IProgress<string> log) : IProgress<DistributionBuildProgress>
    {
        public void Report(DistributionBuildProgress value)
        {
            if (value.Target is not null) log.Report($"Rivetline · {value.Phase}");
        }
    }
}
