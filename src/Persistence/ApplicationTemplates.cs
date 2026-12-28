using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

/// <summary>A template that an organization made or uploaded. What it contains is in the file and nowhere else.</summary>
public sealed class ApplicationTemplate
{
    public Guid OrganizationId { get; init; }
    /// <summary>The short name. It stays the same when the title in the file changes.</summary>
    public required string Name { get; init; }
    /// <summary>The application file with its description, as somebody sent it. Null after somebody removed the template.</summary>
    public string? File { get; set; }
    /// <summary>Goes up with every change, also after a removal, so nobody replaces what somebody else just changed.</summary>
    public int Version { get; set; }
    public DateTime SavedUtc { get; set; }

    internal static void Configure(ModelBuilder model, bool sqlServer) => model.Entity<ApplicationTemplate>(entity =>
    {
        entity.HasKey(x => new { x.OrganizationId, x.Name });
        entity.Property(x => x.Name).HasMaxLength(ShortName.MaxLength);
        if (sqlServer) entity.Property(x => x.Name).UseCollation(PortalDb.Exact);
        entity.Property(x => x.Version).IsConcurrencyToken();
        entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    });
}

/// <summary>Where an application comes from. It is a copy, so changing or removing the template changes nothing here.</summary>
/// <param name="Source">Who offered the template: organization or packboat.</param>
/// <param name="Ask">What the template says about settings and secrets, by service. People who fill them in later see it too.</param>
/// <param name="Questions">The settings that it asked for, by service. What they hold in the application is somebody's own answer.</param>
public sealed record TemplateOrigin(string Name, string Title, string Source, Dictionary<string, Dictionary<string, string>> Ask,
    Dictionary<string, string[]>? Questions = null);

public static class TemplateAsk
{
    public static string? About(this Dictionary<string, Dictionary<string, string>> ask, string service, string setting) => ask.GetValueOrDefault(service)?.GetValueOrDefault(setting);
}
