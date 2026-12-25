using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class DeploymentTemplateTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly DeploymentTemplate Orchard = DeploymentTemplates.ById("orchard-core")!;
    private static readonly DeploymentTemplate Essentials = DeploymentTemplates.ById("elsa-essentials-development")!;
    private static readonly TemplateBinding Binding = Orchard.Bind(Org, Guid.NewGuid(), "Retained");
    private static readonly OciArtifact Image = ImageFor(Orchard, Binding);
    private static readonly BerthLaunch Launch = LaunchFor(Orchard, Binding);

    // A second definition exercises the schema without adding a provider, deployable app or catalog entry.
    private static readonly TemplateDefinition Sample = Orchard.Definition with
    {
        Id = "fixture", Version = "1", Settings = new(8080, "/app", ImmutableDictionary<string, string>.Empty),
        Dependencies = new(), Readiness = new("/ready", "text/plain", [new(200, "ok", "Healthy")])
    };

    private static OciArtifact ImageFor(DeploymentTemplate template, TemplateBinding binding)
    {
        var a = template.Definition.Artifact;
        return new(template.Definition.Id, a.Registry, a.Repository, a.Reference, a.SourceDigest, a.Digest, a.Platform, "Unknown") { Template = binding };
    }

    private static BerthLaunch LaunchFor(DeploymentTemplate template, TemplateBinding binding) => new(Guid.NewGuid(), null,
        template.Definition.Settings.ContainerPort, template.Definition.Settings.AppPath, ImageFor(template, binding), template.Definition.Name);

    private static BerthLaunch With(TemplateBinding binding) => Launch with { Source = Image with { Template = binding } };

    private static DeploymentTemplate Read(TemplateDefinition definition) =>
        DeploymentTemplate.Read(JsonSerializer.SerializeToUtf8Bytes(definition, PortalJson.Options));

    [Fact]
    public void Matches_the_reviewed_launch_only()
    {
        Check(DeploymentTemplates.ForLaunch(Org, Launch) == Orchard);
        Check(DeploymentTemplates.ForLaunch(Guid.NewGuid(), Launch) is null);
        Check(DeploymentTemplates.ForLaunch(Org, Launch with { AppPath = "/different" }) is null);
    }

    [Fact]
    public void Rejects_a_changed_image()
    {
        var a = Orchard.Definition.Artifact;
        foreach (var changed in new[] { Image with { SourceDigest = a.Digest }, Image with { Digest = a.SourceDigest },
            Image with { Platform = "linux/arm64" }, Image with { Reference = "latest" }, Image with { Verification = "Verified" } })
            Check(DeploymentTemplates.ForLaunch(Org, Launch with { Source = changed }) is null, changed.ToString());
    }

    [Fact]
    public void Rejects_a_changed_binding()
    {
        foreach (var changed in new[] { Binding with { ContractDigest = Orchard.Definition.Artifact.Digest }, Binding with { SchemaVersion = 2 },
            Binding with { ContractDigest = null }, Binding with { SchemaVersion = null }, Binding with { Version = "2" }, Binding with { MountPath = "/elsewhere" } })
            Check(DeploymentTemplates.ForLaunch(Org, With(changed)) is null, changed.ToString());
    }

    [Fact]
    public void Still_reads_Orchard_journals_saved_before_contract_digests()
    {
        var legacy = Binding with { SchemaVersion = null, ContractDigest = null };
        var journal = PortalJson.Encode(new BerthRun(With(legacy), Image.Image + "@" + Image.Digest, "Removed"));
        Check(!journal.Contains("contractDigest") && !journal.Contains("schemaVersion"));
        Check(DeploymentTemplates.ForLaunch(Org, PortalJson.Decode<BerthRun>(journal).Launch) == Orchard);
        Check(DeploymentTemplates.ForLaunch(Org, With(legacy with { Recipe = "Other" })) is null);
    }

    [Fact]
    public void Elsa_essentials_keeps_its_reviewed_profile()
    {
        var profile = Essentials.Definition;
        Check(profile.Artifact is { Platform: "linux/arm64" } && profile.Artifact.SourceDigest == profile.Artifact.Reference);
        Check(profile.Readiness is { Path: "/health/ready", MediaType: "application/json", Shell: "default" });
        Check(profile.Requirements.Volume is { MountPath: "/app/data", InitializeFromImageUid: 1654 });
        Check(profile.Settings.Environment["ASPNETCORE_ENVIRONMENT"] == "Development");
        Check(!DeploymentTemplates.AcceptsLegacyReview(Essentials));
        Check(DeploymentTemplates.Resolve(Essentials.Bind(Org, Guid.NewGuid(), "New")) == Essentials);
    }

    [Fact]
    public void Each_environment_gets_its_own_volume()
    {
        var engine = Guid.NewGuid().ToString("D");
        var development = new TemplatePlacement(Guid.NewGuid(), Guid.NewGuid(), 1, 1, "Development", "Essentials", engine);
        var staging = new TemplatePlacement(Guid.NewGuid(), Guid.NewGuid(), 1, 1, "Staging", "Essentials", engine);
        var scoped = Essentials.Bind(Org, Guid.NewGuid(), "New", staging);
        Check(scoped.VolumeName != Essentials.VolumeName(Org) &&
            scoped.VolumeName != Essentials.Bind(Org, Guid.NewGuid(), "New", development).VolumeName);
        Check(staging.TargetId != development.TargetId && staging.SlotId != staging.Id);
        Check(DeploymentTemplates.ForLaunch(Org, LaunchFor(Essentials, scoped)) == Essentials);
        Check(DeploymentTemplates.ForLaunch(Org, LaunchFor(Essentials, scoped with { VolumeName = Essentials.VolumeName(Org) })) is null);
    }

    [Fact]
    public void Reads_a_template_without_database_or_recipe()
    {
        var loaded = Read(Sample);
        Check(loaded.Bind(Org, Guid.NewGuid(), "New") is { Database: null, Recipe: null, ReadinessPath: "/ready" });
        Check(DeploymentTemplates.ById("fixture") is null && !DeploymentTemplates.AcceptsLegacyReview(loaded));
        Check(Read(Sample with { Settings = Sample.Settings with { ContainerPort = 8081 } }).ContractDigest != loaded.ContractDigest);
    }

    [Fact]
    public void Rejects_invalid_definitions()
    {
        var volume = Orchard.Definition.Requirements.Volume;
        var profile = Essentials.Definition;
        var invalid = new Dictionary<string, TemplateDefinition>
        {
            ["schema version"] = Sample with { SchemaVersion = 2 },
            ["image digest"] = Sample with { Artifact = Sample.Artifact with { Digest = "latest" } },
            ["port"] = Sample with { Settings = Sample.Settings with { ContainerPort = -1 } },
            ["reserved claim file"] = Sample with { Requirements = new("NativeLocalDocker", volume with { ClaimFile = "berth.json" }) },
            ["claim file path"] = Sample with { Requirements = new("NativeLocalDocker", volume with { ClaimFile = "../shared.json" }) },
            ["target"] = Sample with { Requirements = new("Cloud", volume) },
            ["unbound database"] = Sample with { Dependencies = new(new("SQLite", "unbound", volume.MountPath + "/db")) },
            ["database path"] = Sample with { Dependencies = new(new("SQLite", volume.Id, volume.MountPath + "/../outside/db")) },
            ["ambiguous readiness"] = Sample with { Readiness = Sample.Readiness with { Responses = [new(200, "ok", "Healthy"), new(200, "ok", "Degraded")] } },
            ["readiness of another profile"] = Sample with { Readiness = profile.Readiness },
            ["requirements of another profile"] = Sample with { Requirements = profile.Requirements },
            ["shell"] = profile with { Readiness = profile.Readiness with { Shell = "other" } },
            ["root user"] = profile with { Requirements = profile.Requirements with { Volume = profile.Requirements.Volume with { InitializeFromImageUid = 0 } } },
            ["removal deletes data"] = Sample with { Lifecycle = Sample.Lifecycle with { Remove = "DeleteVolume" } }
        };
        Assert.All(invalid, item => Assert.Throws<InvalidDataException>(() => { Read(item.Value); }));
    }

    [Fact]
    public void Rejects_unknown_properties_and_loose_types()
    {
        var json = PortalJson.Encode(Sample);
        string[] invalid = [json.Insert(1, "\"customCommand\":\"override\","),
            json.Replace("\"containerPort\":8080", "\"containerPort\":\"8080\"", StringComparison.Ordinal)];
        Assert.All(invalid, item => Assert.ThrowsAny<JsonException>(() => { DeploymentTemplate.Read(Encoding.UTF8.GetBytes(item)); }));
    }
}
