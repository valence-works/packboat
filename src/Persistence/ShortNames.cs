using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

public enum NamedKind { Application, Project, Environment, Connection, Registry, Feed }

/// <summary>What programs call an application, a project, an environment, a connection, a registry or a package feed. It stays the same when somebody changes the title.</summary>
public sealed partial class ShortName
{
    public const int MaxLength = 60;

    public Guid OrganizationId { get; init; }
    public NamedKind Kind { get; init; }
    /// <summary>For an application, the ID that its versions share.</summary>
    public Guid TargetId { get; init; }
    public required string Name { get; init; }

    public static bool IsValid(string name) => name.Length <= MaxLength && Pattern().IsMatch(name);

    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z")]
    private static partial Regex Pattern();

    /// <summary>The short form of a title, such as my-shop for My Shop.</summary>
    /// <param name="taken">Names that already belong to something else.</param>
    public static string From(string title, NamedKind kind, IReadOnlySet<string> taken)
    {
        var name = From(title, kind.ToString().ToLowerInvariant());
        return !taken.Contains(name) ? name : Enumerable.Range(2, int.MaxValue - 2).Select(number => $"{name}-{number}").First(next => !taken.Contains(next));
    }

    /// <param name="fallback">For a title without a letter or a digit.</param>
    public static string From(string title, string fallback)
    {
        var name = Regex.Replace(title.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        name = name[..Math.Min(name.Length, MaxLength - 5)].Trim('-');
        return name.Length == 0 ? fallback : name;
    }

    internal static void Configure(ModelBuilder model) => model.Entity<ShortName>(entity =>
    {
        entity.HasKey(x => new { x.OrganizationId, x.Kind, x.TargetId });
        entity.HasIndex(x => new { x.OrganizationId, x.Kind, x.Name }).IsUnique();
        entity.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        entity.Property(x => x.Name).HasMaxLength(MaxLength);
        entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    });
}
