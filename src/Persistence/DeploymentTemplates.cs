using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Nuplane.Portal.Persistence;

// V1 describes the reviewed, single-container profile the local runner can execute.
public sealed record TemplateDefinition(int SchemaVersion, string Id, string Name, string Version,
    TemplateArtifact Artifact, TemplateSettings Settings, TemplateRequirements Requirements, TemplateDependencies Dependencies,
    TemplateProbe Readiness, TemplateProvenance Provenance, TemplateLifecycle Lifecycle,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProjectionDeclaration? EnvironmentProjection = null);
public sealed record TemplateArtifact(string Registry, string Repository, string Reference, string SourceDigest, string Digest, string Platform);
public sealed record TemplateSettings(int ContainerPort, string AppPath, ImmutableDictionary<string, string> Environment, string? SetupRecipeSetting = null);
public sealed record TemplateRequirements(string Target, TemplateVolume Volume);
public sealed record TemplateVolume(string Id, string NameSuffix, string ClaimFile, string MountPath, string Driver,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? InitializeFromImageUid = null);
public sealed record TemplateDependencies(EmbeddedDatabase? EmbeddedDatabase = null);
public sealed record EmbeddedDatabase(string Name, string Volume, string File);
public sealed record TemplateProbe(string Path, string MediaType, ImmutableArray<ProbeResponse> Responses,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Shell = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? JsonShape = null);
public sealed record ProbeResponse(int Status, string Body, string State);
public sealed record TemplateProvenance(string Publisher, Uri ReleaseUrl, string Verification);
public sealed record TemplateLifecycle(string Stop, string Restart, string Remove, string Replace);

public sealed class DeploymentTemplate
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false, PropertyNameCaseInsensitive = false, NumberHandling = JsonNumberHandling.Strict
    };
    public TemplateDefinition Definition { get; }
    public string ContractDigest { get; }
    public ReadOnlyMemory<byte> Manifest { get; }
    public OciSource Source => new(Definition.Id, Definition.Name, Definition.Artifact.Registry, Definition.Artifact.Repository);
    public string VolumeName(Guid org, Guid slot = default) => slot == Guid.Empty
        ? $"packboat-{org:N}-{Definition.Requirements.Volume.NameSuffix}"
        : $"packboat-{org:N}-{slot:N}-{Definition.Requirements.Volume.NameSuffix}";

    private DeploymentTemplate(TemplateDefinition definition, ReadOnlySpan<byte> manifest)
    {
        Definition = definition;
        Manifest = manifest.ToArray();
        ContractDigest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Manifest.Span));
    }

    public static DeploymentTemplate Read(ReadOnlySpan<byte> manifest)
    {
        var d = JsonSerializer.Deserialize<TemplateDefinition>(manifest, Options) ?? throw new InvalidDataException("Missing template.");
        if ((d.Id == WorkbenchProjection.Id ? d.SchemaVersion != 2 : d.SchemaVersion != 1) || !Key(d.Id) || string.IsNullOrWhiteSpace(d.Name) || !OciSources.Reference(d.Version))
            throw new InvalidDataException("Unsupported template schema or identity.");
        if (d.Id == WorkbenchProjection.Id)
        {
            if (d.EnvironmentProjection is not { Kind: WorkbenchProjection.Id, SchemaVersion: 1 } projection ||
                projection.OverlaySha256.Count != 2)
                throw new InvalidDataException("Unsupported Workbench environment projection.");
            WorkbenchProjection.Overlay(projection, WorkbenchProjection.Shared);
            WorkbenchProjection.Overlay(projection, WorkbenchProjection.Paired);
        }
        else if (d.EnvironmentProjection is not null)
            throw new InvalidDataException("This template has no environment projection.");
        var artifact = d.Artifact;
        if (!OciSources.IsRegistryHost(artifact.Registry) || !WorkspaceAddresses.IsRepository(artifact.Repository) ||
            !OciSources.Reference(artifact.Reference) || !ContainerRegistryReleases.IsDigest(artifact.SourceDigest) ||
            !ContainerRegistryReleases.IsDigest(artifact.Digest) || artifact.Platform is not ("linux/amd64" or "linux/arm64"))
            throw new InvalidDataException("A pinned OCI artifact and supported Linux platform are required.");
        var volume = d.Requirements.Volume;
        const string claimSuffix = "-storage.json";
        if (d.Requirements.Target != "NativeLocalDocker" || volume.Driver != "local" || !Key(volume.Id) || !Key(volume.NameSuffix) ||
            !volume.ClaimFile.EndsWith(claimSuffix, StringComparison.Ordinal) || !Key(volume.ClaimFile[..^claimSuffix.Length]) ||
            !AbsolutePath(volume.MountPath) || volume.MountPath == "/" ||
            volume.InitializeFromImageUid is { } uid && (uid != 1654 ||
                (d.Id, volume.MountPath) is not (("elsa-essentials-development", "/app/data") or (WorkbenchProjection.Id, "/app/.elsa"))))
            throw new InvalidDataException("The template requires an unsupported target or volume.");
        if (d.Dependencies.EmbeddedDatabase is { } db && (string.IsNullOrWhiteSpace(db.Name) || db.Volume != volume.Id ||
            !AbsolutePath(db.File) || !db.File.StartsWith(volume.MountPath + "/", StringComparison.Ordinal)))
            throw new InvalidDataException("An embedded database must use a file inside its declared persistent volume.");
        var settings = d.Settings;
        if (settings.ContainerPort is < 1 or > 65535 || !AbsolutePath(settings.AppPath) ||
            settings.SetupRecipeSetting is { } key && !settings.Environment.ContainsKey(key) ||
            settings.Environment.Any(e => !Regex.IsMatch(e.Key, @"\A[A-Za-z_][A-Za-z0-9_]*\z") || e.Value is null || e.Value.Any(char.IsControl)))
            throw new InvalidDataException("Invalid template endpoint or environment settings.");
        var probe = d.Readiness;
        if (!AbsolutePath(probe.Path) || !SupportedProbe(d.Id, probe) || probe.Responses.IsDefaultOrEmpty ||
            probe.Responses.Any(r => r is null || r.Status is < 100 or > 599 || string.IsNullOrWhiteSpace(r.Body) ||
                r.Body.Length > 128 || r.State is not ("Healthy" or "Unhealthy" or "Degraded")) ||
            probe.Responses.DistinctBy(r => (r.Status, r.Body)).Count() != probe.Responses.Length)
            throw new InvalidDataException("Unsupported or ambiguous HTTP readiness probe.");
        if (string.IsNullOrWhiteSpace(d.Provenance.Publisher) || !d.Provenance.ReleaseUrl.IsAbsoluteUri ||
            d.Provenance.ReleaseUrl.Scheme != "https" || d.Provenance.Verification != "Unknown")
            throw new InvalidDataException("Unsupported template provenance.");
        if (d.Lifecycle != new TemplateLifecycle("KeepContainer", "SameContainer", "RetainVolume", "ReviewRetainedVolume"))
            throw new InvalidDataException("The local Docker profile requires retaining data through container removal and replacement.");
        return new(d, manifest);
    }

    private static bool Key(string value) => Regex.IsMatch(value, @"\A[a-z0-9][a-z0-9-]{0,62}\z");
    private static bool SupportedProbe(string id, TemplateProbe probe) =>
        probe is { MediaType: "text/plain", Shell: null, JsonShape: null } ||
        probe is { MediaType: "application/json", Path: "/health/ready", Shell: "default" } &&
        (id, probe.JsonShape) is ("elsa-essentials-development", null) or (WorkbenchProjection.Id, "workbench-shell-v1");
    private static bool AbsolutePath(string value) => value == "/" || value.StartsWith('/') &&
        value[1..].Split('/').All(part => part.Length > 0 && part is not ("." or "..") && part.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'));

    public bool MatchesArtifact(OciArtifact image)
    {
        var a = Definition.Artifact;
        return image.SourceId == Definition.Id && image.Registry == a.Registry && image.Repository == a.Repository && image.Reference == a.Reference &&
            image.SourceDigest == a.SourceDigest && image.Digest == a.Digest && image.Platform == a.Platform && image.Verification == Definition.Provenance.Verification;
    }

    public TemplateBinding Bind(Guid org, Guid volumeId, string storageState, TemplatePlacement? placement = null)
    {
        var db = Definition.Dependencies.EmbeddedDatabase;
        var settings = Definition.Settings;
        var recipe = settings.SetupRecipeSetting is { } key ? settings.Environment[key] : null;
        return new(Definition.Id, Definition.Version, VolumeName(org, placement?.SlotId ?? Guid.Empty), volumeId, Definition.Requirements.Volume.MountPath, storageState,
            db?.Name, db?.File, recipe, Definition.Readiness.Path, Definition.SchemaVersion, ContractDigest, placement);
    }
}

public static class DeploymentTemplates
{
    // This exact declaration reproduces reviews issued before template fingerprints existed.
    private const string OriginalOrchard = "sha256:780dfdfc37a3f02a3518d5a079d78beff3b9cf930fe9061ba0ba87bf2ec6bd30";
    private static DeploymentTemplate BuiltIn(string file)
    {
        using var stream = typeof(DeploymentTemplates).Assembly.GetManifestResourceStream("Templates." + file)
            ?? throw new InvalidDataException($"Missing template file {file}.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return DeploymentTemplate.Read(buffer.ToArray());
    }

    // Keep retired versions here while their reviews, retained deployments or journals exist.
    private static readonly ImmutableArray<DeploymentTemplate> Releases = [
        BuiltIn("orchard-core-3.0.1.json"),
        BuiltIn("elsa-essentials-development-4.0.0-preview.3221.json"),
        BuiltIn("elsa-workbench-postgresql-4.0.0-preview.907.json")
    ];
    public static readonly ImmutableArray<DeploymentTemplate> Current = [
        Releases.Single(t => t.Definition.Id == "orchard-core" && t.Definition.Version == "3.0.1"),
        Releases.Single(t => t.Definition.Id == "elsa-essentials-development" && t.Definition.Version == "4.0.0-preview.3221"),
        Releases.Single(t => t.Definition.Id == WorkbenchProjection.Id)
    ];
    public static DeploymentTemplate? ById(string id) => Current.FirstOrDefault(t => t.Definition.Id == id);
    public static DeploymentTemplate? ByVersion(string id, string version) => Releases.FirstOrDefault(t => t.Definition.Id == id && t.Definition.Version == version);
    public static bool IsReserved(string id) => Releases.Any(t => t.Definition.Id == id);
    public static bool AcceptsLegacyReview(DeploymentTemplate template) => template.ContractDigest == OriginalOrchard;

    public static DeploymentTemplate? Resolve(TemplateBinding binding)
    {
        var template = ByVersion(binding.Id, binding.Version);
        if (template is null) return null;
        if (binding.SchemaVersion == template.Definition.SchemaVersion && binding.ContractDigest == template.ContractDigest) return template;
        return binding is { SchemaVersion: null, ContractDigest: null } && AcceptsLegacyReview(template) ? template : null;
    }

    public static DeploymentTemplate? ForLaunch(Guid org, BerthLaunch launch)
    {
        if (launch.Source is not { Ticket: null, Template: { } binding } image || Resolve(binding) is not { } template ||
            !template.MatchesArtifact(image) || launch.ContainerPort != template.Definition.Settings.ContainerPort || launch.AppPath != template.Definition.Settings.AppPath ||
            binding.VolumeId == Guid.Empty || binding.StorageState is not ("New" or "Retained")) return null;
        if (binding.Placement is { } scope && (!scope.IsValid() || binding.ContractDigest is null)) return null;
        var expected = template.Bind(org, binding.VolumeId, binding.StorageState, binding.Placement);
        if (template.Definition.EnvironmentProjection is not null)
        {
            if (binding.Placement is null || !WorkbenchProjection.Matches(template, binding.EnvironmentProjection, binding.ProjectionTarget))
                return null;
            expected = expected with { EnvironmentProjection = binding.EnvironmentProjection, ProjectionTarget = binding.ProjectionTarget };
        }
        if (binding.ContractDigest is null) expected = expected with { ContractDigest = null, SchemaVersion = null };
        return expected == binding ? template : null;
    }
}

public sealed record TemplateBinding(string Id, string Version, string VolumeName, Guid VolumeId, string MountPath, string StorageState,
    string? Database, string? DatabasePath, string? Recipe, string ReadinessPath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? SchemaVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ContractDigest = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TemplatePlacement? Placement = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EnvironmentProjection? EnvironmentProjection = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ProjectionTarget? ProjectionTarget = null);
public sealed record TemplatePlacement(Guid Id, Guid EnvironmentId, int Revision, int EnvironmentRevision, string EnvironmentName, string ServiceName, string Engine)
{
    public static Guid SlotFor(Guid placement) => MonitoringContract.Identity("placement-berth", placement.ToString("D"));
    [JsonIgnore]
    public Guid SlotId => SlotFor(Id);
    public string TargetId => MonitoringContract.Identity(Engine, Id.ToString("D")).ToString("D");
    public bool IsValid() => Id != Guid.Empty && EnvironmentId != Guid.Empty && Revision > 0 && EnvironmentRevision > 0 &&
        !string.IsNullOrWhiteSpace(EnvironmentName) && !string.IsNullOrWhiteSpace(ServiceName) && Guid.TryParseExact(Engine, "D", out var engine) && engine != Guid.Empty;
}
public sealed record TemplateStorage(string State, Guid? VolumeId);
public sealed record TemplateTarget(string Platform, TemplateStorage Storage, string ContractDigest,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Engine = null);
