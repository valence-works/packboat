using System.Buffers.Text;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

/// <summary>Lets a program use the API. It belongs to its organization, so it keeps working when its maker leaves.</summary>
public sealed class ApiKey
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public required string Name { get; init; }
    public required byte[] SecretHash { get; init; }
    public required string[] Permissions { get; init; }
    /// <summary>The only projects that this key reaches. Null means all of them, also new ones.</summary>
    public Guid[]? Projects { get; init; }
    /// <summary>The only environments that this key reaches. Null means all of them, also new ones.</summary>
    public Guid[]? Environments { get; init; }
    public required string CreatedBy { get; init; }
    public DateTime CreatedUtc { get; init; }
    public DateTime ExpiresUtc { get; init; }
    public DateTime? LastUsedUtc { get; set; }
    public DateTime? RevokedUtc { get; set; }

    public bool Reaches(NamedKind kind, Guid target) => (kind switch
    {
        NamedKind.Project => Projects,
        NamedKind.Environment => Environments,
        _ => null
    })?.Contains(target) ?? true;

    internal static void Configure(ModelBuilder model) => model.Entity<ApiKey>(entity =>
    {
        entity.HasKey(x => x.Id);
        // A name becomes free again when its key is revoked.
        entity.HasIndex(x => new { x.OrganizationId, x.Name }).IsUnique().HasFilter("[RevokedUtc] IS NULL");
        entity.Property(x => x.Name).HasMaxLength(60);
        entity.Property(x => x.SecretHash).HasMaxLength(32);
        entity.Property(x => x.CreatedBy).HasMaxLength(160);
        entity.HasOne<Organization>().WithMany().HasForeignKey(x => x.OrganizationId).OnDelete(DeleteBehavior.Restrict);
    });
}

/// <summary>
/// The text that a program sends: packboat_ and then the ID and 32 random bytes. Packboat stores only a hash of those bytes.
/// They can't be guessed, so a slow hash as for passwords would add nothing.
/// </summary>
public static class KeySecret
{
    private const string Prefix = "packboat_";
    private const int IdLength = 16, RandomLength = 32;

    public static (string Text, byte[] Hash) Create(Guid id)
    {
        byte[] random = RandomNumberGenerator.GetBytes(RandomLength);
        return (Prefix + Base64Url.EncodeToString([.. id.ToByteArray(), .. random]), SHA256.HashData(random));
    }

    /// <summary>The first characters. They come from the ID, so they give nothing away.</summary>
    public static string Start(Guid id) => Prefix + Base64Url.EncodeToString(id.ToByteArray())[..8];

    public static (Guid Id, byte[] Hash)? Read(string text)
    {
        // Decoding throws at a character that doesn't belong there.
        if (!text.StartsWith(Prefix, StringComparison.Ordinal) || !Base64Url.IsValid(text.AsSpan(Prefix.Length))) return null;
        Span<byte> bytes = stackalloc byte[IdLength + RandomLength];
        return Base64Url.TryDecodeFromChars(text.AsSpan(Prefix.Length), bytes, out var length) && length == bytes.Length
            ? (new Guid(bytes[..IdLength]), SHA256.HashData(bytes[IdLength..])) : null;
    }
}
