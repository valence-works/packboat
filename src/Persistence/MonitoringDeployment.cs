using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

public sealed record ExecutionTarget(string Provider, string Id, string Platform);
public sealed record LocalApplication(ExecutionTarget Target, BerthRun? Run, string[] Endpoints);
public sealed record ReviewedEndpoint(Guid Slot, Guid Launch, string RuntimeRevision, string Digest, int Port, string Path);
public sealed record ComponentRelease(string Id, string Version, string Fingerprint, string Image);
public sealed record MonitoringAction(string Id, string Intent, string Title, string[] DependsOn);
public sealed record KumaCheck(string Name, string Description, string Url, string Method, int IntervalSeconds, int Redirects, int Retries, string StatusCodes);
public sealed record MonitoringSecretReference(Guid OrganizationId, Guid SecretId);
public sealed record MonitoringPlan(int Version, Guid Organization, Guid Environment, int EnvironmentRevision, Guid Application,
    string ApplicationName, string EnvironmentName, int PlacementRevision, int ServiceRevision, Guid? Project, int? ProjectRevision, ExecutionTarget Target,
    ReviewedEndpoint Endpoint, ComponentRelease Template, Guid Monitor, string Retention, MonitoringAction[] Actions,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? ReconnectionPolicy = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] KumaCheck? DashboardCheck = null)
{
    // This release supports anonymous HTTP only.
    public MonitoringSecretReference[] SecretReferences => [];
}
public sealed record ActionObservation(string State, string? ProviderId = null, string? Detail = null);
public sealed record BoundEndpointObservation(string State, DateTimeOffset? ObservedAt = null, int? HttpStatus = null,
    string? MonitorReceipt = null, string? RelayReceipt = null);
public sealed record AvailabilityObservation(string State, DateTimeOffset? ObservedAt, int? HttpStatus, string? Connection = null, string? ProviderId = null);

public sealed record RelayConnectionObservation(string State, string? RelayId = null, string? NetworkReceipt = null, DateTime? ReconnectedUtc = null);

public static class MonitoringContract
{
    public const string KumaId = "uptime-kuma";
    public const string HistoryId = "http-history";
    public const string BindingHistoryVersion = "2.0.0";
    public static readonly TimeSpan BindingSampleLifetime = TimeSpan.FromSeconds(45);
    public static KumaCheck KumaSettings(Guid monitor) =>
        new("Packboat " + monitor.ToString("N")[..12], "Packboat deployment " + monitor.ToString("D"),
            "http://127.0.0.1:9081/probe", "GET", 20, 0, 0, "200-299");

    public const string SameInstanceReconnect = "ReconnectOwnedRelayAfterSameApplicationRestart";
    static byte[] Resource(string name)
    {
        using var source = typeof(MonitoringContract).Assembly.GetManifestResourceStream("Monitoring." + name)
            ?? throw new InvalidDataException("Missing monitoring release resource.");
        using var buffer = new MemoryStream();
        source.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static readonly byte[] Manifest = Resource("http-history-v1.json");
    private static readonly byte[] BindingHistoryManifest = Resource("http-history-v2.json");
    private static readonly byte[] KumaManifest = Resource("uptime-kuma-v1.json");
    public static readonly string KumaBridge = Encoding.UTF8.GetString(Resource("http-binding.py"));
    public static readonly string KumaObservation = Encoding.UTF8.GetString(Resource("kuma-observation.cjs"));
    public static readonly string Relay = Encoding.UTF8.GetString(Resource("endpoint-relay.py"));
    public static readonly string Monitor = Encoding.UTF8.GetString(Resource("http-history.py"));
    public static readonly string BindingRelay = Encoding.UTF8.GetString(Resource("endpoint-relay-v2.py"));
    public static readonly string BindingMonitor = Encoding.UTF8.GetString(Resource("http-history-v2.py"));

    public static bool HasBindingSamples(ComponentRelease release) => release.Id == HistoryId && release.Version == BindingHistoryVersion;
    public static string Fingerprint<T>(T value) => "sha256:" + Convert.ToHexStringLower(
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, PortalJson.Options)));
    public static Guid Identity(params string[] parts) => new(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(parts)).AsSpan(0, 16));

    public static Guid MonitorIdentity(int version, Guid organization, Guid environment, Guid application, ComponentRelease release, ReviewedEndpoint endpoint)
    {
        string[] scope = [organization.ToString(), environment.ToString(), application.ToString(), endpoint.Path, release.Id];
        if (version == 1) return Identity(scope);
        string[] instance = [.. scope, endpoint.Launch.ToString(), endpoint.RuntimeRevision];
        return HasBindingSamples(release) ? Identity([.. instance, release.Version]) : Identity(instance);
    }

    public static ComponentRelease? Release(string platform, string id = HistoryId, string? version = null)
    {
        if (id is not (HistoryId or KumaId)) return null;
        var bound = id == HistoryId && (version == null || version == BindingHistoryVersion);
        var manifest = id == KumaId ? KumaManifest : bound ? BindingHistoryManifest : Manifest;
        using var json = JsonDocument.Parse(manifest);
        var root = json.RootElement;
        var releaseVersion = root.GetProperty("version").GetString()!;
        if (version != null && version != releaseVersion) return null;
        if (!root.GetProperty("images").TryGetProperty(platform, out var image)) return null;
        var fingerprint = id == KumaId
            ? Fingerprint(new { Manifest = Convert.ToBase64String(manifest), Relay, KumaBridge, KumaObservation, HelperImage = Release(platform, HistoryId, "1.0.0")!.Image, Settings = KumaSettings(Guid.Empty), Actions = Actions(id) })
            : bound ? Fingerprint(new { Manifest = Convert.ToBase64String(manifest), BindingRelay, BindingMonitor })
            : Fingerprint(new { Manifest = Convert.ToBase64String(manifest), Relay, Monitor });
        return new(root.GetProperty("id").GetString()!, releaseVersion,
            fingerprint, root.GetProperty("artifact").GetString() + "@" + image.GetString());
    }

    public static IQueryable<Guid> CurrentPlacement(PortalDb db, MonitoringPlan plan) =>
        from placement in db.ServicePlacements
            join env in db.ServiceEnvironments on new { placement.OrganizationId, Id = placement.EnvironmentId } equals new { env.OrganizationId, env.Id }
            join service in db.LogicalServices on new { placement.OrganizationId, Id = placement.ServiceId } equals new { service.OrganizationId, service.Id }
            where placement.OrganizationId == plan.Organization && placement.Id == plan.Application && !placement.Detached &&
                placement.Revision == plan.PlacementRevision && placement.LocalLaunchId == plan.Endpoint.Launch && placement.ProjectId == plan.Project &&
                service.Revision == plan.ServiceRevision && env.Id == plan.Environment && env.Revision == plan.EnvironmentRevision &&
                env.ExecutionTargetId == plan.Target.Id && (plan.Project == null || db.Projects.Any(project => project.Id == plan.Project &&
                    project.OrganizationId == plan.Organization && project.Revision == plan.ProjectRevision))
            select placement.Id;

    public static IQueryable<Membership> Approvers(PortalDb db, MonitoringPlan plan, Guid owner)
    {
        var placement = CurrentPlacement(db, plan);
        return db.Memberships.Allowed(Permission.InfrastructureManage).Where(m => m.OrganizationId == plan.Organization && m.Id == owner && placement.Any());
    }

    public static IQueryable<Membership> AuthorizedOwners(PortalDb db, MonitoringPlan plan, MonitoringExecution execution) =>
        Approvers(db, plan, execution.RequestedBy).Where(m => m.OwnerGeneration == execution.ApprovedOwnerGeneration);

    public static bool StaticPath(string? path) => path is { Length: > 0 and <= 240 } && path[0] == '/' && !path.Contains("//") &&
        path.Split('/').All(s => s is not ("." or "..") && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '~'));

    public static MonitoringAction[] Actions(string component = HistoryId) => component == KumaId ? [
        new("application", "Reuse", "Verify the existing application", []),
        new("history", "Create", "Create retained Kuma history", []),
        new("binding", "Create", "Create a private endpoint connection", []),
        new("monitor", "Create", "Start Uptime Kuma", ["history"]),
        new("bridge", "Create", "Open the scoped check URL in Kuma", ["monitor", "binding"]),
        new("connect", "Connect", "Connect the selected HTTP endpoint", ["application", "bridge", "binding", "monitor"]),
        new("check", "Verify", "Verify the check saved in Kuma", ["monitor", "bridge", "connect"])
    ] : [
        new("application", "Reuse", "Verify the existing application", []),
        new("history", "Create", "Create retained monitoring storage", []),
        new("binding", "Create", "Create a private endpoint connection", []),
        new("monitor", "Create", "Start the availability monitor", ["history", "binding"]),
        new("connect", "Connect", "Connect the selected HTTP endpoint", ["application", "binding", "monitor"])
    ];
}

public sealed class MonitoringExecution
{
    public Guid OrganizationId { get; init; }
    public Guid Id { get; init; }
    public Guid EnvironmentId { get; init; }
    public Guid ApplicationId { get; init; }
    public Guid RequestedBy { get; set; }
    public required string Plan { get; init; }
    public required string Fingerprint { get; init; }
    public string Status { get; set; } = "Reviewed";
    public string? Detail { get; set; }
    public DateTime ReviewedUtc { get; init; }
    public DateTime? ApprovedUtc { get; set; }
    public int? ApprovedOwnerGeneration { get; set; }
    public DateTime? ReapprovedUtc { get; set; }
    public DateTime? NextConnectionCheckUtc { get; set; }
    public string? ConnectionState { get; set; }
    public Guid? Lease { get; set; }
    public DateTime? LeaseUntilUtc { get; set; }
    public int Revision { get; set; }
    public List<MonitoringStep> Steps { get; } = [];
}

public sealed class MonitoringStep
{
    public Guid OrganizationId { get; init; }
    public Guid ExecutionId { get; init; }
    public required string ActionId { get; init; }
    public string State { get; set; } = "Pending";
    public string? ProviderId { get; set; }
    public string? Detail { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public int Attempts { get; set; }
}

public sealed class RelayReconnection
{
    public Guid OrganizationId { get; init; }
    public Guid ExecutionId { get; init; }
    public required string NetworkReceipt { get; init; }
    public required string RelayId { get; init; }
    public DateTime ReconnectedUtc { get; init; }
}

internal static class MonitoringModel
{
    public static void Configure(ModelBuilder model)
    {
        var execution = model.Entity<MonitoringExecution>();
        execution.HasKey(e => new { e.OrganizationId, e.Id });
        execution.HasOne<ServicePlacement>().WithMany().HasForeignKey(e => new { e.OrganizationId, Id = e.ApplicationId }).OnDelete(DeleteBehavior.Restrict);
        execution.HasOne<ServiceEnvironment>().WithMany().HasForeignKey(e => new { e.OrganizationId, Id = e.EnvironmentId }).OnDelete(DeleteBehavior.Restrict);
        execution.Property(e => e.Revision).IsConcurrencyToken();
        execution.Property(e => e.Status).HasMaxLength(32);
        execution.Property(e => e.Fingerprint).HasMaxLength(71);
        execution.HasIndex(e => new { e.Status, e.LeaseUntilUtc });
        execution.HasIndex(e => e.NextConnectionCheckUtc);
        execution.Property(e => e.ConnectionState).HasMaxLength(32);
        var reconnection = model.Entity<RelayReconnection>();
        reconnection.HasKey(r => new { r.OrganizationId, r.ExecutionId, r.NetworkReceipt });
        reconnection.Property(r => r.NetworkReceipt).HasMaxLength(71);
        reconnection.Property(r => r.RelayId).HasMaxLength(128);
        reconnection.HasOne<MonitoringExecution>().WithMany().HasForeignKey(r => new { r.OrganizationId, r.ExecutionId });
        var step = model.Entity<MonitoringStep>();
        step.HasKey(e => new { e.OrganizationId, e.ExecutionId, e.ActionId });
        step.Property(e => e.ActionId).HasMaxLength(20);
        step.Property(e => e.State).HasMaxLength(32);
        step.Property(e => e.ProviderId).HasMaxLength(250);
        step.HasOne<MonitoringExecution>().WithMany(e => e.Steps).HasForeignKey(e => new { e.OrganizationId, e.ExecutionId });
    }
}
