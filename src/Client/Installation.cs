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
/// <param name="Owner">The email address of the first owner, at the provider that signs people in. They get an invitation, and then there is no key.</param>
/// <param name="SampleProject">Whether it starts with a project to try.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateOrganization(string Name, string? Title = null, string? Owner = null, bool SampleProject = false);

/// <summary>An organization that was just made.</summary>
/// <param name="Organization">The organization.</param>
/// <param name="Key">A key that may do everything in it, for 90 days. Use it to invite people and to make other keys. Null when you named an owner.</param>
/// <param name="Invitation">The invitation of the owner that you named.</param>
public sealed record CreatedOrganization(Organization Organization, CreatedKey? Key, CreatedInvitation? Invitation);

/// <summary>Another address for the first owner of an organization.</summary>
/// <param name="Email">Their address at the provider that signs people in.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record InviteFirstOwner(string Email);

/// <summary>The whole Packboat, with all its organizations.</summary>
public sealed class InstallationCalls
{
    private readonly Connection connection;
    internal InstallationCalls(Connection connection) => this.connection = connection;

    /// <summary>Shows the version, and whether the backup of Packboat works.</summary>
    public Task<Result<Installation>> GetAsync(CancellationToken ct = default) => connection.GetAsync<Installation>("installation", ct);

    /// <summary>Lists all organizations.</summary>
    public Task<Result<Organization[]>> ListOrganizationsAsync(CancellationToken ct = default) => connection.GetAsync<Organization[]>("organizations", ct);

    /// <summary>Makes an organization, and the first key for it or an invitation for its owner. A key works in one organization, so go on with that one.</summary>
    public Task<Result<CreatedOrganization>> CreateOrganizationAsync(CreateOrganization organization, CancellationToken ct = default) =>
        connection.SendAsync<CreatedOrganization>(HttpMethod.Post, "organizations", organization, ct);

    /// <summary>Invites another first owner, as long as nobody accepted the first invitation. The earlier link stops working.</summary>
    public Task<Result<CreatedInvitation>> InviteFirstOwnerAsync(string organization, string email, CancellationToken ct = default) =>
        connection.SendAsync<CreatedInvitation>(HttpMethod.Post, $"organizations/{Uri.EscapeDataString(organization)}/first-owner", new InviteFirstOwner(email), ct);
}
