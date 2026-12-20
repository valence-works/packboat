namespace Nuplane.Portal.Runner;

// Packboat owns planning, verification and publication. Providers only assemble the reviewed image.
public interface IImageBuildProvider
{
    Task<BuiltImage> BuildAsync(ImageBuildRequest request, IProgress<string> progress, CancellationToken ct);
    Task<BuiltImage[]> BuildLockedAsync(LockedImageRequest request, IProgress<string> progress, CancellationToken ct);
}

public sealed record ImageBuildRequest(string Directory, string BaseImage, string Platform,
    string ShellSettingsSha256, IReadOnlyList<BakedPackage> Packages);
public sealed record BakedPackage(string Id, string Version, string Sha512);
public sealed record BuiltImage(string ArchivePath, string ManifestDigest, string ConfigDigest, string ArchiveSha256);

public sealed record LockedImageRequest(string Directory, string Output, string RecipeHash, string LockHash, ReviewedTarget[] Targets);
public sealed record ReviewedTarget(string Id, string BaseImage, string Platform, BakedPackage[] Packages);
