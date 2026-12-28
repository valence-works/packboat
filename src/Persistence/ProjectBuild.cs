using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

/// <summary>
/// A build that a program asked for. It resolves the packages, builds the image and publishes it, without a person who confirms each step.
/// Every step is an ordinary operation of the project.
/// </summary>
public sealed class ProjectBuild
{
    public Guid OrganizationId { get; init; }
    public Guid ProjectId { get; init; }
    /// <summary>Also the ID of its first operation, which resolves the packages.</summary>
    public Guid Id { get; init; }
    /// <summary>The operation that resolved the packages of the image that this build replaces. Null for the first image.</summary>
    public Guid? BaselineId { get; init; }
    public required string RequestedBy { get; init; }
    public DateTime RequestedUtc { get; init; }
    public OperationKind Step { get; set; }
    /// <summary>The operation that carries out this step.</summary>
    public Guid OperationId { get; set; }
    /// <summary>What changed besides the packages that the program named, as a list of <see cref="DependencyChange"/>.</summary>
    public string? OtherChanges { get; set; }
    public DateTime? CompletedUtc { get; set; }
    /// <summary>The published image, with its digest.</summary>
    public string? Image { get; set; }
    public string? Error { get; set; }

    internal static void Configure(ModelBuilder model) => model.Entity<ProjectBuild>(entity =>
    {
        entity.HasKey(x => new { x.OrganizationId, x.ProjectId, x.Id });
        // Two builds at once would both start from the same image, and the last one would undo the other.
        entity.HasIndex(x => new { x.OrganizationId, x.ProjectId }).IsUnique().HasFilter("[CompletedUtc] IS NULL");
        entity.HasIndex(x => new { x.OrganizationId, x.ProjectId, x.RequestedUtc });
        entity.Property(x => x.RequestedBy).HasMaxLength(160);
        entity.Property(x => x.OperationId).IsConcurrencyToken();
        entity.Property(x => x.CompletedUtc).IsConcurrencyToken();
        entity.HasOne<Operation>().WithMany().HasForeignKey(x => new { x.OrganizationId, x.ProjectId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    });
}
