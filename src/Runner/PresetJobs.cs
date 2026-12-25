using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

// The installed profile pairs each supported intent with a qualified host projection.
// Keelchart owns composition. Packboat never translates individual native features.
public sealed class PresetJobs(IConfiguration config, ArtifactPaths paths, JobJournal journal, IImageBuildProvider provider)
{
    private sealed record Variant(string Directory, string[] Capabilities, string Plan, string Recipe, string Lock, string? Requirements = null);
    private sealed record Profile(string Title, string Description, Dictionary<string, string> Targets, Variant[] Variants,
        string[]? Defaults = null, Dictionary<string, string>? Labels = null);
    private sealed record Accepted(Guid Org, Guid Project, PresetSelection Selection);
    private sealed record Review(PresetSelection Selection, JsonNode Plan, Variant Variant, string Root, JsonNode? Requirements);
    private string? Install => config["Runner:PresetRoot"];
    private string Work(Guid org, Guid project) => Path.Combine(paths.Project(org, project), "preset-builds");
    private static string Hash(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static T Read<T>(string root, string name) => PortalJson.Decode<T>(File.ReadAllText(Path.Combine(root, name)));

    private IEnumerable<string> Installed()
    {
        if (string.IsNullOrEmpty(Install)) yield break;
        yield return Install;
        var extra = Path.Combine(Install, "presets");
        if (Directory.Exists(extra))
            foreach (var root in Directory.EnumerateDirectories(extra).Order(StringComparer.Ordinal))
                if (File.Exists(Path.Combine(root, "profile.json"))) yield return root;
    }

    private static string Id(string root) => (string)Read<JsonObject>(root, "intent.json")["preset"]!["id"]!;

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/preset", (Guid org, Guid project, PresetJobs jobs, CancellationToken ct) =>
            jobs.DescribeAsync(org, project, ct));
        group.MapPost("/preset", (Guid org, Guid project, PresetSelection selection, PresetJobs jobs, CancellationToken ct) =>
            jobs.SubmitAsync(org, project, selection, ct));
    }

    private async Task<IResult> DescribeAsync(Guid org, Guid project, CancellationToken ct)
    {
        var roots = Installed().ToArray();
        if (roots.Length == 0) return Results.Ok(new { available = false });
        var work = Work(org, project);
        var remaining = roots.Select(Id).ToHashSet(StringComparer.Ordinal);
        var latest = new Dictionary<string, object>();
        if (Directory.Exists(work))
        {
            foreach (var file in Directory.EnumerateDirectories(work).Select(JobJournal.AcceptedFile)
                         .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc))
            {
                var accepted = PortalJson.Decode<Accepted>(await File.ReadAllTextAsync(file, ct));
                var selection = accepted.Selection;
                if (!remaining.Remove(selection.Preset)) continue;
                var reply = await journal.ReadAsync(Path.GetDirectoryName(file)!, selection.ReviewId, ct);
                latest.Add(selection.Preset, new { selection.ReviewId, selection.Capabilities, reply!.State, reply.Stage, images = reply.Result?.Plan });
                if (remaining.Count == 0) break;
            }
        }

        JsonObject Describe(string root)
        {
            var profile = Read<Profile>(root, "profile.json");
            var defaults = profile.Defaults ?? [];
            var baseline = profile.Variants.Single(v => v.Capabilities.SequenceEqual(defaults));
            var counts = Read<JsonObject>(root, Path.Combine(baseline.Directory, "plan.json"))["targets"]!.AsArray()
                .ToDictionary(t => (string)t!["id"]!, t => new
                {
                    packages = t!["packages"]!.AsArray().Count, features = t["closure"]!.AsArray().Count
                });
            var capabilities = Read<JsonObject>(root, "catalog.json")["capabilities"]!.AsArray()
                .Where(c => !defaults.Contains((string)c!["id"]!) &&
                            profile.Variants.Any(v => v.Capabilities.Contains((string)c["id"]!)));
            return JsonSerializer.SerializeToNode(new
            {
                available = true, profile.Title, profile.Description, profile.Targets, counts, defaults, profile.Labels,
                preset = Read<JsonObject>(root, "intent.json")["preset"], capabilities, latest = latest.GetValueOrDefault(Id(root))
            }, PortalJson.Options)!.AsObject();
        }

        // Keep the original single-profile response for existing clients.
        var result = Describe(roots[0]);
        result["alternatives"] = new JsonArray(roots.Skip(1).Select(Describe).ToArray());
        return Results.Ok(result);
    }

    private async Task<IResult> SubmitAsync(Guid org, Guid project, PresetSelection selection, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(Install)) return Results.NotFound();
        if (selection.Capabilities is null || !Installed().Any(root => Id(root) == selection.Preset &&
            Read<Profile>(root, "profile.json").Variants.Any(v => v.Capabilities.SequenceEqual(selection.Capabilities))))
            return Results.Ok(new { error = "This selection is unavailable. Reload the preset." });
        var building = selection.ReviewId != Guid.Empty;
        Review review;
        try { review = await PlanAsync(org, project, building ? selection : selection with { ReviewId = Guid.NewGuid() }, ct); }
        catch (InvalidDataException)
        {
            return Results.Ok(new { error = "The installed plan and locked inputs disagree. Restore the qualified preset before building." });
        }
        if (!building) return Results.Ok(new { review.Selection, review.Plan, review.Requirements });
        if (review.Selection.Approval != selection.Approval)
            return Results.Ok(new { error = "The selection or installed inputs changed. Review the plan again." });

        var directory = Directory.CreateDirectory(Path.Combine(Work(org, project), selection.ReviewId.ToString("N")));
        var file = JobJournal.AcceptedFile(directory.FullName);
        var request = PortalJson.Encode(new Accepted(org, project, selection));
        if (!await JobJournal.CreateOnceAsync(file, request, ct) && await File.ReadAllTextAsync(file, ct) != request)
            return Results.Ok(new { error = "This review was already used. Review the plan again." });
        return Results.Ok(new { selection.ReviewId });
    }

    private async Task<Review> PlanAsync(Guid org, Guid project, PresetSelection selection, CancellationToken ct)
    {
        var root = Installed().SingleOrDefault(r => Id(r) == selection.Preset)
            ?? throw new InvalidDataException("The selected preset is no longer installed.");
        var profile = Read<Profile>(root, "profile.json");
        var variant = profile.Variants.Single(v => v.Capabilities.SequenceEqual(selection.Capabilities));
        var result = JsonNode.Parse(await InvokeAsync(root, selection, variant, ct))!;
        var plan = result;
        JsonNode? requirements = null;
        if (variant.Requirements is not null)
        {
            if ((string?)result["planDigest"] != variant.Requirements || (string?)result["build"] != "ready")
                throw new InvalidDataException("The application requirements changed.");
            plan = result["plan"]!["composition"]!;
            result["plan"]!.AsObject().Remove("composition");
            requirements = result;
        }
        var folder = Path.Combine(root, variant.Directory);
        var snapshot = await File.ReadAllBytesAsync(Path.Combine(folder, "plan.json"), ct);
        if (Hash(snapshot) != variant.Plan || !JsonNode.DeepEquals(plan, JsonNode.Parse(snapshot)) ||
            Hash(await File.ReadAllBytesAsync(Path.Combine(folder, "recipe.json"), ct)) != variant.Recipe ||
            Hash(await File.ReadAllBytesAsync(Path.Combine(folder, "distribution.lock.json"), ct)) != variant.Lock)
            throw new InvalidDataException("The locked host projection differs from the Keelchart plan.");
        var approval = Hash(JsonSerializer.SerializeToUtf8Bytes(new
            { org, project, selection.ReviewId, selection.Preset, variant, profile.Title, profile.Description, profile.Targets, profile.Defaults, profile.Labels }));
        return new(selection with { Approval = approval }, plan, variant, root, requirements);
    }

    private async Task<string> InvokeAsync(string root, PresetSelection selection, Variant variant, CancellationToken ct,
        JsonNode? evidence = null)
    {
        var input = Read<JsonObject>(root, "intent.json");
        input["capabilities"] = JsonSerializer.SerializeToNode(selection.Capabilities);
        var scratch = Directory.CreateTempSubdirectory("packboat-plan-");
        try
        {
            foreach (var name in new[] { "catalog", "preset", "mappings", "inventory" })
                File.Copy(Path.Combine(root, name + ".json"), Path.Combine(scratch.FullName, name + ".json"));
            var start = new ProcessStartInfo("dotnet")
            {
                ArgumentList = { Path.Combine(Install!, "cli", "keelchart.dll") },
                WorkingDirectory = scratch.FullName, UseShellExecute = false, RedirectStandardOutput = true
            };
            var document = input;
            if (variant.Requirements is not null)
            {
                document = Read<JsonObject>(root, "application.json");
                document["intent"] = input;
            }
            var filename = variant.Requirements is null ? "intent.json" : "application.json";
            await File.WriteAllTextAsync(Path.Combine(scratch.FullName, filename), document.ToJsonString(), ct);
            start.ArgumentList.Add(evidence is not null ? "manifest" : variant.Requirements is null ? "plan" : "requirements");
            start.ArgumentList.Add(filename);
            if (evidence is not null)
            {
                await File.WriteAllTextAsync(Path.Combine(scratch.FullName, "evidence.json"), evidence.ToJsonString(), ct);
                start.ArgumentList.Add("evidence.json");
            }
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Keelchart is unavailable.");
            var output = process.StandardOutput.ReadToEndAsync(ct);
            try { await process.WaitForExitAsync(ct); }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); throw; }
            if (process.ExitCode != 0) throw new InvalidDataException("Keelchart rejected the installed inputs.");
            return (await output).TrimEnd();
        }
        finally { scratch.Delete(true); }
    }

    internal async Task<OperationResult> ExecuteAsync(string request, string directory,
        Func<ExecutionStage, CancellationToken, Task> stage, CancellationToken ct)
    {
        var job = PortalJson.Decode<Accepted>(request);
        var review = await PlanAsync(job.Org, job.Project, job.Selection, ct);
        if (review.Selection.Approval != job.Selection.Approval)
            throw new InvalidDataException("The approved preset changed.");
        var variant = review.Variant;
        var folder = Path.Combine(review.Root, variant.Directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "plan.json"), review.Plan.ToJsonString(), ct);
        File.Copy(Path.Combine(folder, "distribution.lock.json"), Path.Combine(directory, "distribution.lock.json"));
        var targets = review.Plan["targets"]!.Deserialize<ReviewedTarget[]>(PortalJson.Options)!;
        var log = new Log(Path.Combine(directory, "build.log"));
        await stage(ExecutionStage.BuildingImage, ct);
        var images = await provider.BuildLockedAsync(new(folder, Path.Combine(directory, "output"),
            variant.Recipe, variant.Lock, targets), log, ct);
        await stage(ExecutionStage.VerifyingImage, ct);
        foreach (var image in images)
        {
            await using var stream = File.OpenRead(image.ArchivePath);
            if ("sha256:" + Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct)) != image.ArchiveSha256)
                throw new InvalidDataException("An archive differs from its receipt.");
        }
        string? requirementsSha256 = null;
        if (review.Requirements is not null)
        {
            var evidence = JsonSerializer.SerializeToNode(new
            {
                planDigest = variant.Requirements,
                targets = targets.Select((t, i) => new { t.Id, t.Platform, imageDigest = images[i].ManifestDigest })
                    .OrderBy(t => t.Id, StringComparer.Ordinal)
            }, PortalJson.Options)!;
            var bytes = System.Text.Encoding.UTF8.GetBytes(await InvokeAsync(review.Root, job.Selection, variant, ct, evidence));
            var manifest = JsonNode.Parse(bytes)!;
            if ((string?)manifest["schema"] != "acs/application-requirements/pilot-1" ||
                (string?)manifest["planDigest"] != variant.Requirements ||
                !JsonNode.DeepEquals(manifest["targets"], evidence["targets"]) ||
                !JsonNode.DeepEquals(manifest["mapping"], review.Plan["intent"]!["mappings"]) ||
                new[] { "application", "connections", "requirements" }.Any(key =>
                    !JsonNode.DeepEquals(manifest[key], review.Requirements["plan"]![key])))
                throw new InvalidDataException("The manifest differs from the reviewed requirements or built images.");
            await File.WriteAllBytesAsync(Path.Combine(directory, "output", "application-requirements.json"), bytes, ct);
            requirementsSha256 = Hash(bytes);
        }
        return new(Plan: JsonSerializer.SerializeToElement(images.Select((image, i) => new
            { targets[i].Id, image.ManifestDigest, image.ArchiveSha256, requirementsSha256 }), PortalJson.Options));
    }

    private sealed class Log(string path) : IProgress<string>
    {
        public void Report(string value) => File.AppendAllText(path, value + Environment.NewLine);
    }
}
