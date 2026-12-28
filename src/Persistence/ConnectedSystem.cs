using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

public interface ISystemIdentity
{
    Guid OrganizationId { get; set; }
    Guid Id { get; set; }
    string Name { get; set; }
    string NameKey { get; set; }
    int Revision { get; set; }
    DateTime UpdatedUtc { get; set; }
}

public sealed class LogicalService : ISystemIdentity
{
    public Guid OrganizationId { get; set; }
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public string NameKey { get; set; } = "";
    public int Revision { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class ServiceEnvironment : ISystemIdentity
{
    public Guid OrganizationId { get; set; }
    public Guid Id { get; set; }
    public string? ExecutionTargetId { get; set; }
    public string Name { get; set; } = "";
    public string NameKey { get; set; } = "";
    public int Revision { get; set; }
    public DateTime UpdatedUtc { get; set; }
}

public sealed class ServicePlacement
{
    public Guid OrganizationId { get; init; }
    public Guid Id { get; init; }
    public Guid ServiceId { get; init; }
    public Guid EnvironmentId { get; init; }
    public Guid? ProjectId { get; set; }
    public Guid? LocalLaunchId { get; set; }
    public Guid? MonitoringExecutionId { get; set; }
    public Guid? HostedDeploymentId { get; set; }
    public int Revision { get; set; }
    public DateTime UpdatedUtc { get; set; }
    public bool Detached { get; set; }
}

public sealed class ConnectedServiceRun
{
    public Guid OrganizationId { get; init; }
    public Guid RunId { get; init; }
    public DateTime CompletedUtc { get; init; }
    public string Platform { get; init; } = "";
    public string Observation { get; init; } = "";
}

internal static class ConnectedSystemModel
{
    public static void Configure(ModelBuilder model, bool sqlServer)
    {
        Identity<LogicalService>(model, sqlServer);
        Identity<ServiceEnvironment>(model, sqlServer);
        var run = model.Entity<ConnectedServiceRun>();
        run.HasKey(x => new { x.OrganizationId, x.RunId });
        run.HasIndex(x => new { x.OrganizationId, x.CompletedUtc, x.RunId });
        run.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        run.Property(x => x.Platform).HasMaxLength(11);
        run.Property(x => x.Observation).HasMaxLength(4096);
        run.Property(x => x.CompletedUtc).HasConversion(value => value, value => DateTime.SpecifyKind(value, DateTimeKind.Utc));

        var placement = model.Entity<ServicePlacement>();
        placement.HasKey(x => new { x.OrganizationId, x.Id });
        placement.HasIndex(x => new { x.OrganizationId, x.ServiceId, x.EnvironmentId }).IsUnique().HasFilter("[Detached] = 0");
        placement.Property(x => x.Revision).IsConcurrencyToken();
        placement.HasOne<MonitoringExecution>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.MonitoringExecutionId }).OnDelete(DeleteBehavior.Restrict);
        placement.HasOne<LogicalService>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.ServiceId }).OnDelete(DeleteBehavior.Restrict);
        placement.HasOne<ServiceEnvironment>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.EnvironmentId }).OnDelete(DeleteBehavior.Restrict);
        placement.HasOne<ImageProject>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.ProjectId }).OnDelete(DeleteBehavior.Restrict);
        placement.HasOne<CloudOperation>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.HostedDeploymentId })
            .HasPrincipalKey(x => new { x.OrganizationId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }

    private static void Identity<T>(ModelBuilder model, bool sqlServer) where T : class, ISystemIdentity
    {
        var entity = model.Entity<T>();
        entity.HasKey(x => new { x.OrganizationId, x.Id });
        entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        entity.Property(x => x.Name).HasMaxLength(120);
        var key = entity.Property(x => x.NameKey).HasMaxLength(120);
        if (sqlServer) key.UseCollation(PortalDb.Exact);
        entity.HasIndex(x => new { x.OrganizationId, x.NameKey }).IsUnique();
        entity.Property(x => x.Revision).IsConcurrencyToken();
    }
}
