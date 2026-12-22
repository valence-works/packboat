using System.Text.Json;
using System.Text.Json.Serialization;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed class ClaimedVolume(ArtifactPaths paths, Guid slot, string owner, string marker,
    Func<Guid, string> volumeName, string driver, int? initialUid)
{
    public ClaimedVolume(ArtifactPaths paths, DeploymentTemplate template, Guid slot)
        : this(paths, slot, template.Definition.Id, template.Definition.Requirements.Volume.ClaimFile,
            org => template.VolumeName(org, slot), template.Definition.Requirements.Volume.Driver,
            template.Definition.Requirements.Volume.InitializeFromImageUid) { }

    public static ClaimedVolume ForContainer(ArtifactPaths paths, string name, Guid? environment = null)
    {
        if (!ContainerSettings.ValidVolumeName(name)) throw new ArgumentException("Invalid volume name.");
        var claim = $"container-volume-{name}.json";
        if (environment is { } id) claim = Path.Combine("environments", id.ToString("N"), claim);
        return new(paths, Guid.Empty, "registry-image", claim,
            org => ContainerVolume.DockerName(org, name, environment), "local", null);
    }

    private sealed record Claim([property: JsonRequired] Guid Id, [property: JsonRequired] bool Ready);
    private string Marker(Guid org) => Path.Combine(paths.Project(org, slot), marker);

    public async Task<TemplateStorage> ObserveAsync(Guid org, CancellationToken ct)
    {
        var path = Marker(org);
        Claim? claim = null;
        if (File.Exists(path))
        {
            try { claim = PortalJson.Decode<Claim>(await File.ReadAllTextAsync(path, ct)); }
            catch (Exception error) when (error is JsonException or InvalidDataException) { return new("Conflict", null); }
            if (claim.Id == Guid.Empty) return new("Conflict", null);
        }
        var volume = await LocalBerths.DockerAsync(["volume", "inspect", volumeName(org)], ct);
        if (!volume.Success)
        {
            if (!volume.Error.Contains("no such volume", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Could not observe the local storage volume.");
            return new(claim?.Ready == true ? "Missing" : "New", claim?.Id);
        }
        using var json = JsonDocument.Parse(volume.Out);
        var entry = json.RootElement[0];
        if (claim is null || entry.GetProperty("Driver").GetString() != driver ||
            entry.GetProperty("Options") is { ValueKind: JsonValueKind.Object } options && options.EnumerateObject().Any() ||
            entry.GetProperty("Labels") is not { ValueKind: JsonValueKind.Object } labels ||
            !Label("io.packboat.organization", org.ToString("D")) || !Label("io.packboat.template", owner) ||
            !Label("io.packboat.volume", claim.Id.ToString("D")) ||
            slot != Guid.Empty && !Label("io.packboat.placement-slot", slot.ToString("D"))) return new("Conflict", null);
        return new(claim.Ready ? "Retained" : "New", claim.Id);
        bool Label(string key, string expected) => labels.TryGetProperty(key, out var value) && value.GetString() == expected;
    }

    public async Task RequireRetainedAsync(Guid org, Guid volumeId, CancellationToken ct)
    {
        if (await ObserveAsync(org, ct) != new TemplateStorage("Retained", volumeId))
            throw new InvalidOperationException("The reviewed storage volume is missing or its ownership changed.");
    }

    public async Task EnsureAsync(Guid org, Guid volumeId, string storageState, string mountPath, string image, CancellationToken ct)
    {
        var status = await ObserveAsync(org, ct);
        if (status.State != storageState || status.VolumeId is { } id && volumeId != id)
            throw new InvalidOperationException("The reviewed storage binding changed. Review it again before launching.");
        if (status.State == "Retained") return;
        if (status.State != "New") throw new InvalidOperationException("The storage volume cannot be initialized.");
        var path = Marker(org);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (status.VolumeId is null)
        {
            // Claim before creating the volume. Interrupted creation can resume only its own claim.
            Write(path, new(volumeId, false), overwrite: false);
        }
        List<string> create = ["volume", "create", "--driver", driver, "--label", $"io.packboat.organization={org:D}",
            "--label", "io.packboat.template=" + owner, "--label", $"io.packboat.volume={volumeId:D}",
        ];
        if (slot != Guid.Empty) create.AddRange(["--label", $"io.packboat.placement-slot={slot:D}"]);
        create.Add(volumeName(org));
        await LocalBerths.RequireAsync(create.ToArray(), "Could not create the reviewed Docker volume.", ct);
        if (await ObserveAsync(org, ct) != new TemplateStorage("New", volumeId))
            throw new InvalidOperationException("The Docker volume does not match the reviewed storage identity.");
        if (initialUid is { } uid)
            await LocalBerths.RequireAsync(["run", "--rm", "--pull", "never", "--network", "none", "--cap-drop", "ALL",
                "--security-opt", "no-new-privileges", "--entrypoint", "/bin/sh",
                "--mount", $"type=volume,source={volumeName(org)},target={mountPath}",
                image, "-ec", """test "$(id -u)" = "$1" && test -w "$2" && entries=$(ls -A "$2") && test -z "$entries" """,
                "volume-check", uid.ToString(System.Globalization.CultureInfo.InvariantCulture), mountPath],
                "The fresh Docker volume must be empty and writable by the reviewed image user.", ct);
        Write(path, new(volumeId, true), overwrite: true);
    }

    private static void Write(string file, Claim claim, bool overwrite)
    {
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, PortalJson.Encode(claim)); File.Move(temporary, file, overwrite); }
        finally { File.Delete(temporary); }
    }
}
