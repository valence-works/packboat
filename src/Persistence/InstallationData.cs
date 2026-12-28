using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Nuplane.Portal.Persistence;

/// <param name="Subject">The ID of the first owner at the provider. Without it nobody is a member, and only keys give access.</param>
public sealed record NewOrganization(string Organization, string? Subject = null, string? Name = null, string? Email = null);

/// <summary>What the packboat command changes in the database of an installation on one server. Every step can be repeated.</summary>
public static class InstallationData
{
    /// <summary>The issuer of an invitation that the server itself made. No provider can have this name, because an issuer is a web address.</summary>
    public const string ByServer = "packboat";
    /// <summary>The same for a key, next to its name.</summary>
    public const string ByKey = "key";

    /// <summary>Refuses when people already work with this Packboat. Until then, an installation can be repeated.</summary>
    public static async Task RequireUnusedAsync(PortalDb db, CancellationToken ct)
    {
        // An installation can also stop before the database has all its tables.
        var tables = await (db.Database.IsSqlite() ? db.Database.SqlQuery<string>($"SELECT name AS Value FROM sqlite_master WHERE type = 'table'")
            : db.Database.SqlQuery<string>($"SELECT name AS Value FROM sys.tables")).ToListAsync(ct);
        if (await HasAsync(db.Memberships, 1) || await HasAsync(db.ApiKeys) || await HasAsync(db.Invitations) || await HasAsync(db.Projects) || await HasAsync(db.Resources) ||
            await HasAsync(db.ServiceEnvironments) || await HasAsync(db.ApplicationVersions) || await HasAsync(db.CloudOperations))
            throw new InvalidOperationException("This Packboat is already in use, so it can't be installed again.");

        async Task<bool> HasAsync<T>(DbSet<T> rows, int more = 0) where T : class =>
            tables.Contains(rows.EntityType.GetTableName()!) && await rows.CountAsync(ct) > more;
    }

    /// <summary>Signs someone out everywhere. A browser that is already signed in would otherwise stay so, also one in the hands of a thief.</summary>
    public static async Task EndSessionsAsync(PortalDb db, string subject, DateTime now, CancellationToken ct)
    {
        if (await db.EndedSessions.Where(row => row.Subject == subject).ExecuteUpdateAsync(set => set.SetProperty(row => row.EndedUtc, now), ct) > 0) return;
        db.EndedSessions.Add(new() { Subject = subject, EndedUtc = now });
        await db.SaveChangesAsync(ct);
    }

    /// <summary>One server holds one organization. When an installation is repeated, the last answers count.</summary>
    public static async Task CreateOrganizationAsync(PortalDb db, string? issuer, NewOrganization asked, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(asked.Organization)) throw new InvalidOperationException("Give the organization a name.");
        await RequireUnusedAsync(db, ct);
        if (asked.Subject is null && await db.Memberships.AnyAsync(ct)) throw new InvalidOperationException("This Packboat already has an owner.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (name, slug) = (asked.Organization, Slug(asked.Organization));
        var organization = await db.Organizations.Select(row => (Guid?)row.Id).SingleOrDefaultAsync(ct);
        if (organization is null) db.Organizations.Add(new() { Id = (organization = Guid.NewGuid()).Value, Name = name, Slug = slug });
        else await db.Organizations.ExecuteUpdateAsync(set => set.SetProperty(row => row.Name, name).SetProperty(row => row.Slug, slug), ct);
        await db.Memberships.ExecuteDeleteAsync(ct);
        if (asked.Subject is { } subject)
            db.Memberships.Add(new Membership
            {
                OrganizationId = organization.Value, Issuer = issuer ?? throw new InvalidOperationException("Set Identity:Authority, because a member belongs to a provider."),
                Subject = subject, DisplayName = asked.Name, Email = asked.Email
            }.Give([BuiltInRole.Owner]));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Packboat recognizes people by the address of the sign-in service together with their ID there, so they move along with it.</summary>
    public static async Task MoveMembersAsync(PortalDb db, string issuer, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Memberships.Where(row => row.Issuer != issuer).ExecuteUpdateAsync(set => set.SetProperty(row => row.Issuer, issuer), ct);
        await db.Invitations.Where(row => row.InvitedByIssuer != issuer && row.InvitedByIssuer != ByServer && row.InvitedByIssuer != ByKey).ExecuteUpdateAsync(set => set.SetProperty(row => row.InvitedByIssuer, issuer), ct);
        await db.Invitations.Where(row => row.RedeemedByIssuer != null && row.RedeemedByIssuer != issuer)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.RedeemedByIssuer, issuer), ct);
        await transaction.CommitAsync(ct);
    }

    /// <summary>Whether a worker changes something in the cloud right now. A worker that was stopped keeps its claim for two minutes.</summary>
    public static Task<bool> IsDeployingAsync(PortalDb db, DateTime now, CancellationToken ct) => db.CloudOperations.AnyAsync(row => row.LeaseUntilUtc > now, ct);

    /// <param name="name">Its short name. Only needed when there are more organizations.</param>
    public static async Task<Guid> OrganizationAsync(PortalDb db, CancellationToken ct, string? name = null)
    {
        var all = await db.Organizations.OrderBy(row => row.Slug).Select(row => new { row.Id, row.Slug }).ToListAsync(ct);
        if (all.Count == 0) throw new InvalidOperationException("This Packboat has no organization yet.");
        if (name is null) return all.Count == 1 ? all[0].Id : throw new InvalidOperationException($"This Packboat has more organizations. Say which one: {string.Join(", ", all.Select(row => row.Slug))}.");
        return all.Find(row => row.Slug == name)?.Id ?? throw new InvalidOperationException($"There is no organization {name}. These exist: {string.Join(", ", all.Select(row => row.Slug))}.");
    }

    /// <summary>What this Packboat made in the cloud, as far as its database knows.</summary>
    public static async Task<KnownInCloud> ListCloudAsync(PortalDb db, CancellationToken ct)
    {
        var environments = await db.ServiceEnvironments.Where(row => row.ExecutionTargetId != null).Select(row => new { row.Id, row.ExecutionTargetId }).ToListAsync(ct);
        // Also what failed halfway, because Packboat can try that again.
        var done = await db.CloudOperations.Where(row => row.Status != CloudOperationStatus.Discarded).Select(row => new { row.Kind, row.Input }).ToListAsync(ct);
        return new(
            [.. environments.Where(row => row.ExecutionTargetId == AzureEnvironment.TargetId(row.Id)).Select(row => row.Id)],
            [.. done.Where(row => row.Kind == CloudOperationKind.Environment).Select(row => PortalJson.Decode<EnvironmentProvisionInput>(row.Input)).Where(input => input.Postgres).Select(input => input.EnvironmentId).Distinct()],
            [.. done.Where(row => row.Kind == CloudOperationKind.Application).Select(row => PortalJson.Decode<AzureApplicationInput>(row.Input))
                .Select(input => $"{input.EnvironmentId}/{input.DefinitionId}").Distinct()],
            [.. done.Where(row => row.Kind == CloudOperationKind.Registry).Select(row => PortalJson.Decode<RegistryProvisionInput>(row.Input).RegistryName).Distinct()],
            await db.ApplicationMails.Select(row => row.Name).ToArrayAsync(ct),
            await db.CloudConnections.Where(row => row.Provider == "azure").Select(row => row.Place).Distinct().ToArrayAsync(ct));
    }

    /// <summary>Copies the database to another file while the portal keeps working.</summary>
    public static async Task CopyAsync(PortalDb db, string file, CancellationToken ct)
    {
        File.Delete(file);
        await db.Database.ExecuteSqlAsync($"VACUUM INTO {file}", ct);
    }

    /// <summary>
    /// After a restore, nobody knows what came of the work that was going on during the backup, and the images that were built are not in it.
    /// Repeating that work by itself could undo what happened since, so a person decides.
    /// </summary>
    public static async Task StopUnfinishedWorkAsync(PortalDb db, CancellationToken ct)
    {
        const string reason = "Packboat was restored from a backup before this finished. Check what it did, then start it again.";
        var now = DateTime.UtcNow;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.CloudOperations.Where(row => row.Status != CloudOperationStatus.Succeeded && row.Status != CloudOperationStatus.Failed && row.Status != CloudOperationStatus.Discarded)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, CloudOperationStatus.Failed).SetProperty(row => row.Error, reason)
                .SetProperty(row => row.CompletedUtc, now).SetProperty(row => row.ActiveTarget, (string?)null).SetProperty(row => row.Plan, (string?)null)
                .SetProperty(row => row.LeaseId, (Guid?)null).SetProperty(row => row.LeaseUntilUtc, (DateTime?)null), ct);
        await db.Operations.Where(row => row.Status != OperationStatus.Succeeded && row.Status != OperationStatus.Failed)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, OperationStatus.Failed).SetProperty(row => row.Error, reason).SetProperty(row => row.CompletedUtc, now), ct);
        await db.ProjectBuilds.Where(row => row.CompletedUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Error, reason).SetProperty(row => row.CompletedUtc, now), ct);
        await db.StablePromotions.Where(row => row.CompletedUtc == null)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Error, reason).SetProperty(row => row.CompletedUtc, now), ct);
        // Somebody may have changed the e-mail after the backup. To the worker this looks like a change that didn't finish, so it compares it with Azure.
        await db.ApplicationMails.ExecuteUpdateAsync(set => set.SetProperty(row => row.Applied, (string?)null).SetProperty(row => row.Confirmed, (bool?)null)
            .SetProperty(row => row.Error, (string?)null).SetProperty(row => row.StartedUtc, now), ct);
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

/// <param name="Databases">The environments with a PostgreSQL server.</param>
/// <param name="Applications">The ID of the environment and the ID of the application, with a slash between them.</param>
public sealed record KnownInCloud(Guid[] Environments, Guid[] Databases, string[] Applications, string[] Registries, string[] Mails, string[] Connections);
