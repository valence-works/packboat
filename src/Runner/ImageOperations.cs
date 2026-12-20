using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NuGet.Packaging;
using Nuplane.ImageBuilder;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

public sealed partial class ImageOperations(ArtifactPaths paths, string? registry, IImageBuildProvider provider)
{
    private static readonly string[] RecipeFiles = ["recipe.json", "recipe.lock.json", "shells.json", "NuGet.Config"];
    private readonly ImageProfileBuilder profiles = new();

    public Task<OperationResult> ExecuteAsync(OperationInput input, string directory,
        Func<ExecutionStage, CancellationToken, Task> reportStage, CancellationToken ct) =>
        input.Kind switch
        {
            OperationKind.Plan => PlanAsync(input, directory, reportStage, ct),
            OperationKind.Build => BuildAsync(input, directory, reportStage, ct),
            OperationKind.Publish => PublishAsync(input, directory, reportStage, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(input))
        };

    private async Task<OperationResult> PlanAsync(OperationInput input, string directory,
        Func<ExecutionStage, CancellationToken, Task> reportStage, CancellationToken ct)
    {
        await reportStage(ExecutionStage.ResolvingPackages, ct);
        var roots = input.DirectPackages();
        var feed = Directory.CreateDirectory(Path.Combine(directory, "feed"));
        foreach (var root in roots)
        {
            var archive = Path.Combine(feed.FullName, ArchiveName(root.NuGetId, root.Version));
            File.Copy(paths.Upload(input.OrganizationId, input.ProjectId, root.PackageId), archive);
            await using var stream = File.OpenRead(archive);
            if (Convert.ToBase64String(await SHA512.HashDataAsync(stream, ct)) != root.Sha512)
                throw new InvalidDataException($"The archive for {root.NuGetId} differs from the approved package.");
        }
        var cache = Path.Combine(directory, "dependency-cache");
        try
        {
            await using var source = new PlanPackageSource(cache, input.FeedAccess, ct);
            var endpoint = await source.StartAsync();
            var configuration = PlanConfiguration(roots, endpoint);
            var baseline = input.Automatic is null ? null : await StageBaselineAsync(input, feed.FullName, ct);
            var configPath = Path.Combine(directory, "NuGet.Config");
            await File.WriteAllTextAsync(configPath, (baseline is null ? configuration : BakedConfiguration()).ToString(), ct);
            await File.WriteAllTextAsync(Path.Combine(directory, "shells.json"), input.ShellSettings, ct);
            var recipe = new ImageRecipe(1, input.BaseImage, "shells.json", roots.ToDictionary(p => p.NuGetId, p => p.Version),
                "NuGet.Config", PullBaseImage: true, Platform: input.Platform);
            var recipePath = Path.Combine(directory, "recipe.json");
            var lockPath = Path.Combine(directory, "recipe.lock.json");
            await File.WriteAllTextAsync(recipePath, PortalJson.Encode(recipe), ct);
            ProfileLock plan;
            var usedFeed = false;
            try { plan = await profiles.PlanAsync(recipePath, lockPath, ct); }
            catch (InvalidOperationException error) when (baseline is not null && DependencyFailure(error))
            {
                usedFeed = true;
                foreach (var package in baseline.Where(package => !roots.Any(root => root.NuGetId == package.Id)))
                    File.Delete(Path.Combine(feed.FullName, ArchiveName(package.Id, package.Version)));
                await File.WriteAllTextAsync(configPath, configuration.ToString(), ct);
                try { plan = await profiles.PlanAsync(recipePath, lockPath, ct); }
                catch (InvalidOperationException retry) when (DependencyFailure(retry))
                {
                    return new OperationResult(ProjectRevision: input.ProjectRevision,
                        AutomaticReviewReason: "The updated package could not be resolved against the pinned dependency graph. Review an explicit build.");
                }
            }

            var locked = await SnapshotPackagesAsync(input, plan, feed.FullName, source, baseline, ct);
            var changes = baseline is null ? [] : CompareDependencies(input.NuGetId, baseline, locked);
            await File.WriteAllTextAsync(configPath, BakedConfiguration().ToString(), ct);
            var manifest = Path.Combine(directory, "package-sources.json");
            await File.WriteAllTextAsync(manifest, PortalJson.Encode(locked), ct);
            using var zip = ZipFile.Open(Path.Combine(directory, "inputs.zip"), ZipArchiveMode.Create);
            foreach (var name in RecipeFiles)
                zip.CreateEntryFromFile(Path.Combine(directory, name), name);
            foreach (var package in locked)
                zip.CreateEntryFromFile(Path.Combine(feed.FullName, ArchiveName(package.Id, package.Version)),
                    "feed/" + ArchiveName(package.Id, package.Version));
            zip.CreateEntryFromFile(manifest, "package-sources.json");
            if (input.SourceFeed is not null)
            {
                await using var root = zip.CreateEntry("package-source.json").Open();
                await JsonSerializer.SerializeAsync(root, new { input.SourceFeed, input.NuGetId, input.Version, input.Sha512 }, PortalJson.Options, ct);
            }
            return new OperationResult(Plan: JsonSerializer.SerializeToElement(plan, PortalJson.Options),
                Destination: input.Destination is { } target ? $"{target.Host}/{target.Repository}" : null, ProjectRevision: input.ProjectRevision,
                AutomaticReviewReason: changes.Length != 0
                    ? "This version changes the pinned dependency graph. Review an explicit build."
                    : usedFeed ? "The update could not be verified using only the pinned archives. Review an explicit build." : null,
                DependencyChanges: changes.Length == 0 ? null : changes,
                DeclaredRoutes: roots.SelectMany(root => (PackageRoutes.Read(Path.Combine(feed.FullName,
                    ArchiveName(root.NuGetId, root.Version))) ?? []).Select(route => route with { PackageId = root.NuGetId })).Distinct().ToArray());
        }
        finally
        {
            if (Directory.Exists(cache)) Directory.Delete(cache, recursive: true);
        }
    }

    private static XElement PlanConfiguration(ProfilePackage[] roots, Uri source) => new("configuration",
        new XElement("packageSources", new XElement("clear"),
            new XElement("add", new XAttribute("key", "uploaded"), new XAttribute("value", "feed")),
            new XElement("add", new XAttribute("key", "resolved"), new XAttribute("value", source),
                new XAttribute("allowInsecureConnections", "true"))),
        new XElement("packageSourceMapping",
            new XElement("packageSource", new XAttribute("key", "uploaded"), roots.Select(root => new XElement("package", new XAttribute("pattern", root.NuGetId)))),
            new XElement("packageSource", new XAttribute("key", "resolved"), new XElement("package", new XAttribute("pattern", "*")))),
        new XElement("auditSources", new XElement("clear"),
            new XElement("add", new XAttribute("key", "nuget.org"), new XAttribute("value", PlanPackageSource.PublicSource))));

    private static XElement BakedConfiguration() => new("configuration",
        new XElement("packageSources", new XElement("clear"),
            new XElement("add", new XAttribute("key", "approved"), new XAttribute("value", "feed"))));

    private static bool DependencyFailure(InvalidOperationException error) =>
        error.Message.Contains("error NU11", StringComparison.Ordinal) || error.Message.Contains("error NU16", StringComparison.Ordinal);

    private async Task<PackageEvidence[]> StageBaselineAsync(OperationInput input, string feed, CancellationToken ct)
    {
        var archive = Path.Combine(paths.Job(input.OrganizationId, input.ProjectId, input.Automatic!.BaselinePlanId), "inputs.zip");
        using var baseline = ZipFile.OpenRead(archive);
        var entry = baseline.GetEntry("package-sources.json")
            ?? throw new InvalidDataException("This baseline has no pinned package archives. Verify a new explicit build.");
        await using var manifest = entry.Open();
        var packages = await JsonSerializer.DeserializeAsync<PackageEvidence[]>(manifest, PortalJson.Options, ct)
            ?? throw new InvalidDataException("The baseline package manifest is unavailable.");
        foreach (var package in packages.Where(package => !input.DirectPackages().Any(root => root.NuGetId == package.Id)))
        {
            if (!PackageIdentity.IsId(package.Id) || !PackageIdentity.IsVersion(package.Version))
                throw new InvalidDataException("The baseline contains an invalid package identity.");
            var name = ArchiveName(package.Id, package.Version);
            var old = baseline.GetEntry("feed/" + name) ?? throw new InvalidDataException($"The baseline archive for {package.Id} is missing.");
            var path = Path.Combine(feed, name);
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (var source = old.Open())
                await source.CopyToAsync(output, ct);
            await using var raw = File.OpenRead(path);
            if (Convert.ToBase64String(await SHA512.HashDataAsync(raw, ct)) != package.Sha512)
                throw new InvalidDataException($"The baseline archive for {package.Id} has changed.");
        }
        return packages;
    }

    private static DependencyChange[] CompareDependencies(string root, IEnumerable<PackageEvidence> baseline,
        IEnumerable<PackageEvidence> candidate)
    {
        var previous = baseline.Where(package => package.Id != root).ToLookup(package => package.Id);
        var proposed = candidate.Where(package => package.Id != root).ToLookup(package => package.Id);
        return previous.Select(group => group.Key).Union(proposed.Select(group => group.Key)).Order(StringComparer.Ordinal)
            .Where(id => !previous[id].Select(Identity).Order().SequenceEqual(proposed[id].Select(Identity).Order()))
            .Select(id => (Id: id, Previous: Versions(previous[id]), Proposed: Versions(proposed[id])))
            .Select(item => new DependencyChange(item.Id, item.Previous, item.Proposed, item.Previous == item.Proposed)).ToArray();

        static (string Version, string Hash) Identity(PackageEvidence package) => (package.Version, package.Sha512);
        static string? Versions(IEnumerable<PackageEvidence> packages) =>
            string.Join(", ", packages.Select(package => package.Version).Order(StringComparer.Ordinal)) is { Length: > 0 } value ? value : null;
    }

    private static async Task<IReadOnlyList<PackageEvidence>> SnapshotPackagesAsync(OperationInput input, ProfileLock plan,
        string feed, PlanPackageSource relay, PackageEvidence[]? baseline, CancellationToken ct)
    {
        var pinned = new Dictionary<(string Id, string Version), PackageEvidence>();
        var roots = input.DirectPackages().ToDictionary(root => (root.NuGetId, root.Version));
        var names = roots.Keys.ToDictionary(key => ArchiveName(key.NuGetId, key.Version), key => key, StringComparer.Ordinal);
        foreach (var framework in plan.NuGetLock.GetProperty("dependencies").EnumerateObject())
        foreach (var entry in framework.Value.EnumerateObject())
        {
            var id = entry.Name.ToLowerInvariant();
            var version = entry.Value.GetProperty("resolved").GetString()!.ToLowerInvariant();
            var expected = entry.Value.GetProperty("contentHash").GetString();
            if (!PackageIdentity.IsId(id) || !PackageIdentity.IsVersion(version))
                throw new InvalidDataException("NuGet returned an invalid locked package identity.");
            if (pinned.TryGetValue((id, version), out var prior))
            {
                if (prior.NuGetContentHash != expected) throw new InvalidDataException($"NuGet returned conflicting hashes for {id} {version}.");
                continue;
            }

            var archive = ArchiveName(id, version);
            if (!names.TryAdd(archive, (id, version)) && names[archive] != (id, version))
            {
                var existing = names[archive];
                throw new InvalidDataException($"Packages {existing.NuGetId} {existing.Version} and {id} {version} have the same archive name.");
            }
            var path = Path.Combine(feed, archive);
            var origin = roots.GetValueOrDefault((id, version))?.SourceFeed ?? "upload";
            if (!roots.ContainsKey((id, version)))
            {
                if (File.Exists(path))
                    origin = baseline!.Single(package => package.Id == id && package.Version == version).Source;
                else
                {
                    var cached = await relay.ArchiveAsync(id, version)
                        ?? throw new InvalidDataException($"The approved dependency {id} {version} is unavailable.");
                    File.Copy(cached.Path, path);
                    origin = cached.Source;
                }
            }
            await using var read = File.OpenRead(path);
            var sha = Convert.ToBase64String(await SHA512.HashDataAsync(read, ct));
            read.Position = 0;
            using var reader = new PackageArchiveReader(read, leaveStreamOpen: true);
            var contentHash = reader.GetContentHash(ct, () => sha);
            if (contentHash != expected) throw new InvalidDataException($"The dependency {id} {version} differs from its NuGet lock hash.");
            pinned.Add((id, version), new(id, version, sha, contentHash, origin));
        }
        if (roots.Keys.Any(key => !pinned.ContainsKey(key)))
            throw new InvalidDataException("The selected package is missing from the NuGet lock.");
        return pinned.Values.OrderBy(package => package.Id, StringComparer.Ordinal).ThenBy(package => package.Version, StringComparer.Ordinal).ToArray();
    }

    private static string ArchiveName(string id, string version) => $"{id}.{version}.nupkg";
    private sealed record PackageEvidence(string Id, string Version, string Sha512, string NuGetContentHash, string Source);

    private async Task<OperationResult> BuildAsync(OperationInput input, string directory,
        Func<ExecutionStage, CancellationToken, Task> reportStage, CancellationToken ct)
    {
        await reportStage(ExecutionStage.BuildingImage, ct);
        var planDir = Parent(input);
        foreach (var name in RecipeFiles)
            File.Copy(Path.Combine(planDir, name), Path.Combine(directory, name));
        var feed = Directory.CreateDirectory(Path.Combine(directory, "feed"));
        foreach (var nupkg in Directory.EnumerateFiles(Path.Combine(planDir, "feed"), "*.nupkg"))
            File.Copy(nupkg, Path.Combine(feed.FullName, Path.GetFileName(nupkg)));
        var manifest = Path.Combine(planDir, "package-sources.json");
        if (File.Exists(manifest)) await VerifySnapshotAsync(manifest, feed.FullName, input.DirectPackages(), ct);

        var tag = LocalTag(input.OperationId);
        var progress = new BuildLog(Path.Combine(directory, "build.log"));
        var request = await ReviewedInputsAsync(input, directory, ct);
        var image = await provider.BuildAsync(request, progress, ct);
        await using (var stream = File.OpenRead(image.ArchivePath))
            if ("sha256:" + Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)) != image.ArchiveSha256)
                throw new InvalidDataException("The built archive no longer matches its receipt.");

        var output = await DockerAsync(directory, ["load", "--input", image.ArchivePath], ct);
        // Containerd addresses a single-manifest image by manifest digest, classic Docker by config digest.
        var id = output.Split('\n', StringSplitOptions.TrimEntries)
            .SingleOrDefault(line => line.StartsWith("Loaded image ID: ", StringComparison.Ordinal))?["Loaded image ID: ".Length..];
        if (id is null || (id != image.ManifestDigest && id != image.ConfigDigest))
            throw new InvalidDataException("Docker did not load the image identified by the build receipt.");
        await DockerAsync(directory, ["tag", id, tag], ct);
        progress.Report("Verifying the stock host with networking disabled.");
        await reportStage(ExecutionStage.VerifyingImage, ct);
        await profiles.VerifyAsync(id, TimeSpan.FromMinutes(1), ct);
        await reportStage(ExecutionStage.SavingImage, ct);
        await DockerAsync(directory, ["save", "--output", Path.Combine(directory, "verified-image.tar"), tag], ct);
        progress.Report("Verified image saved.");
        return new OperationResult(Image: id);
    }

    private async Task<ImageBuildRequest> ReviewedInputsAsync(OperationInput input, string directory, CancellationToken ct)
    {
        var plan = PortalJson.Decode<ProfileLock>(await File.ReadAllTextAsync(Path.Combine(directory, "recipe.lock.json"), ct));
        var recipe = PortalJson.Decode<ImageRecipe>(await File.ReadAllTextAsync(Path.Combine(directory, "recipe.json"), ct));
        var roots = input.DirectPackages();
        if (plan.ShellSettingsSha256 != Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.ShellSettings))))
            throw new InvalidDataException("The shell settings differ from the approved plan.");
        if (recipe.SchemaVersion != 1 || plan is not { SchemaVersion: 2, BaseImageDigest: { } pinned, BaseImageId: null } ||
            plan.Platform != input.Platform || recipe.Platform != input.Platform || recipe.BaseImage != input.BaseImage ||
            !recipe.PullBaseImage || recipe.Shells != "shells.json" || recipe.NuGetConfig != "NuGet.Config" ||
            recipe.Packages.Count != roots.Length || roots.Any(p => recipe.Packages.GetValueOrDefault(p.NuGetId) != p.Version) ||
            !MatchesBase(input.BaseImage, pinned))
            throw new InvalidDataException("The approved recipe, platform or base image changed.");

        // Recheck NuGet and the host-provided subset against only the reviewed archives. Never refresh a tag.
        var pinnedPath = Path.Combine(directory, "pinned.recipe.json");
        await File.WriteAllTextAsync(pinnedPath, PortalJson.Encode(recipe with { BaseImage = pinned }), ct);
        await File.WriteAllTextAsync(Path.Combine(directory, "NuGet.Config"), BakedConfiguration().ToString(), ct);
        var actual = await profiles.PlanAsync(pinnedPath, Path.Combine(directory, "checked.lock.json"), ct);
        if (actual.ShellSettingsSha256 != plan.ShellSettingsSha256 || actual.TargetFramework != plan.TargetFramework ||
            actual.BaseImageDigest != pinned || actual.Platform != plan.Platform || !actual.Packages.SequenceEqual(plan.Packages) ||
            !JsonElement.DeepEquals(actual.NuGetLock, plan.NuGetLock))
            throw new InvalidDataException("The resolved profile differs from the approved lock.");
        return new(directory, pinned, plan.Platform, plan.ShellSettingsSha256,
            plan.Packages.Select(p => new BakedPackage(p.Id, p.Version, p.Sha512)).ToArray());
    }

    private static bool MatchesBase(string requested, string pinned)
    {
        var name = requested.Split('@')[0];
        var tag = name.LastIndexOf(':');
        var repository = tag > name.LastIndexOf('/') ? name[..tag] : name;
        var parts = pinned.Split('@');
        return parts.Length == 2 && parts[0] == repository && ContainerRegistryReleases.IsDigest(parts[1]) &&
            (!requested.Contains('@') || requested.EndsWith("@" + parts[1], StringComparison.Ordinal));
    }

    private static async Task VerifySnapshotAsync(string manifest, string feed, ProfilePackage[] roots, CancellationToken ct)
    {
        var packages = PortalJson.Decode<PackageEvidence[]>(await File.ReadAllTextAsync(manifest, ct));
        if (roots.Any(root => !packages.Any(p => p.Id == root.NuGetId && p.Version == root.Version && p.Sha512 == root.Sha512)))
            throw new InvalidDataException("A requested package differs from the approved snapshot.");
        var remaining = Directory.EnumerateFiles(feed, "*.nupkg").Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        foreach (var package in packages)
        {
            var name = ArchiveName(package.Id, package.Version);
            if (!PackageIdentity.IsId(package.Id) || !PackageIdentity.IsVersion(package.Version) || !remaining.Remove(name))
                throw new InvalidDataException("The approved package archive set has changed.");
            await using var read = File.OpenRead(Path.Combine(feed, name));
            if (Convert.ToBase64String(await SHA512.HashDataAsync(read, ct)) != package.Sha512)
                throw new InvalidDataException($"The approved archive for {package.Id} {package.Version} has changed.");
        }
        if (remaining.Count > 0) throw new InvalidDataException("The approved package archive set has changed.");
    }

    private async Task<OperationResult> PublishAsync(OperationInput input, string directory,
        Func<ExecutionStage, CancellationToken, Task> reportStage, CancellationToken ct)
    {
        await reportStage(ExecutionStage.PublishingImage, ct);
        var registryHost = registry ?? throw new InvalidOperationException("Configure a registry before publishing.");
        var buildId = input.ParentId!.Value;
        var archive = Path.Combine(Parent(input), "verified-image.tar");
        await DockerAsync(directory, ["load", "--input", archive], ct);
        var repository = registryHost + "/nuplane/" + input.OrganizationId.ToString("N") + "/" + input.ProjectId.ToString("N");
        if (input.Destination is { } destination)
        {
            if (!string.Equals(destination.Host, registryHost, StringComparison.OrdinalIgnoreCase) ||
                !WorkspaceAddresses.IsRepository(destination.Repository))
                throw new InvalidDataException("The destination is outside the configured development registry.");
            repository = $"{registryHost}/{destination.Repository}";
        }
        var tag = repository + ":candidate-" + buildId.ToString("N");
        await DockerAsync(directory, ["tag", LocalTag(buildId), tag], ct);
        var output = await DockerAsync(directory, ["push", tag], ct);
        var digest = DigestPattern().Match(output);
        if (!digest.Success) throw new InvalidDataException("The registry push did not return an image manifest digest.");
        return new OperationResult(Image: repository + "@" + digest.Groups[1].Value, Digest: digest.Groups[1].Value);
    }

    private static string LocalTag(Guid buildId) => "nuplane-local/candidate:" + buildId.ToString("N");
    private string Parent(OperationInput input) =>
        paths.Job(input.OrganizationId, input.ProjectId, input.ParentId!.Value);

    [GeneratedRegex(@"digest:\s+(sha256:[a-f0-9]{64})")]
    private static partial Regex DigestPattern();

    private static async Task<string> DockerAsync(string directory, string[] arguments, CancellationToken ct)
    {
        var start = new ProcessStartInfo("docker")
        {
            WorkingDirectory = directory, UseShellExecute = false,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start Docker.");
        using var cancellation = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        });
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        await process.WaitForExitAsync(ct);
        var output = await stdout + Environment.NewLine + await stderr;
        await File.AppendAllTextAsync(Path.Combine(directory, "build.log"), output, ct);
        if (process.ExitCode != 0) throw new InvalidOperationException($"Docker {arguments[0]} failed with exit code {process.ExitCode}.");
        return output;
    }

    private sealed class BuildLog(string file) : IProgress<string>
    {
        private readonly object sync = new();
        public void Report(string value) { lock (sync) File.AppendAllText(file, value + Environment.NewLine); }
    }
}
