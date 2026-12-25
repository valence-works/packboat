using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

public sealed record FirstOwner(string Organization, string Subject, string Name, string Email);

/// <summary>What the packboat command changes in the database of an installation on one server. Every step can be repeated.</summary>
public static class InstallationData
{
    /// <summary>
    /// One server holds one organization. When an installation is repeated, the last answers count, so the organization of an earlier attempt goes.
    /// </summary>
    public static async Task CreateOrganizationAsync(PortalDb db, string issuer, FirstOwner owner, CancellationToken ct)
    {
        if (await db.Memberships.CountAsync(ct) > 1 || await db.Projects.AnyAsync(ct))
            throw new InvalidOperationException("This Packboat is already in use, so its organization stays as it is.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Memberships.ExecuteDeleteAsync(ct);
        await db.Organizations.ExecuteDeleteAsync(ct);
        var organization = new Organization { Id = Guid.NewGuid(), Name = owner.Organization, Slug = Slug(owner.Organization) };
        db.Organizations.Add(organization);
        db.Memberships.Add(new Membership
        {
            OrganizationId = organization.Id, Issuer = issuer, Subject = owner.Subject, Role = MembershipRole.Owner,
            DisplayName = owner.Name, Email = owner.Email
        });
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Packboat recognizes people by the address of the sign-in service together with their ID there, so they move along with it.</summary>
    public static async Task MoveMembersAsync(PortalDb db, string issuer, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Memberships.Where(row => row.Issuer != issuer).ExecuteUpdateAsync(set => set.SetProperty(row => row.Issuer, issuer), ct);
        await db.Invitations.Where(row => row.InvitedByIssuer != issuer).ExecuteUpdateAsync(set => set.SetProperty(row => row.InvitedByIssuer, issuer), ct);
        await db.Invitations.Where(row => row.RedeemedByIssuer != null && row.RedeemedByIssuer != issuer)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.RedeemedByIssuer, issuer), ct);
        await transaction.CommitAsync(ct);
    }

    private static string Slug(string name)
    {
        var slug = new StringBuilder();
        foreach (var letter in name.Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (CharUnicodeInfo.GetUnicodeCategory(letter) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsAsciiLetterOrDigit(letter)) slug.Append(letter);
            else if (slug.Length > 0 && slug[^1] != '-') slug.Append('-');
        }
        var value = slug.ToString()[..Math.Min(slug.Length, 60)].Trim('-');
        return value.Length switch { 0 => "organization", < 3 => "organization-" + value, _ => value };
    }
}
