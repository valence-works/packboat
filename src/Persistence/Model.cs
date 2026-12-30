using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Nuplane.Portal.Persistence;

public sealed class Organization
{
    public Guid Id { get; init; }
    public required string Slug { get; init; }
    public required string Name { get; init; }
    public int AccessRevision { get; set; }
}

public sealed class Membership
{
    public int OwnerGeneration { get; set; }
    public Guid OrganizationId { get; init; }
    public required string Issuer { get; init; }
    public required string Subject { get; init; }
    public Guid Id { get; init; } = Guid.NewGuid();
    public string? DisplayName { get; set; }
    public string? Email { get; set; }
    public string[] Roles { get; internal set; } = [];
    /// <summary>The groups at the provider that gave them a role, the last time that they signed in.</summary>
    public string[] Groups { get; internal set; } = [];
    /// <summary>What the roles allow. <see cref="Rights"/> keeps it up to date.</summary>
    public string[] Permissions { get; internal set; } = [];
    public int Revision { get; set; }
}

/// <summary>Everyone who signed in as this person before this moment has to sign in again.</summary>
public sealed class EndedSession
{
    public required string Subject { get; init; }
    public DateTime EndedUtc { get; set; }
}

public sealed class OrganizationInvitation
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public required string Email { get; init; }
    public required string TokenHash { get; init; }
    public required string[] Roles { get; init; }
    public bool IsFirstOwner { get; init; }
    /// <summary>The registration at a provider that it doesn't work with, because a member needs it for the next one.</summary>
    public string? NotForRegistration { get; init; }
    public required string InvitedByIssuer { get; init; }
    public required string InvitedBySubject { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime ExpiresUtc { get; init; }
    public DateTime? EmailSentUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }
    public DateTime? RedeemedUtc { get; set; }
    public string? RedeemedByIssuer { get; set; }
    public string? RedeemedBySubject { get; set; }
}

public sealed class ImageProject
{
    public Guid OrganizationId { get; init; }
    public Guid Id { get; init; }
    public required string Name { get; set; }
    public required string BaseImage { get; set; }
    public Guid? ProfilePlanId { get; set; }
    public required string ShellSettings { get; set; }
    public Guid? BaseImageId { get; set; }
    public Guid? FeedId { get; set; }
    public Guid? RegistryId { get; set; }
    public string? Repository { get; set; }
    public int Revision { get; set; }
    public bool UsesLegacyBaseImage => BaseImageId is null && BaseImage.Length > 0;
}

public sealed class ProjectMaintainer
{
    public Guid OrganizationId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid MemberId { get; init; }
}

public sealed class ProjectPackageWatch
{
    public Guid OrganizationId { get; init; }
    public Guid ProjectId { get; init; }
    public bool Enabled { get; set; }
    public required string PackageId { get; set; }
    public required string VersionRange { get; set; }
    public bool IncludePrerelease { get; set; }
    public int Revision { get; set; }
}

public sealed class StablePromotion
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid PublicationId { get; init; }
    public Guid? RegistryId { get; init; }
    public required string Destination { get; init; }
    public string? PreviousDigest { get; init; }
    public required string Digest { get; init; }
    public Guid ActorId { get; init; }
    public required string ActorName { get; init; }
    public DateTime RequestedUtc { get; init; }
    public DateTime? WriteStartedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public string? Error { get; set; }
}

public enum ResourceKind { BaseImage, Feed, Registry }

public sealed class WorkspaceResource
{
    public Guid OrganizationId { get; init; }
    public Guid Id { get; init; }
    public ResourceKind Kind { get; init; }
    public required string Name { get; init; }
    public required string NameKey { get; init; }
    public required string Address { get; init; }
    public string? Credential { get; init; }
    public Guid? CloudConnectionId { get; init; }
}

public sealed class PackageVersion
{
    public Guid OrganizationId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid Id { get; init; }
    public required string PackageId { get; init; }
    public required string Version { get; init; }
    public required string Sha512 { get; init; }
    public string? SourceFeed { get; init; }
    public string? Title { get; set; }
    public string? Description { get; set; }
}

public enum OperationKind { Plan, Build, Publish }
public enum OperationStatus { Queued, Submitted, Succeeded, Failed, Running }
public enum ExecutionStage { ResolvingPackages, BuildingImage, VerifyingImage, SavingImage, PublishingImage }

public sealed class Operation
{
    public Guid OrganizationId { get; init; }
    public Guid ProjectId { get; init; }
    public Guid Id { get; init; }
    public Guid PackageId { get; init; }
    public Guid? ParentId { get; init; }
    public OperationKind Kind { get; init; }
    public OperationStatus Status { get; set; }
    public ExecutionStage? Stage { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public string? ExternalExecutionId { get; set; }
    public required string InputJson { get; init; }
    public string? ResultJson { get; set; }
    public string? Error { get; set; }
    public Guid? AutomaticBaselineId { get; init; }
    public string? AutomaticPlanKey { get; init; }
    public DateTime CreatedUtc { get; init; } = DateTime.UtcNow;
}

public abstract class PortalDb(DbContextOptions options) : DbContext(options)
{
    /// <summary>Lets SQL Server compare text exactly, as SQLite and .NET do. Otherwise it ignores capitals.</summary>
    internal const string Exact = "Latin1_General_100_BIN2";

    public DbSet<ApplicationVersion> ApplicationVersions => Set<ApplicationVersion>();
    public DbSet<ApplicationTemplate> ApplicationTemplates => Set<ApplicationTemplate>();
    public DbSet<ApplicationSettingsVersion> ApplicationSettings => Set<ApplicationSettingsVersion>();
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<OrganizationRole> Roles => Set<OrganizationRole>();
    public DbSet<GroupRoles> GroupRoles => Set<GroupRoles>();
    public DbSet<ApiKey> ApiKeys => Set<ApiKey>();
    public DbSet<ShortName> ShortNames => Set<ShortName>();
    public DbSet<SavedCloudConnection> CloudConnections => Set<SavedCloudConnection>();
    public DbSet<ProjectBuild> ProjectBuilds => Set<ProjectBuild>();
    public DbSet<EndedSession> EndedSessions => Set<EndedSession>();
    public DbSet<OrganizationInvitation> Invitations => Set<OrganizationInvitation>();
    public DbSet<ImageProject> Projects => Set<ImageProject>();
    public DbSet<ProjectMaintainer> ProjectMaintainers => Set<ProjectMaintainer>();
    public DbSet<ProjectPackageWatch> PackageWatches => Set<ProjectPackageWatch>();
    public DbSet<LogicalService> LogicalServices => Set<LogicalService>();
    public DbSet<ServiceEnvironment> ServiceEnvironments => Set<ServiceEnvironment>();
    public DbSet<MonitoringExecution> MonitoringExecutions => Set<MonitoringExecution>();
    public DbSet<ConnectedServiceRun> ConnectedServiceRuns => Set<ConnectedServiceRun>();
    public DbSet<ServicePlacement> ServicePlacements => Set<ServicePlacement>();
    public DbSet<HostedResourceRegistration> HostedResourceRegistrations => Set<HostedResourceRegistration>();
    public DbSet<CloudOperation> CloudOperations => Set<CloudOperation>();
    public DbSet<ApplicationOutput> ApplicationOutputs => Set<ApplicationOutput>();
    public DbSet<ApplicationHealth> ApplicationHealth => Set<ApplicationHealth>();
    public DbSet<ApplicationHealthPeriod> ApplicationHealthPeriods => Set<ApplicationHealthPeriod>();
    public DbSet<ApplicationMail> ApplicationMails => Set<ApplicationMail>();
    public DbSet<StablePromotion> StablePromotions => Set<StablePromotion>();
    public DbSet<WorkspaceResource> Resources => Set<WorkspaceResource>();
    public DbSet<PackageVersion> Packages => Set<PackageVersion>();
    public DbSet<Operation> Operations => Set<Operation>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<ApplicationVersion>(entity =>
        {
            entity.HasKey(x => new { x.OrganizationId, x.DefinitionId, x.Version });
            entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId);
            entity.Property(x => x.Name).HasMaxLength(80);
        });
        model.Entity<ApplicationSettingsVersion>(entity =>
        {
            entity.HasKey(x => new { x.OrganizationId, x.DefinitionId, x.EnvironmentId, x.Version });
            entity.HasOne<ServiceEnvironment>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.EnvironmentId })
                .OnDelete(DeleteBehavior.Restrict);
        });
        MonitoringModel.Configure(model);
        ConnectedSystemModel.Configure(model, Database.IsSqlServer());
        ApiKey.Configure(model);
        OrganizationRole.Configure(model, Database.IsSqlServer());
        Persistence.GroupRoles.Configure(model, Database.IsSqlServer());
        ShortName.Configure(model);
        ApplicationTemplate.Configure(model, Database.IsSqlServer());
        SavedCloudConnection.Configure(model);
        ProjectBuild.Configure(model);
        model.Entity<Organization>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.Slug).IsUnique();
            entity.Property(x => x.Slug).HasMaxLength(80);
            entity.Property(x => x.Name).HasMaxLength(160);
        });
        model.Entity<Membership>(entity =>
        {
            entity.HasKey(x => new { x.OrganizationId, x.Issuer, x.Subject });
            entity.Property(x => x.Issuer).HasMaxLength(250);
            entity.Property(x => x.Subject).HasMaxLength(120);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.DisplayName).HasMaxLength(160);
            entity.Property(x => x.Email).HasMaxLength(254);
            entity.Property(x => x.Revision).IsConcurrencyToken();
            if (Database.IsSqlServer())
            {
                entity.Property(x => x.Issuer).UseCollation(Exact);
                entity.Property(x => x.Subject).UseCollation(Exact);
            }
            entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<OrganizationInvitation>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.TokenHash).IsUnique();
            entity.Property(x => x.TokenHash).HasMaxLength(64).IsUnicode(false);
            entity.Property(x => x.Email).HasMaxLength(254);
            entity.Property(x => x.InvitedByIssuer).HasMaxLength(250);
            entity.Property(x => x.InvitedBySubject).HasMaxLength(120);
            entity.Property(x => x.RedeemedByIssuer).HasMaxLength(250);
            entity.Property(x => x.RedeemedBySubject).HasMaxLength(120);
            entity.Property(x => x.RevokedUtc).IsConcurrencyToken();
            entity.Property(x => x.RedeemedUtc).IsConcurrencyToken();
            entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ImageProject>(entity =>
        {
            entity.HasKey(x => new { x.OrganizationId, x.Id });
            entity.Property(x => x.Name).HasMaxLength(120);
            entity.Property(x => x.Repository).HasMaxLength(200);
            entity.Property(x => x.ProfilePlanId).IsConcurrencyToken();
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkspaceResource>().WithMany().HasForeignKey(x => new { x.OrganizationId, Id = x.BaseImageId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkspaceResource>().WithMany().HasForeignKey(x => new { x.OrganizationId, Id = x.FeedId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<WorkspaceResource>().WithMany().HasForeignKey(x => new { x.OrganizationId, Id = x.RegistryId })
                .OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<WorkspaceResource>(entity =>
        {
            entity.HasKey(x => new { x.OrganizationId, x.Id });
            entity.HasIndex(x => new { x.OrganizationId, x.Kind, x.NameKey }).IsUnique();
            entity.Property(x => x.Name).HasMaxLength(100);
            entity.Property(x => x.NameKey).HasMaxLength(100);
            entity.Property(x => x.Address).HasMaxLength(512);
            entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<PackageVersion>(entity =>
        {
            entity.HasKey(x => new { x.OrganizationId, x.ProjectId, x.Id });
            entity.Property(x => x.PackageId).HasMaxLength(100);
            entity.Property(x => x.Version).HasMaxLength(100);
            entity.Property(x => x.SourceFeed).HasMaxLength(512);
            entity.HasIndex(x => new { x.OrganizationId, x.ProjectId, x.PackageId, x.Version }).IsUnique();
            entity.HasOne<ImageProject>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.ProjectId })
                .OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<Operation>(entity =>
        {
            entity.Property(x => x.AutomaticPlanKey).HasMaxLength(64).IsUnicode(false);
            entity.HasIndex(x => x.AutomaticPlanKey).IsUnique().HasFilter("[AutomaticPlanKey] IS NOT NULL");
            entity.HasKey(x => new { x.OrganizationId, x.ProjectId, x.Id });
            entity.HasOne<PackageVersion>().WithMany()
                .HasForeignKey(x => new { x.OrganizationId, x.ProjectId, Id = x.PackageId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Operation>().WithMany()
                .HasForeignKey(x => new { x.OrganizationId, x.ProjectId, Id = x.ParentId })
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasIndex(x => new { x.OrganizationId, x.ProjectId, x.Kind, x.ParentId }).IsUnique();
            entity.HasIndex(x => new { x.Status, x.CreatedUtc });
            entity.HasIndex(x => new { x.OrganizationId, x.ProjectId, x.Status, x.CreatedUtc });
        });
        model.Entity<EndedSession>(entity =>
        {
            entity.HasKey(x => x.Subject);
            entity.Property(x => x.Subject).HasMaxLength(200);
        });
        model.Entity<ProjectPackageWatch>(entity =>
        {
            entity.HasKey(x => new { x.OrganizationId, x.ProjectId });
            entity.Property(x => x.PackageId).HasMaxLength(100);
            entity.Property(x => x.VersionRange).HasMaxLength(240);
            entity.Property(x => x.Revision).IsConcurrencyToken();
            entity.HasOne<ImageProject>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.ProjectId })
                .OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<ProjectMaintainer>(entity =>
        {
            entity.HasKey(x => new { x.OrganizationId, x.ProjectId, x.MemberId });
            entity.HasOne<ImageProject>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.ProjectId })
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne<Membership>().WithMany().HasForeignKey(x => new { x.OrganizationId, Id = x.MemberId })
                .HasPrincipalKey(x => new { x.OrganizationId, x.Id }).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<HostedResourceRegistration>(entity =>
        {
            entity.HasKey(x => new { x.OrganizationId, x.Id });
            entity.HasIndex(x => new { x.OrganizationId, x.Provider, x.ConnectionId, x.ResourceId }).IsUnique();
            entity.Property(x => x.Provider).HasMaxLength(40).IsUnicode(false);
            entity.Property(x => x.ResourceId).HasMaxLength(320).IsUnicode(false)
                .UseCollation(Database.IsSqlServer() ? "Latin1_General_100_CI_AS" : "NOCASE");
            entity.Property(x => x.ObservedVersion).HasMaxLength(128).IsUnicode(false);
            entity.Property(x => x.ScopeHash).HasMaxLength(64).IsUnicode(false);
            entity.Property(x => x.Actor).HasMaxLength(254);
            entity.HasOne<ImageProject>().WithMany().HasForeignKey(x => new { x.OrganizationId, Id = x.FromProjectId })
                .OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<CloudOperation>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.ActiveTarget).IsUnique().HasFilter("[ActiveTarget] IS NOT NULL");
            entity.HasIndex(x => new { x.OrganizationId, x.Kind, x.RequestedUtc });
            // What an application does now follows from its newest rows, and somebody asks for that all the time.
            entity.HasIndex(x => new { x.OrganizationId, x.Target, x.RequestedUtc });
            entity.HasIndex(x => new { x.Status, x.LeaseUntilUtc, x.RequestedUtc });
            entity.Property(x => x.ActiveTarget).HasMaxLength(320).IsUnicode(false);
            entity.Property(x => x.Target).HasMaxLength(320).IsUnicode(false);
            entity.Property(x => x.ScopeHash).HasMaxLength(64).IsUnicode(false);
            entity.Property(x => x.Actor).HasMaxLength(254);
            entity.Property(x => x.Error).HasMaxLength(300);
            entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ApplicationOutput>(entity =>
        {
            entity.HasKey(x => new { x.OperationId, x.Service });
            entity.Property(x => x.Service).HasMaxLength(100);
            entity.HasOne<CloudOperation>().WithMany().HasForeignKey(x => x.OperationId).OnDelete(DeleteBehavior.Cascade);
        });
        model.Entity<ApplicationHealth>(entity =>
        {
            entity.HasKey(x => x.Target);
            entity.Property(x => x.Target).HasMaxLength(320).IsUnicode(false);
            entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ApplicationHealthPeriod>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => new { x.Target, x.SinceUtc });
            entity.HasIndex(x => x.UntilUtc);
            entity.Property(x => x.Target).HasMaxLength(320).IsUnicode(false);
            entity.Property(x => x.Service).HasMaxLength(100);
            entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<ApplicationMail>(entity =>
        {
            entity.HasKey(x => x.Target);
            entity.Ignore(x => x.Rule);
            entity.Property(x => x.Target).HasMaxLength(320).IsUnicode(false);
            entity.Property(x => x.Name).HasMaxLength(60).IsUnicode(false);
            entity.Property(x => x.Email).HasMaxLength(254);
            entity.Property(x => x.Actor).HasMaxLength(200);
            entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
        });
        model.Entity<StablePromotion>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.Destination).IsUnique().HasFilter("[CompletedUtc] IS NULL");
            entity.HasIndex(x => new { x.OrganizationId, x.ProjectId, x.Destination, x.RequestedUtc });
            entity.HasIndex(x => new { x.CompletedUtc, x.RequestedUtc });
            entity.Property(x => x.Destination).HasMaxLength(300).IsUnicode(false);
            entity.Property(x => x.PreviousDigest).HasMaxLength(71).IsUnicode(false);
            entity.Property(x => x.Digest).HasMaxLength(71).IsUnicode(false);
            entity.Property(x => x.ActorName).HasMaxLength(254);
            entity.Property(x => x.Error).HasMaxLength(300);
            entity.HasOne<Operation>().WithMany()
                .HasForeignKey(x => new { x.OrganizationId, x.ProjectId, Id = x.PublicationId })
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}

public sealed class SqlitePortalDb(DbContextOptions<SqlitePortalDb> options) : PortalDb(options);
public sealed class SqlServerPortalDb(DbContextOptions<SqlServerPortalDb> options) : PortalDb(options);

public sealed class SqliteDesignFactory : IDesignTimeDbContextFactory<SqlitePortalDb>
{
    public SqlitePortalDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqlitePortalDb>().UseSqlite("Data Source=portal-design.db").Options);
}

public sealed class SqlServerDesignFactory : IDesignTimeDbContextFactory<SqlServerPortalDb>
{
    public SqlServerPortalDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SqlServerPortalDb>()
            .UseSqlServer("Server=localhost;Database=PortalDesign;Integrated Security=true").Options);
}
