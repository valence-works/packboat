using System.Collections.Immutable;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

/// <summary>Provisions the bounded Workbench Docker target with scoped grants from its operator. The
/// adapter consumes connection and resource identities rather than owning their canonical lifecycle.</summary>
internal sealed partial class WorkbenchProjectionAuthority(IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Strict = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false
    };
    private static readonly JsonSerializerOptions FingerprintJson = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private const string QualificationLabel = "io.packboat.workbench-qualification";
    private const string EmptyStoreSql = """
        BEGIN READ ONLY;
        SELECT CASE WHEN pg_is_in_recovery() THEN 'unavailable'
          WHEN NOT EXISTS (SELECT FROM pg_namespace WHERE nspname NOT IN ('pg_catalog', 'information_schema', 'public') AND left(nspname::text, 3) <> 'pg_')
          AND NOT EXISTS (SELECT FROM pg_class WHERE relnamespace = 'public'::regnamespace)
          AND NOT EXISTS (SELECT FROM pg_proc WHERE pronamespace = 'public'::regnamespace)
          AND NOT EXISTS (SELECT FROM pg_type WHERE typnamespace = 'public'::regnamespace)
          AND NOT EXISTS (SELECT FROM pg_extension WHERE extname <> 'plpgsql')
          AND NOT EXISTS (SELECT FROM pg_largeobject_metadata)
          THEN 'empty' ELSE 'populated' END;
        COMMIT;
        """;
    private const string Feature = "CShells__Shells__default__Features__";
    private static readonly string[] HostSettings =
    [
        Feature + "WorkflowsRuntimeEntityFrameworkCore__RecoveryContinuationSigningKey",
        Feature + "WorkflowsRuntimeEntityFrameworkCore__HierarchyCursorSigningKey",
        Feature + "FoundationIdentityAspNetCoreIdentityEntityFrameworkCore__SeedAdminPassword",
        Feature + "FoundationIdentityOpenIddict__SigningKey"
    ];

    private sealed record Scope(Guid Organization, Guid Environment);
    private sealed record Access(ProjectionSecretReference Reference, string Sha256);
    private sealed record PreparedSqlite(ProjectionAuxiliarySqlite File, string ImageManifest, string ToolSha256);
    private sealed record EngineGrant(Scope Scope, Guid Placement, string Engine, int Revision, string NetworkId, bool BootstrapEmptyStores,
        Access HostSettings, PreparedSqlite? AuxiliarySqlite = null);
    private sealed record Store(Scope Scope, ProjectionConnection Identity, string Host, string ContainerId, int Port, string Database, string AccessSha256);
    private sealed record Assignment(Scope Scope, Guid? Placement, string Slot, Guid Id, int Revision, Guid ConnectionId);
    private sealed record Authority(int SchemaVersion, EngineGrant[] Targets, Store[] Stores, Assignment[] Assignments);
    private sealed record PgLogin(string Username, string Password);
    internal sealed record Inputs(ProjectionReview Review, string NetworkId, string[] Environment, byte[]? AuxiliarySqlite = null, string? Continuity = null, string[]? Databases = null);

    public async Task<ProjectionReview> ReviewAsync(Guid org, Guid slot, ProjectionReviewRequest request, CancellationToken ct) =>
        (await ResolveAsync(org, slot, request, materialize: false, ct)).Review;

    public async Task<Inputs> MaterializeAsync(Guid org, Guid slot, TemplateBinding binding, CancellationToken ct)
    {
        var request = new ProjectionReviewRequest(binding.EnvironmentProjection!.Layout, binding.Placement!);
        var resolved = await ResolveAsync(org, slot, request, materialize: true, ct);
        if (resolved.Review.Projection != binding.EnvironmentProjection || resolved.Review.Target != binding.ProjectionTarget)
            throw new InvalidOperationException("The reviewed PostgreSQL assignment or access revision changed. Review the deployment again.");
        return resolved;
    }

    // Headless qualification shares the scoped authority and empty-store guards. It has no Workbench overlay.
    internal sealed record SharedProfile(string ManifestSha256, string SettingsSha256, string Platform, string[] RequiredSettings,
        bool Split = false, string? ActiveContainer = null, string? ConnectionVariable = null,
        string? ReleaseMember = null, bool InspectExisting = false);
    private const string SecondarySlot = "secondary-persistence";

    internal Task<Inputs> ResolveSharedAsync(Guid org, TemplatePlacement placement, SharedProfile profile, bool materialize, CancellationToken ct) =>
        ResolveAsync(org, placement.SlotId, new(WorkbenchProjection.Shared, placement), materialize, ct, profile);

    private async Task<Inputs> ResolveAsync(Guid org, Guid slot, ProjectionReviewRequest request, bool materialize, CancellationToken ct,
        SharedProfile? shared = null)
    {
        var template = shared is null ? DeploymentTemplates.ById(WorkbenchProjection.Id) : null;
        if (org == Guid.Empty || request.Placement is not { } placement || !placement.IsValid() || placement.SlotId != slot ||
            !WorkbenchProjection.Supports(request.Layout) || (shared is null && template is null))
            return Missing("unsupported");
        if (configuration["Runner:WorkbenchPostgres:AuthorityFile"] is not { Length: > 0 } path || !Path.IsPathFullyQualified(path))
            return Missing("unavailable");

        try
        {
            var authority = Read<Authority>(path);
            if (authority.SchemaVersion != 1) return Missing("unsupported");
            var scope = new Scope(org, placement.EnvironmentId);
            var targets = authority.Targets.Where(x => x.Scope == scope && x.Placement == placement.Id).ToArray();
            if (targets.Length != 1) return Missing(targets.Length == 0 ? "unresolved" : "conflicting");
            var target = targets[0];
            var split = shared?.Split == true;
            var replacing = shared?.ActiveContainer is not null;
            if (shared is not null && (replacing == target.BootstrapEmptyStores || target.AuxiliarySqlite is not null ||
                replacing && (!split || !DockerId(shared.ActiveContainer))))
                return Missing("bootstrap-refused");
            if (target.Engine != placement.Engine || target.Revision <= 0 || !DockerId(target.NetworkId) ||
                !ValidAccess(target.HostSettings.Reference, target.HostSettings.Sha256))
                return Missing("refused");

            var scopeAssignments = authority.Assignments.Where(x => x.Scope == scope && (x.Placement is null || x.Placement == placement.Id)).ToArray();
            var secondSlot = split ? SecondarySlot : WorkbenchProjection.DiagnosticsSlot;
            if (scopeAssignments.Any(x => x.Slot != WorkbenchProjection.PrimarySlot &&
                (x.Slot != secondSlot || x.Placement is null || shared is not null && !split)))
                return Missing("conflicting");

            var slots = !split && request.Layout == WorkbenchProjection.Shared ? new[] { WorkbenchProjection.PrimarySlot } :
                [WorkbenchProjection.PrimarySlot, secondSlot];
            var projected = ImmutableArray.CreateBuilder<ProjectionAssignment>(slots.Length);
            var stores = new List<Store>(slots.Length);
            foreach (var name in slots)
            {
                var explicitAssignments = scopeAssignments.Where(x => x.Slot == name && x.Placement == placement.Id).ToArray();
                var applicable = explicitAssignments.Length > 0 ? explicitAssignments : scopeAssignments.Where(x => x.Slot == name && x.Placement is null).ToArray();
                if (applicable.Length != 1) return Missing(applicable.Length == 0 ? "unresolved" : "conflicting");
                var assignment = applicable[0];
                var candidates = authority.Stores.Where(x => x.Scope == scope && x.Identity.Id == assignment.ConnectionId).ToArray();
                if (candidates.Length != 1) return Missing(candidates.Length == 0 ? "refused" : "conflicting");
                var store = candidates[0];
                if (!ValidAccess(store.Identity.SecretReference, store.AccessSha256) || !DockerId(store.ContainerId) ||
                    !Token(store.Host) || !Token(store.Database) || store.Port is < 1 or > 65535)
                    return Missing("refused");
                var selection = new ProjectionSelection(assignment.Placement is null ? "environment-default" : "explicit", assignment.Id, assignment.Revision);
                projected.Add(new(name, selection, store.Identity));
                stores.Add(store);
            }

            // The qualified two-store layout uses one PostgreSQL server and two distinct database names.
            if (stores is [var primary, var diagnostics] && (primary.ContainerId != diagnostics.ContainerId ||
                primary.Host != diagnostics.Host || primary.Port != diagnostics.Port || primary.Database == diagnostics.Database))
                return Missing("conflicting");

            var projection = shared is null
                ? new EnvironmentProjection(WorkbenchProjection.Id, 1, request.Layout, template!.ContractDigest,
                    template.Definition.EnvironmentProjection!.OverlaySha256[request.Layout], projected.MoveToImmutable())
                : new EnvironmentProjection("application-requirements", 1, split ? "explicit-secondary" : request.Layout, shared.ManifestSha256,
                    shared.SettingsSha256, projected.MoveToImmutable());
            var authorityBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                target.Scope, target.Placement, target.Engine, target.Revision, target.NetworkId, target.BootstrapEmptyStores,
                HostSettings = target.HostSettings,
                target.AuxiliarySqlite,
                Stores = stores
            }, FingerprintJson);
            // The keyed fingerprint binds access integrity without exposing a verifier for the file contents.
            var authorityKey = Encoding.UTF8.GetBytes(configuration["Runner:Token"]!);
            var targetFingerprint = "sha256:" + Convert.ToHexStringLower(HMACSHA256.HashData(authorityKey, authorityBytes));
            var reviewedTarget = new ProjectionTarget(target.Revision, targetFingerprint, target.BootstrapEmptyStores, target.AuxiliarySqlite?.File);
            if (shared is null ? !WorkbenchProjection.Matches(template!, projection, reviewedTarget)
                : projection.Assignments.Where((item, index) => !WorkbenchProjection.ValidAssignment(item, slots[index])).Any())
                return Missing("refused");

            var engine = await LocalMonitoring.TargetAsync(org, ct);
            if (engine.Id != placement.Engine || engine.Platform != (shared?.Platform ?? template!.Definition.Artifact.Platform))
                return Missing("refused");
            var network = await LocalBerths.DockerAsync(["network", "inspect", "--format", "{{.Id}} {{.Driver}}{{range $id, $member := .Containers}} {{$id}}/{{$member.Name}}{{end}}", target.NetworkId], ct);
            var members = network.Out.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (!network.Success || members is not [var id, "bridge", ..] || id != target.NetworkId ||
                stores.Any(store => !members.Contains(store.ContainerId + "/" + store.Host, StringComparer.Ordinal)))
                return Missing("unavailable");
            string? continuity = null;
            if (split)
            {
                // Only the explicit secondary binding may change. Pin the physical default and host access too.
                var stable = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    scope, placement, target.NetworkId, target.HostSettings, shared!.ManifestSha256,
                    shared.SettingsSha256, Primary = stores[0], Assignment = projection.Assignments[0]
                });
                continuity = Convert.ToHexStringLower(HMACSHA256.HashData(authorityKey, stable));
            }
            // Only a runner-identified member of this release may share the bootstrap network.
            if (shared?.ReleaseMember is { } member)
            {
                if (split || replacing || shared.ConnectionVariable is null || !DockerId(member) ||
                    members.Length != 4 || !members.Skip(2).Any(x => x.StartsWith(member + "/", StringComparison.Ordinal)) ||
                    stores[0].ContainerId == member || !await IsDisposableTargetAsync(target, stores[0], ct))
                    return Missing("active-target-required");
            }
            else if (replacing)
            {
                if (members.Length != 4 || !members.Skip(2).Any(x => x.StartsWith(shared!.ActiveContainer + "/", StringComparison.Ordinal)) ||
                    stores[0].ContainerId == shared!.ActiveContainer || !await IsDisposableTargetAsync(target, stores[0], ct))
                    return Missing("active-target-required");
            }
            else if (members.Length != 3) return Missing("network-occupied");

            if (!replacing && !target.BootstrapEmptyStores && target.AuxiliarySqlite is null) return Missing("auxiliary-required");

            var directory = Path.GetDirectoryName(path)!;
            byte[]? auxiliary = null;
            if (target.AuxiliarySqlite is { } preparation)
            {
                if (preparation.ImageManifest != template!.Definition.Artifact.Digest ||
                    preparation.ToolSha256 != WorkbenchSqlitePreparation.ToolSha256 ||
                    !await IsDisposableTargetAsync(target, stores[0], ct))
                    return Missing("auxiliary-refused");
                try { auxiliary = WorkbenchSqlitePreparation.Read(directory, preparation.File); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    return Missing("auxiliary-refused");
                }
            }
            var hostPath = FileFor(directory, target.HostSettings.Reference);
            var storePaths = stores.Select(store => FileFor(directory, store.Identity.SecretReference)).ToArray();
            var hostBytes = ReadAccess(hostPath, target.HostSettings.Sha256);
            var storeBytes = stores.Select((store, index) => ReadAccess(storePaths[index], store.AccessSha256)).ToArray();
            var review = new ProjectionReview("resolved", projection, reviewedTarget);
            var databases = shared is not null ? stores.Select(store => store.Database).ToArray() : null;
            // A retained container already has its settings. Never grant a fresh launch on an occupied store.
            var existing = shared?.InspectExisting == true;
            if (existing && (materialize || shared!.ReleaseMember is null)) return Missing("refused");
            if (!materialize && !target.BootstrapEmptyStores) return new(review, target.NetworkId, [], Continuity: continuity, Databases: databases);
            var logins = storeBytes.Select(Decode<PgLogin>).ToArray();
            if (logins.Any(login => !SafeValue(login.Username) || !SafeValue(login.Password)))
                return Missing("refused");
            if (target.BootstrapEmptyStores && !await MatchesStoreStateAsync(target, stores, logins, existing, ct))
                return Missing("bootstrap-refused");
            if (!materialize) return new(review, target.NetworkId, [], Continuity: continuity, Databases: databases);

            var settings = Decode<Dictionary<string, string>>(hostBytes);
            var requiredSettings = shared?.RequiredSettings ?? HostSettings;
            if (settings.Count != requiredSettings.Length || requiredSettings.Any(name => !settings.TryGetValue(name, out var value) || !SafeValue(value)))
                return Missing("refused");
            var policy = target.BootstrapEmptyStores ? "AutoMigrate" : "Validate";
            var environment = settings.Select(x => x.Key + "=" + x.Value).ToList();
            // Release adapters own the host's variable names and migration settings.
            if (shared?.ConnectionVariable is null)
                environment.Add("Elsa__Persistence__EntityFramework__Migrate__Policy=" + policy);
            for (var index = 0; index < stores.Count; index++)
            {
                var store = stores[index];
                var login = logins[index];
                var connection = new DbConnectionStringBuilder
                {
                    ["Host"] = store.Host, ["Port"] = store.Port, ["Database"] = store.Database,
                    ["Username"] = login.Username, ["Password"] = login.Password
                };
                var variable = index == 0 ? shared?.ConnectionVariable ?? "ConnectionStrings__Shared"
                    : split ? "ConnectionStrings__Separate" : "ConnectionStrings__Diagnostics";
                environment.Add(variable + "=" + connection.ConnectionString);
            }

            return new(review, target.NetworkId, environment.ToArray(), auxiliary, continuity, databases);
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
        {
            // Access files and deserializer diagnostics may contain provider values.
            return Missing("unavailable");
        }
    }

    private static async Task<bool> IsDisposableTargetAsync(EngineGrant target, Store store, CancellationToken ct)
    {
        // The qualification grant is scoped to the labelled placement-local server and bridge.
        var marker = $"{target.Scope.Organization:D}/{target.Placement:D}";
        var bridge = await LocalBerths.DockerAsync(["network", "inspect", "--format", "{{index .Labels \"" + QualificationLabel + "\"}}", target.NetworkId], ct);
        if (!bridge.Success || bridge.Out.Trim() != marker) return false;
        var postgres = await LocalBerths.DockerAsync(["container", "inspect", "--format",
            "{{index .Config.Labels \"" + QualificationLabel + "\"}} {{len .HostConfig.PortBindings}} {{len .NetworkSettings.Networks}}",
            store.ContainerId], ct);
        return postgres.Success && postgres.Out.Trim() == marker + " 0 1";
    }

    private static async Task<bool> MatchesStoreStateAsync(EngineGrant target, List<Store> stores, PgLogin[] logins, bool existing, CancellationToken ct)
    {
        if (!await IsDisposableTargetAsync(target, stores[0], ct)) return false;
        for (var index = 0; index < stores.Count; index++)
        {
            // Run against the exact local PostgreSQL container and database. Do not mount credentials,
            // use environment fallback, or pass the connection string to the observer.
            var result = await LocalBerths.DockerAsync(["exec", stores[index].ContainerId, "psql",
                "--host=/var/run/postgresql", "--port=" + stores[index].Port.ToString(CultureInfo.InvariantCulture),
                "--username=" + logins[index].Username, "--dbname=" + stores[index].Database, "--no-password", "--no-psqlrc", "--quiet", "--no-align", "--tuples-only", "--set=ON_ERROR_STOP=1",
                "--command=" + EmptyStoreSql], ct);
            if (!result.Success || result.Out.Trim() != (existing ? "populated" : "empty")) return false;
        }
        return true;
    }

    private static Inputs Missing(string reason) => new(new(reason), "", []);
    private static bool DockerId(string? value) => value is { Length: 64 } && value.All(c => char.IsAsciiHexDigitLower(c));
    private static bool Token(string? value) => value is { Length: > 0 and <= 63 } && Regex.IsMatch(value, @"\A[a-z0-9][a-z0-9_-]*\z");
    private static bool SafeValue(string? value) => value is { Length: > 0 and <= 8192 } && !value.Any(char.IsControl);
    private static bool ValidAccess(ProjectionSecretReference? reference, string hash) =>
        reference is { Id: var id, Revision: { Length: > 0 and <= 128 } revision } && id != Guid.Empty &&
        !revision.Any(char.IsControl) && ContainerRegistryReleases.IsDigest(hash);

    private static string FileFor(string directory, ProjectionSecretReference reference) =>
        Path.Combine(directory, "access", reference.Id.ToString("N"), WorkbenchProjection.Sha256(Encoding.UTF8.GetBytes(reference.Revision))[7..] + ".json");

    private static bool RegularPrivateFile(string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length is < 1 or > 262144 || file.LinkTarget is not null) return false;
        return OperatingSystem.IsWindows() || (File.GetUnixFileMode(path) &
            (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute |
             UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute)) == 0;
    }

    private static T Read<T>(string file) => Decode<T>(File.ReadAllBytes(file));

    private static byte[] ReadAccess(string file, string sha256)
    {
        if (!RegularPrivateFile(file)) throw new InvalidDataException("The approved access revision is unavailable.");
        var bytes = File.ReadAllBytes(file);
        if (WorkbenchProjection.Sha256(bytes) != sha256) throw new InvalidDataException("The approved access revision changed.");
        return bytes;
    }

    private static T Decode<T>(byte[] bytes) =>
        JsonSerializer.Deserialize<T>(bytes, Strict) ?? throw new InvalidDataException("An approved projection file is unavailable.");
}
