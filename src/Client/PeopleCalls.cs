namespace Packboat.Client;

/// <summary>The people who work in the organization.</summary>
public sealed class MemberCalls
{
    private readonly Connection connection;
    internal MemberCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the members and their roles.</summary>
    public Task<Result<Member[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<Member[]>("members", ct);

    /// <summary>Gives a member these roles instead of the ones they have. That counts at once.</summary>
    /// <param name="member">Their ID, from the list.</param>
    /// <param name="roles">All their roles.</param>
    /// <param name="basedOn">The revision that you looked at. Packboat then refuses when somebody else changed this member in the meantime.</param>
    /// <param name="ct">Stops waiting.</param>
    public Task<Result<Member>> SetRolesAsync(Guid member, string[] roles, int? basedOn = null, CancellationToken ct = default) =>
        connection.SendAsync<Member>(HttpMethod.Put, $"members/{member}", new SaveMember(roles, basedOn), ct);

    /// <summary>Takes away all access of a member at once, and the invitations for their address.</summary>
    /// <param name="member">Their ID, from the list.</param>
    /// <param name="basedOn">The revision that you looked at. Packboat then refuses when somebody else changed this member in the meantime.</param>
    /// <param name="ct">Stops waiting.</param>
    public Task<Result<Nothing>> RemoveAsync(Guid member, int? basedOn = null, CancellationToken ct = default) =>
        connection.SendAsync<Nothing>(HttpMethod.Delete, $"members/{member}{(basedOn is null ? "" : $"?basedOn={basedOn}")}", null, ct);
}

/// <summary>Links with which people become members.</summary>
public sealed class InvitationCalls
{
    private readonly Connection connection;
    internal InvitationCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the invitations that somebody can still accept, without their links.</summary>
    public Task<Result<Invitation[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<Invitation[]>("invitations", ct);

    /// <summary>Invites somebody, and mails the link when Packboat can send mail. An earlier link for the same address stops working.</summary>
    public Task<Result<CreatedInvitation>> CreateAsync(CreateInvitation invitation, CancellationToken ct = default) =>
        connection.SendAsync<CreatedInvitation>(HttpMethod.Post, "invitations", invitation, ct);

    /// <summary>Makes the link of an invitation stop working.</summary>
    public Task<Result<Nothing>> RevokeAsync(Guid invitation, CancellationToken ct = default) => connection.SendAsync<Nothing>(HttpMethod.Delete, $"invitations/{invitation}", null, ct);
}

/// <summary>Roles, which are names for a set of permissions.</summary>
public sealed class RoleCalls
{
    private readonly Connection connection;
    internal RoleCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the roles of Packboat itself, and then those of the organization.</summary>
    public Task<Result<Role[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<Role[]>("roles", ct);

    /// <summary>Makes a role, or changes an existing one. A change counts at once for every member with this role. Keys keep what they got.</summary>
    public Task<Result<Role>> SaveAsync(SaveRole role, CancellationToken ct = default) => connection.SendAsync<Role>(HttpMethod.Post, "roles", role, ct);

    /// <summary>Removes a role that nobody has.</summary>
    public Task<Result<Nothing>> RemoveAsync(string name, CancellationToken ct = default) => connection.SendAsync<Nothing>(HttpMethod.Delete, "roles/" + Connection.Part(name), null, ct);
}

/// <summary>Groups at the provider that signs people in, and the roles that they give.</summary>
public sealed class GroupCalls
{
    private readonly Connection connection;
    internal GroupCalls(Connection connection) => this.connection = connection;

    /// <summary>Lists the groups that give roles.</summary>
    public Task<Result<Group[]>> ListAsync(CancellationToken ct = default) => connection.GetAsync<Group[]>("groups", ct);

    /// <summary>Gives everybody in a group these roles, instead of the ones that the group gave before. It counts at once for members, and for others when they sign in.</summary>
    /// <param name="group">The group as the provider writes it. Entra sends an ID.</param>
    /// <param name="roles">Empty when the group gives nothing any more.</param>
    /// <param name="ct">Stops the call.</param>
    public Task<Result<Group>> SetRolesAsync(string group, string[] roles, CancellationToken ct = default) =>
        connection.SendAsync<Group>(HttpMethod.Post, "groups", new SaveGroup(group, roles), ct);
}
