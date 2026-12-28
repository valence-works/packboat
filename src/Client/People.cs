using System.Text.Json.Serialization;

namespace Packboat.Client;

/// <summary>Somebody who works in the organization, through the website.</summary>
/// <param name="Id">What to call this member by. A name can change, and two people can share one.</param>
/// <param name="Name">The name from the provider that signs people in. Empty until they signed in with one.</param>
/// <param name="Email">The address that was invited.</param>
/// <param name="Roles">The names of the roles that somebody gave them in Packboat.</param>
/// <param name="Groups">The groups at the provider that gave them more roles, the last time that they signed in.</param>
/// <param name="Permissions">What all of this allows together.</param>
/// <param name="Revision">Goes up when their access changes. Send it back as BasedOn.</param>
public sealed record Member(Guid Id, string? Name, string? Email, string[] Roles, string[] Groups, string[] Permissions, int Revision);

/// <summary>What a member may do from now on.</summary>
/// <param name="Roles">All their roles. A role that isn't in the list is taken away. Only a member with a group can do without.</param>
/// <param name="BasedOn">The revision that you looked at. Packboat then refuses when somebody else changed this member in the meantime.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveMember(string[] Roles, int? BasedOn = null);

/// <summary>An invitation that nobody accepted yet.</summary>
/// <param name="Id">What to call this invitation by.</param>
/// <param name="Email">Who can accept it.</param>
/// <param name="Roles">The names of the roles that they get.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ExpiresAt">From this moment on, the link doesn't work.</param>
/// <param name="SentAt">When Packboat mailed it. Empty when it didn't.</param>
/// <param name="EvenIfMember">Whether the link only works after Packboat changes to another provider.</param>
public sealed record Invitation(Guid Id, string Email, string[] Roles, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? SentAt, bool EvenIfMember);

/// <summary>Somebody to invite.</summary>
/// <param name="Email">Their address at the provider that signs people in.</param>
/// <param name="Roles">The names of the roles that they get. You can only give roles that allow nothing more than you may do yourself.</param>
/// <param name="EvenIfMember">Also invites somebody who is a member already. They need such a link when another provider is going to sign people in, and it only works after that change.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateInvitation(string Email, string[] Roles, bool EvenIfMember = false);

/// <summary>An invitation that was just made.</summary>
/// <param name="Invitation">The invitation. Its SentAt says whether Packboat mailed it.</param>
/// <param name="Link">What the invited person opens. Packboat shows it only this once.</param>
public sealed record CreatedInvitation(Invitation Invitation, string Link)
{
    /// <summary>Leaves out the link, because this text ends up in logs.</summary>
    public override string ToString() => $"{nameof(CreatedInvitation)} {{ {nameof(Invitation)} = {Invitation} }}";
}

/// <summary>A name for a set of permissions.</summary>
/// <param name="Name">The name, such as developer.</param>
/// <param name="BuiltIn">Whether it belongs to Packboat itself. Every organization has these, and they can't change.</param>
/// <param name="Permissions">What it allows, such as applications:read.</param>
/// <param name="Projects">The only projects that it reaches. Null when it reaches all of them.</param>
/// <param name="Environments">The only environments that it reaches. Null when it reaches all of them.</param>
public sealed record Role(string Name, bool BuiltIn, string[] Permissions, string[]? Projects, string[]? Environments);

/// <summary>A role to make, or to change when it exists.</summary>
/// <param name="Name">Lowercase letters, digits and hyphens, at most 60 characters.</param>
/// <param name="Permissions">Everything that it allows. You can only choose permissions that you have yourself.</param>
/// <param name="Projects">The short names of the only projects that it reaches. Null for all of them. A role with a limit works for keys, and not for people yet.</param>
/// <param name="Environments">The short names of the only environments that it reaches, such as demo. Null for all of them.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveRole(string Name, string[] Permissions, string[]? Projects = null, string[]? Environments = null);

/// <summary>A group at the provider that signs people in. Whoever is in it gets these roles.</summary>
/// <param name="Name">The group as the provider writes it. Entra sends an ID.</param>
/// <param name="Roles">The names of the roles that the group gives.</param>
public sealed record Group(string Name, string[] Roles);

/// <summary>A group to give roles.</summary>
/// <param name="Name">The group as the provider writes it. Entra sends an ID.</param>
/// <param name="Roles">All its roles. An empty list means that the group gives nothing any more.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveGroup(string Name, string[] Roles);
