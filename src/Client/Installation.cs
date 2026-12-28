using System.Text.Json.Serialization;

namespace Packboat.Client;

/// <summary>The whole Packboat, with all its organizations.</summary>
/// <param name="Version">The release, such as 0.2.0. Null for a Packboat that doesn't know it.</param>
/// <param name="Website">Whether people can sign in. Otherwise it only works with keys.</param>
/// <param name="BackupWarning">What is wrong with the backup of Packboat itself. Null when it works, or when Packboat doesn't make it.</param>
public sealed record Installation(string? Version, bool Website, string? BackupWarning);

/// <summary>An organization to make.</summary>
/// <param name="Name">The short name, such as acme: 3 to 60 lowercase letters, digits and hyphens.</param>
/// <param name="Title">The name as people read it, such as Acme Ltd. The same as the short name when empty.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateOrganization(string Name, string? Title = null);

/// <summary>An organization that was just made.</summary>
/// <param name="Organization">The organization.</param>
/// <param name="Key">A key that may do everything in it, for 90 days. Use it to invite people and to make other keys.</param>
public sealed record CreatedOrganization(Organization Organization, CreatedKey Key);

/// <summary>The whole Packboat, with all its organizations.</summary>
public sealed class InstallationCalls
{
    private readonly Connection connection;
    internal InstallationCalls(Connection connection) => this.connection = connection;

    /// <summary>Shows the version, and whether the backup of Packboat works.</summary>
    public Task<Result<Installation>> GetAsync(CancellationToken ct = default) => connection.GetAsync<Installation>("installation", ct);

    /// <summary>Lists all organizations.</summary>
    public Task<Result<Organization[]>> ListOrganizationsAsync(CancellationToken ct = default) => connection.GetAsync<Organization[]>("organizations", ct);

    /// <summary>Makes an organization, and the first key for it. A key works in one organization, so go on with that one.</summary>
    public Task<Result<CreatedOrganization>> CreateOrganizationAsync(CreateOrganization organization, CancellationToken ct = default) =>
        connection.SendAsync<CreatedOrganization>(HttpMethod.Post, "organizations", organization, ct);
}
