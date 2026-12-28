using System.Text.Json.Serialization;

namespace Packboat.Client;

/// <summary>The sender of a request, as Packboat sees it.</summary>
/// <param name="Organization">The organization that the key belongs to. The key can't reach another one.</param>
/// <param name="Key">The key that was sent.</param>
public sealed record Me(Organization Organization, Key Key);

/// <summary>An organization.</summary>
/// <param name="Name">The short name, such as acme.</param>
/// <param name="Title">The name as people read it, such as Acme Ltd.</param>
public sealed record Organization(string Name, string Title);

/// <summary>A key for the API, without its secret.</summary>
/// <param name="Name">The name, unique among the keys that aren't revoked.</param>
/// <param name="Start">The first characters of the secret, to recognize it by.</param>
/// <param name="Permissions">What the key may do, such as applications:read.</param>
/// <param name="Projects">The only projects that the key reaches. Null when it reaches all of them.</param>
/// <param name="Environments">The only environments that the key reaches. Null when it reaches all of them.</param>
/// <param name="CreatedBy">Who made the key: a member, another key, or the server itself.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ExpiresAt">From this moment on, the key is refused.</param>
/// <param name="LastUsedAt">When it was last used, to the minute. Empty when it never was.</param>
public sealed record Key(string Name, string Start, string[] Permissions, string[]? Projects, string[]? Environments, string CreatedBy,
    DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? LastUsedAt);

/// <summary>A key to make.</summary>
/// <param name="Name">Lowercase letters, digits and hyphens, at most 60 characters.</param>
/// <param name="Permissions">What the key may do. You can only give permissions that you have yourself. Leave it out when you choose a role.</param>
/// <param name="ExpiresAt">One year from now when empty. A key with access:manage or installation:manage lasts 90 days at most.</param>
/// <param name="Projects">The short names of the only projects that the key may reach. Null for all of them.</param>
/// <param name="Environments">The short names of the only environments that the key may reach, such as demo. Null for all of them.</param>
/// <param name="Role">Gives the key what this role allows now, such as pipeline. A later change of the role doesn't change the key.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateKey(string Name, string[]? Permissions = null, DateTimeOffset? ExpiresAt = null, string[]? Projects = null, string[]? Environments = null, string? Role = null);

/// <summary>A key that was just made.</summary>
/// <param name="Key">The key.</param>
/// <param name="Secret">What to send with every request. Packboat shows it only this once.</param>
public sealed record CreatedKey(Key Key, string Secret)
{
    /// <summary>Leaves out the secret, because this text ends up in logs.</summary>
    public override string ToString() => $"{nameof(CreatedKey)} {{ {nameof(Key)} = {Key} }}";
}
