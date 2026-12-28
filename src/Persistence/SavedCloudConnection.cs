using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

/// <summary>
/// A connection that somebody saved through the API. It always signs in with a secret of its own. Only the configuration of the server can
/// say that Packboat uses the identity of the machine, because that one can have access to more than this organization may use.
/// </summary>
public sealed class SavedCloudConnection
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public required string Name { get; set; }
    public required string Provider { get; init; }
    /// <summary>The subscription and the resource group, in lowercase. An organization connects each of them once.</summary>
    public required string Place { get; init; }
    /// <summary>What isn't secret, with the same names as in the configuration of the server.</summary>
    public required string Settings { get; init; }
    public required string Credential { get; set; }
    public required string SavedBy { get; set; }
    public DateTime SavedUtc { get; set; }
    /// <summary>Changes with every new secret.</summary>
    public int Revision { get; set; }

    internal static void Configure(ModelBuilder model) => model.Entity<SavedCloudConnection>(entity =>
    {
        entity.ToTable("CloudConnections");
        entity.HasKey(x => x.Id);
        entity.HasIndex(x => new { x.OrganizationId, x.Place }).IsUnique();
        entity.Property(x => x.Name).HasMaxLength(100);
        entity.Property(x => x.Provider).HasMaxLength(20);
        entity.Property(x => x.Place).HasMaxLength(200);
        entity.Property(x => x.Settings).HasMaxLength(4000);
        entity.Property(x => x.Credential).HasMaxLength(4000);
        entity.Property(x => x.SavedBy).HasMaxLength(200);
        entity.Property(x => x.Revision).IsConcurrencyToken();
        entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    });
}
