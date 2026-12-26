using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NuGet.Packaging;
using ValenceWorks.Rivetline;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

public sealed partial class ImageOperations(ArtifactPaths paths, string? registry, string registryNamespace = InstallationNamespace.Original)
{
    private const string ShellSettings = "context/shells.json";
    private static readonly string[] RecipeFiles = ["recipe.json", "recipe.lock.json", ShellSettings, "NuGet.Config"];
    private readonly DistributionBuilder builder = new();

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
            Directory.CreateDirectory(Path.Combine(directory, "context"));
            await File.WriteAllTextAsync(Path.Combine(directory, ShellSettings), input.ShellSettings, ct);
            var recipe = new
            {
                schemaVersion = 1,
                targets = new[]
                {
                    new
                    {
                        name = "application", input.Platform, input.BaseImage, context = "context",
                        packages = roots.ToDictionary(p => p.NuGetId, p => p.Version),
                        nuGetConfig = "NuGet.Config", allowPrerelease = true, useHostPackages = true,
                        assembly = new
                        {
                            files = new Dictionary<string, string> { ["shells.json"] = "/app/profile/shells.json" },
                            packagesTo = "/app/profile/packages", nuplaneTo = "/app/profile"
                        }
                    }
                }
            };
            var recipePath = Path.Combine(directory, "recipe.json");
            var lockPath = Path.Combine(directory, "recipe.lock.json");
            await File.WriteAllTextAsync(recipePath, PortalJson.Encode(recipe), ct);
            ReviewedPlan plan;
            var usedFeed = false;
            try { plan = await PrepareAsync(directory, recipePath, lockPath, ct); }
            catch (DistributionBuildException error) when (baseline is not null && DependencyFailure(error))
            {
                usedFeed = true;
                foreach (var package in baseline.Where(package => !roots.Any(root => root.NuGetId == package.Id)))
                    File.Delete(Path.Combine(feed.FullName, ArchiveName(package.Id, package.Version)));
                await File.WriteAllTextAsync(configPath, configuration.ToString(), ct);
                try { plan = await PrepareAsync(directory, recipePath, lockPath, ct); }
                catch (DistributionBuildException retry) when (DependencyFailure(retry) || HostConflict(retry))
                {
                    return ReviewConflict(input);
                }
            }
            catch (DistributionBuildException error) when (baseline is not null && HostConflict(error))
            {
                return ReviewConflict(input);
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

    private sealed record ReviewedPlan(string Platform, string BaseImageDigest, string ShellSettingsSha256,
        JsonElement NuGetLock, IReadOnlyList<PackageArchive> Packages, string BasePlatformDigest);

    private async Task<ReviewedPlan> PrepareAsync(string directory, string recipePath, string lockPath, CancellationToken ct)
    {
        var output = Path.Combine(directory, "prepare-" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = await builder.PrepareAsync(new(recipePath, output, lockPath), ct);
            var target = result.Receipt.Targets.Single();
            using var snapshot = JsonDocument.Parse(await File.ReadAllBytesAsync(result.LockPath, ct));
            var restore = snapshot.RootElement.GetProperty("targets")[0].GetProperty("nuGetLock").Clone();
            var settings = await File.ReadAllBytesAsync(Path.Combine(directory, ShellSettings), ct);
            return new(target.Platform, target.BaseImage, Convert.ToHexString(SHA256.HashData(settings)), restore,
                target.Packages, target.BasePlatformDigest);
        }
        finally
        {
            if (Directory.Exists(output)) Directory.Delete(output, recursive: true);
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

    private static OperationResult ReviewConflict(OperationInput input) => new(ProjectRevision: input.ProjectRevision,
        AutomaticReviewReason: "The updated package could not be resolved against the pinned dependency graph. Review an explicit build.");

    private static bool HostConflict(DistributionBuildException error) =>
        error.Failure is { Phase: DistributionBuildPhase.PackageResolution, Category: DistributionFailureCategory.Integrity };

    private static bool DependencyFailure(DistributionBuildException error) =>
        error.Failure.Phase == DistributionBuildPhase.PackageResolution &&
        (error.Message.Contains("NU11", StringComparison.Ordinal) || error.Message.Contains("NU16", StringComparison.Ordinal));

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

    private static async Task<IReadOnlyList<PackageEvidence>> SnapshotPackagesAsync(OperationInput input, ReviewedPlan plan,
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
        Directory.CreateDirectory(Path.Combine(directory, "context"));
        foreach (var name in RecipeFiles)
            File.Copy(Path.Combine(planDir, name), Path.Combine(directory, name));
        var feed = Directory.CreateDirectory(Path.Combine(directory, "feed"));
        foreach (var nupkg in Directory.EnumerateFiles(Path.Combine(planDir, "feed"), "*.nupkg"))
            File.Copy(nupkg, Path.Combine(feed.FullName, Path.GetFileName(nupkg)));
        var manifest = Path.Combine(planDir, "package-sources.json");
        await VerifySnapshotAsync(manifest, feed.FullName, ct);

        var tag = LocalTag(input.OperationId);
        var progress = new BuildLog(Path.Combine(directory, "build.log"));
        var result = await builder.BuildAsync(new DistributionBuildRequest(Path.Combine(directory, "recipe.json"),
            Path.Combine(directory, "distribution"), Path.Combine(directory, "recipe.lock.json"),
            RequireLock: true, Progress: progress)
        {
            Load = true, Tags = new Dictionary<string, string> { ["application"] = tag }
        }, ct);
        progress.Report("Verifying the image with networking disabled.");
        await reportStage(ExecutionStage.VerifyingImage, ct);
        var verified = Path.Combine(directory, "checked-image.tar");
        var imageId = await builder.VerifyAsync(result.Receipt.Targets.Single(), tag, TimeSpan.FromMinutes(2), verified, ct);
        await reportStage(ExecutionStage.SavingImage, ct);
        File.Move(verified, Path.Combine(directory, "verified-image.tar"));
        progress.Report("Verified image saved.");
        // Only a runner that also publishes needs the image in Docker. Otherwise every build would stay there.
        if (registry is null)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            // The archive is what counts, so the build is good without this.
            try { await DockerAsync(directory, ["image", "rm", "--force", tag], limit.Token); }
            catch (Exception error) when (error is InvalidOperationException or OperationCanceledException && !ct.IsCancellationRequested) { }
        }
        return new OperationResult(Image: imageId);
    }

    private static async Task VerifySnapshotAsync(string manifest, string feed, CancellationToken ct)
    {
        var packages = PortalJson.Decode<PackageEvidence[]>(await File.ReadAllTextAsync(manifest, ct));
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
        var repository = registryHost + "/" + registryNamespace + "/" + input.OrganizationId.ToString("N") + "/" + input.ProjectId.ToString("N");
        if (input.Destination is { } destination)
        {
            if (!string.Equals(destination.Host, registryHost, StringComparison.OrdinalIgnoreCase) ||
                !WorkspaceAddresses.IsRepository(destination.Repository))
                throw new InvalidDataException("The destination is outside the configured development registry.");
            if (OciSources.BelongsToAnother(input.OrganizationId, destination.Repository))
                throw new InvalidDataException("The repository belongs to another workspace.");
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
        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync(ct);
            var stderr = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);
            var output = await stdout + Environment.NewLine + await stderr;
            await File.AppendAllTextAsync(Path.Combine(directory, "build.log"), output, ct);
            if (process.ExitCode != 0) throw new InvalidOperationException($"Docker {arguments[0]} failed with exit code {process.ExitCode}.");
            return output;
        }
        finally
        {
            // A callback on the token can be disposed before it runs, which leaves docker running.
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
        }
    }

    private sealed class BuildLog(string file) : IProgress<DistributionBuildProgress>
    {
        public void Report(DistributionBuildProgress value) => Report(value.Phase.ToString());
        private readonly object sync = new();
        public void Report(string value) { lock (sync) File.AppendAllText(file, value + Environment.NewLine); }
    }
}
