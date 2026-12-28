using System.Security.Claims;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>How the pages of the portal and the invitations name somebody, and what they may do.</summary>
internal static class OrganizationAccess
{
    internal const string OwnerName = "Owner", DeveloperName = "Developer";

    /// <summary>The name from the provider. A name that ends like that of a key would make the history unclear, so it doesn't count.</summary>
    internal static string? DisplayName(ClaimsPrincipal user) => user.FindFirstValue("preferred_username") is { Length: > 0 and <= 160 } name &&
        !name.TrimEnd().EndsWith(Caller.KeyMark.Trim(), StringComparison.OrdinalIgnoreCase) ? name : null;

    /// <summary>What the pages call this member. Owners see and do more there, also when a group made them one.</summary>
    internal static string Role(Membership member) => BuiltInRole.All[BuiltInRole.Owner].All(member.Permissions.Contains) ? OwnerName : DeveloperName;

    /// <summary>These roles in words, for whoever gets them.</summary>
    internal static string Describe(string[] roles) => roles is [BuiltInRole.Owner] ? OwnerName : roles is [BuiltInRole.Developer] ? DeveloperName : string.Join(", ", roles);
}
