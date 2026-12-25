using ValenceWorks.Rivetline;

namespace Nuplane.Portal.Runner;

internal sealed class RivetlineBuildProvider : IImageBuildProvider
{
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
