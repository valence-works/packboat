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
    private sealed record Variant(string Directory, string[] Capabilities, string Plan, string Recipe, string Lock);
    private sealed record Profile(string Title, string Description, Dictionary<string, string> Targets, Variant[] Variants);
    private sealed record Accepted(Guid Org, Guid Project, PresetSelection Selection);
    private sealed record Review(PresetSelection Selection, JsonNode Plan, Variant Variant);
    private string? Install => config["Runner:PresetRoot"];
    private string Work(Guid org, Guid project) => Path.Combine(paths.Project(org, project), "preset-builds");
    private static string Hash(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
    private T Read<T>(string name) => PortalJson.Decode<T>(File.ReadAllText(Path.Combine(Install!, name)));

    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/preset", (Guid org, Guid project, PresetJobs jobs, CancellationToken ct) =>
            jobs.DescribeAsync(org, project, ct));
        group.MapPost("/preset", (Guid org, Guid project, PresetSelection selection, PresetJobs jobs, CancellationToken ct) =>
            jobs.SubmitAsync(org, project, selection, ct));
    }

    private async Task<IResult> DescribeAsync(Guid org, Guid project, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(Install)) return Results.Ok(new { available = false });
        var profile = Read<Profile>("profile.json");
        var baseline = profile.Variants.Single(v => v.Capabilities.Length == 0);
        var counts = Read<JsonObject>(Path.Combine(baseline.Directory, "plan.json"))["targets"]!.AsArray()
            .ToDictionary(t => (string)t!["id"]!, t => new
            {
                packages = t!["packages"]!.AsArray().Count, features = t["closure"]!.AsArray().Count
            });
        var root = Work(org, project);
        object? latest = null;
        var file = Directory.Exists(root) ? Directory.EnumerateDirectories(root).Select(JobJournal.AcceptedFile)
            .Where(File.Exists).MaxBy(File.GetLastWriteTimeUtc) : null;
        if (file is not null)
        {
            var accepted = PortalJson.Decode<Accepted>(await File.ReadAllTextAsync(file, ct));
            var selection = accepted.Selection;
            var reply = await journal.ReadAsync(Path.GetDirectoryName(file)!, selection.ReviewId, ct);
            latest = new { selection.ReviewId, selection.Capabilities, reply!.State, reply.Stage, images = reply.Result?.Plan };
        }
        return Results.Ok(new
        {
            available = true, profile.Title, profile.Description, profile.Targets, counts,
            preset = Read<JsonObject>("intent.json")["preset"],
            capabilities = Read<JsonObject>("catalog.json")["capabilities"], latest
        });
    }

    private async Task<IResult> SubmitAsync(Guid org, Guid project, PresetSelection selection, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(Install)) return Results.NotFound();
        if (selection.Capabilities is null || selection.Preset != (string?)Read<JsonObject>("intent.json")["preset"]!["id"] ||
            !Read<Profile>("profile.json").Variants.Any(v => v.Capabilities.SequenceEqual(selection.Capabilities)))
            return Results.Ok(new { error = "This selection is unavailable. Reload the preset." });
        var building = selection.ReviewId != Guid.Empty;
        Review review;
        try { review = await PlanAsync(org, project, building ? selection : selection with { ReviewId = Guid.NewGuid() }, ct); }
        catch (InvalidDataException)
        {
            return Results.Ok(new { error = "The installed plan and locked inputs disagree. Restore the qualified preset before building." });
        }
        if (!building) return Results.Ok(new { review.Selection, review.Plan });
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
        var profile = Read<Profile>("profile.json");
        var variant = profile.Variants.Single(v => v.Capabilities.SequenceEqual(selection.Capabilities));
        var input = Read<JsonObject>("intent.json");
        if ((string?)input["preset"]!["id"] != selection.Preset)
            throw new InvalidDataException("The selected preset is no longer installed.");
        input["capabilities"] = JsonSerializer.SerializeToNode(selection.Capabilities);
        var scratch = Directory.CreateTempSubdirectory("packboat-plan-");
        try
        {
            foreach (var name in new[] { "catalog", "preset", "mappings", "inventory" })
                File.Copy(Path.Combine(Install!, name + ".json"), Path.Combine(scratch.FullName, name + ".json"));
            await File.WriteAllTextAsync(Path.Combine(scratch.FullName, "intent.json"), input.ToJsonString(), ct);
            var start = new ProcessStartInfo("dotnet")
            {
                ArgumentList = { Path.Combine(Install!, "cli", "keelchart.dll"), "plan", "intent.json" },
                WorkingDirectory = scratch.FullName, UseShellExecute = false, RedirectStandardOutput = true
            };
            using var process = Process.Start(start) ?? throw new InvalidOperationException("Keelchart is unavailable.");
            var output = process.StandardOutput.ReadToEndAsync(ct);
            try { await process.WaitForExitAsync(ct); }
            catch (OperationCanceledException) { if (!process.HasExited) process.Kill(true); throw; }
            if (process.ExitCode != 0) throw new InvalidDataException("Keelchart rejected the installed inputs.");
            var plan = JsonNode.Parse(await output)!;
            var folder = Path.Combine(Install!, variant.Directory);
            var snapshot = await File.ReadAllBytesAsync(Path.Combine(folder, "plan.json"), ct);
            if (Hash(snapshot) != variant.Plan || !JsonNode.DeepEquals(plan, JsonNode.Parse(snapshot)) ||
                Hash(await File.ReadAllBytesAsync(Path.Combine(folder, "recipe.json"), ct)) != variant.Recipe ||
                Hash(await File.ReadAllBytesAsync(Path.Combine(folder, "distribution.lock.json"), ct)) != variant.Lock)
                throw new InvalidDataException("The locked host projection differs from the Keelchart plan.");
            var approval = Hash(JsonSerializer.SerializeToUtf8Bytes(new
                { org, project, selection.ReviewId, selection.Preset, variant, profile.Title, profile.Description, profile.Targets }));
            return new(selection with { Approval = approval }, plan, variant);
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
        var folder = Path.Combine(Install!, variant.Directory);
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
        return new(Plan: JsonSerializer.SerializeToElement(images.Select((image, i) => new
            { targets[i].Id, image.ManifestDigest, image.ArchiveSha256 }), PortalJson.Options));
    }

    private sealed class Log(string path) : IProgress<string>
    {
        public void Report(string value) => File.AppendAllText(path, value + Environment.NewLine);
    }
}
