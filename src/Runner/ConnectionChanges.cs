using System.Diagnostics;
using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

// Opt-in, single local pilot. The browser never supplies a path, grant, container or environment value.
internal static class ConnectionChanges
{
    internal static void Map(RouteGroupBuilder berths, IConfiguration config)
    {
        if (config["Runner:RequirementsPilot:Directory"] is not { Length: > 0 } root ||
            config["Runner:RequirementsPilot:Assembly"] is not { Length: > 0 } assembly ||
            !Path.IsPathFullyQualified(root) || !Path.IsPathFullyQualified(assembly)) return;

        berths.MapGet("/connection-placements", (Guid org, Guid project, string? image) =>
        {
            if (project != Guid.Empty) return Results.NotFound();
            var folder = Path.Combine(root, org.ToString("N"));
            var ids = Directory.Exists(folder) ? Directory.EnumerateDirectories(folder)
                .Where(path => Guid.TryParseExact(Path.GetFileName(path), "N", out _) &&
                    (File.Exists(Path.Combine(path, "current.json")) || File.Exists(Path.Combine(path, "import-image"))))
                .Where(path => image is null ||
                    !File.Exists(Path.Combine(path, "current.json")) && !File.Exists(Path.Combine(path, "applying")) &&
                    !File.Exists(Path.Combine(path, "studio.json")) && File.ReadAllText(Path.Combine(path, "import-image")).Trim() == image)
                .Select(path => Guid.Parse(Path.GetFileName(path))).ToArray() : Array.Empty<Guid>();
            return Results.Ok(ids);
        });

        berths.MapPost("/connection-change", async (Guid org, Guid project, ConnectionCommand command, CancellationToken ct) =>
        {
            var placement = command.Placement;
            if (placement.SlotId != project || command.Action is not ("status" or "review" or "apply"))
                return Results.BadRequest();
            var folder = Path.Combine(root, org.ToString("N"), placement.Id.ToString("N"));
            if (!Directory.Exists(folder)) return Results.NotFound();
            try
            {
                using var gate = new FileStream(Path.Combine(folder, "operation.lock"), FileMode.OpenOrCreate,
                    FileAccess.ReadWrite, FileShare.None);
                var actual = JsonSerializer.Deserialize<TemplatePlacement>(File.ReadAllBytes(Path.Combine(folder, "placement.json")),
                    JsonSerializerOptions.Web);
                if (actual is null || actual != placement with { Engine = actual.Engine }) return Results.Ok(new ConnectionChange("blocked"));
                return Results.Ok(await ExecuteAsync(folder, assembly, org, command, config["Runner:Token"]!, ct));
            }
            catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or
                KeyNotFoundException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidDataException or FormatException)
            {
                return Results.Ok(new ConnectionChange("unknown"));
            }
        });
    }

    private static ConsumerChange[] Bindings(ServiceMetadata metadata, JsonElement databases) =>
        metadata.Requirements.Select(row =>
        {
            var logical = row.Connection;
            var index = logical switch { "primary" => 0, "secondary" => 1, _ => throw new InvalidOperationException() };
            return new ConsumerChange(row.Consumer, "", databases[index].GetString()!, logical);
        }).ToArray();

    private static async Task<ConnectionChange> ExecuteAsync(string folder, string assembly, Guid org,
        ConnectionCommand command, string token, CancellationToken ct)
    {
        string FileAt(string name) => Path.Combine(folder, name);
        var statePath = FileAt("current.json");
        var pending = FileAt("applying");
        var recovered = FileAt("recovered");
        if (File.Exists(pending)) return new("unknown");
        var installed = FileAt("application-requirements.json");
        var importing = !File.Exists(statePath);
        var current = importing ? default : JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(statePath));
        var digest = importing ? File.ReadAllText(FileAt("import-image")).Trim() : current.GetProperty("imageDigest").GetString()!;
        var studio = importing ? StudioImport.Read(folder) : null;
        var selection = command.Selection;
        var authority = FileAt("authority.json");
        var manifest = File.Exists(installed) ? installed : FileAt("split-requirements.json");
        var file = FileAt(Guid.NewGuid().ToString("N") + ".review");
        if (importing)
        {
            if (command.Action == "status") return new("import", digest, Options:
                studio is null ? null : await studio.OptionsAsync(folder, digest, ct));
            if (studio is not null)
            {
                if (selection is null || command.Manifest is not null) return new("invalid");
                authority = StudioImport.Grant(folder, selection.Database);
                if (!File.Exists(authority)) return new("stale");
            }
            else if (selection is not null || command.Manifest is not { Length: > 0 and <= 16384 }) return new("invalid");
            manifest = FileAt(Guid.NewGuid().ToString("N") + ".upload");
        }
        else
        {
            if (command.Manifest is not null || selection is not null) return new("stale");
            if (File.Exists(installed) && (File.Exists(FileAt("import-image")) ||
                current.GetProperty("secondary").ValueKind == JsonValueKind.Null))
            {
                if (command.Action != "status") return new("stale");
                var bytes = File.ReadAllBytes(installed);
                if (WorkbenchProjection.Sha256(bytes) != current.GetProperty("manifestSha256").GetString()) return new("unknown");
                var imported = ApplicationRequirements.Import(bytes);
                var build = current.TryGetProperty("studioBuild", out var buildId) ? buildId.GetGuid() : (Guid?)null;
                bool? ready = build is null ? null : (await RunAsync("probe")).Exit == 0;
                return new("deployed", digest, Bindings(imported, current.GetProperty("databases")),
                    Build: build, Ready: ready, Metadata: imported);
            }
        }
        async Task<(int Exit, string Output)> RunAsync(string action)
        {
            var start = new ProcessStartInfo("dotnet")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { assembly, action, org.ToString("D"), manifest,
                    FileAt("placement.json"), authority, file }
            };
            if (!importing) start.ArgumentList.Add(current.GetProperty("container").GetString()!);
            start.Environment["PACKBOAT_PILOT_TOKEN"] = token;
            using var child = Process.Start(start) ?? throw new InvalidOperationException();
            var output = child.StandardOutput.ReadToEndAsync();
            var error = child.StandardError.ReadToEndAsync();
            // The pilot has its own startup and recovery deadlines. A closed tab must not interrupt recovery.
            await child.WaitForExitAsync();
            await error;
            return (child.ExitCode, await output);
        }

        try
        {
            var applying = command.Action == "apply";
            string? archive = null;
            if (studio is not null)
            {
                try
                {
                    var input = await studio.ResolveAsync(selection!.Build, digest, ct);
                    File.WriteAllBytes(manifest, input.Manifest);
                    archive = input.Archive;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidDataException)
                {
                    return new(applying ? "stale" : "invalid");
                }
            }
            else if (importing) File.WriteAllText(manifest, command.Manifest);
            ServiceMetadata? metadata = null;
            if (importing)
            {
                try { metadata = ApplicationRequirements.Import(File.ReadAllBytes(manifest)); }
                catch (InvalidDataException) { return new(applying ? "stale" : "invalid"); }
                if (metadata.ImageDigest != digest) return new(applying ? "stale" : "invalid");
            }
            if ((await RunAsync(importing ? "review" : "review-change")).Exit != 0)
                return new(applying ? "stale" : importing ? "invalid" : "blocked");
            var bytes = File.ReadAllBytes(file);
            var review = JsonSerializer.Deserialize<JsonElement>(bytes);
            if (importing)
            {
                if (review.GetProperty("target").GetProperty("imageDigest").GetString() != digest) return new("invalid");
                var bindings = Bindings(metadata!, review.GetProperty("databases"));
                var hash = WorkbenchProjection.Sha256(bytes);
                var approval = hash;
                if (studio is not null)
                {
                    var resolved = review.GetProperty("projection").GetProperty("assignments")[0].GetProperty("connection");
                    if (resolved.GetProperty("id").GetGuid() != selection!.Database) return new("stale");
                    approval = WorkbenchProjection.Sha256(JsonSerializer.SerializeToUtf8Bytes(new { studio, selection, archive, hash }));
                }
                if (!applying) return new("preview", digest, bindings, approval, Build: selection?.Build, Metadata: metadata);
                if (command.Review != approval) return new("stale");
                if (studio is not null)
                {
                    try { await studio.LoadAsync(selection!.Build, archive!, digest, ct); }
                    catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or InvalidDataException or JsonException)
                    {
                        return new("download-failed");
                    }
                }
                ct.ThrowIfCancellationRequested();
                File.WriteAllText(pending, hash);
                var launched = await RunAsync("apply");
                if (launched.Exit != 0) return new("unknown");
                var launch = JsonSerializer.Deserialize<JsonElement>(launched.Output);
                if (launch.GetProperty("reviewDigest").GetString() != hash ||
                    launch.GetProperty("manifestSha256").GetString() != WorkbenchProjection.Sha256(File.ReadAllBytes(manifest)) ||
                    launch.GetProperty("imageDigest").GetString() != digest) return new("unknown");
                var output = launched.Output;
                if (selection is not null)
                {
                    var stored = System.Text.Json.Nodes.JsonNode.Parse(output)!;
                    stored["studioBuild"] = selection.Build;
                    stored["archiveSha256"] = archive;
                    output = stored.ToJsonString();
                }
                File.Move(manifest, installed);
                File.WriteAllText(statePath + ".tmp", output);
                File.Move(statePath + ".tmp", statePath);
                File.Delete(pending);
                return new("deployed", digest, bindings, Build: selection?.Build, Ready: selection is null ? null : true, Metadata: metadata);
            }
            var active = review.GetProperty("active");
            var old = current.GetProperty("databases");
            var next = review.GetProperty("databases");
            if (active.GetProperty("launch").GetGuid() != current.GetProperty("launch").GetGuid() ||
                active.GetProperty("secondary").GetGuid() != current.GetProperty("secondary").GetProperty("connection").GetProperty("id").GetGuid() ||
                digest != review.GetProperty("target").GetProperty("imageDigest").GetString() ||
                old[0].GetString() != next[0].GetString()) return new("blocked");

            var impacts = review.GetProperty("requirementsList").EnumerateArray().Select(row =>
            {
                var index = row.GetProperty("connection").GetString() == "primary" ? 0 : 1;
                return new ConsumerChange(row.GetProperty("consumer").GetString()!, old[index].GetString()!, next[index].GetString()!);
            }).ToArray();
            // Include the current names shown to the owner as well as the resolved proposal.
            var fingerprint = WorkbenchProjection.Sha256(JsonSerializer.SerializeToUtf8Bytes(new
                { Digest = WorkbenchProjection.Sha256(bytes), Impacts = impacts }));
            if (applying && command.Review != fingerprint) return new("stale");
            if (impacts.All(item => item.Current == item.Proposed))
            {
                // A credential or resource change behind an identical database name needs a different review.
                var proposed = review.GetProperty("projection").GetProperty("assignments")[1];
                if (!JsonElement.DeepEquals(current.GetProperty("secondary"), proposed)) return new("blocked");
                return new("current", digest, impacts);
            }
            if (command.Action == "status") return new(File.Exists(recovered) ? "recovered" : "available", digest, impacts);
            if (!applying) return new("review", digest, impacts, fingerprint);

            ct.ThrowIfCancellationRequested();
            File.WriteAllText(pending, fingerprint);
            var result = await RunAsync("apply-change");
            if (result.Exit == 2)
            {
                File.Delete(pending);
                return new("stale");
            }
            if (result.Exit == 3)
            {
                File.WriteAllText(recovered, fingerprint);
                File.Delete(pending);
                return new("recovered", digest, impacts);
            }
            if (result.Exit != 0) return new("unknown");
            var receipt = JsonSerializer.Deserialize<JsonElement>(result.Output);
            if (receipt.GetProperty("reviewDigest").GetString() != WorkbenchProjection.Sha256(bytes) ||
                receipt.GetProperty("imageDigest").GetString() != digest) return new("unknown");
            File.WriteAllText(statePath + ".tmp", result.Output);
            File.Move(statePath + ".tmp", statePath, true);
            File.Delete(recovered);
            File.Delete(pending);
            return new("applied", digest, impacts);
        }
        finally
        {
            File.Delete(file);
            if (importing) File.Delete(manifest);
        }
    }
}
