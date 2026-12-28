using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Identity;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Api;

/// <summary>Who sent a request to the API: a program with a key, or somebody on a page of the portal.</summary>
/// <param name="OrganizationId">Empty for somebody who manages the installation, and no organization.</param>
/// <param name="Name">How the history shows them.</param>
/// <param name="Account">Who that is: the account at the provider, or the key.</param>
/// <param name="Permissions">What they may do at the address of this request.</param>
/// <param name="Key">The key of a program. Only a key can be limited to some projects and environments.</param>
/// <param name="Member">The membership of a person.</param>
internal sealed record Caller(Guid OrganizationId, string Name, (string Issuer, string Subject) Account, string[] Permissions, ApiKey? Key = null, Membership? Member = null)
{
    /// <summary>The header with the short name of the organization that a page is about. A key belongs to one, and doesn't need it.</summary>
    public const string OrganizationHeader = "X-Organization";
    /// <summary>What the history writes after the name of a key. No person gets a name that ends like this.</summary>
    public const string KeyMark = " (key)";

    public static Caller Of(ApiKey key) => new(key.OrganizationId, key.Name + KeyMark, (InstallationData.ByKey, key.Name), key.Permissions, key);

    public Guid[]? Projects => Key?.Projects;
    public Guid[]? Environments => Key?.Environments;
    public bool Reaches(NamedKind kind, Guid target) => Key?.Reaches(kind, target) ?? true;

    /// <summary>Reads who is signed in to the portal, for the organization in the header. Without that header, only what belongs to the whole installation is open to them.</summary>
    public static async Task<(Caller? Caller, Refusal? Refusal)> ReadPersonAsync(HttpContext http, PortalDb db)
    {
        // Another website can make a browser send its cookie, but not this header. What changes something also needs the right token in it.
        if (!await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
            return (null, new(StatusCodes.Status401Unauthorized, "session-changed", "Your session changed. Reload the page."));
        var name = OrganizationAccess.DisplayName(http.User) ?? http.User.FindFirstValue("email") ?? "Somebody";
        var account = OnboardingEndpoints.Account(http.User);
        if (http.Request.Headers[OrganizationHeader].ToString() is not { Length: > 0 } slug)
        {
            var manages = await http.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(http.User, Permission.InstallationManage);
            return (new(Guid.Empty, name, account, manages.Succeeded ? [Permission.InstallationManage] : []), null);
        }
        var project = http.Request.RouteValues["project"] as string;
        var found = await OnboardingEndpoints.MembershipsFor(db, http.User).AsNoTracking().Where(member => db.Organizations.Any(row => row.Id == member.OrganizationId && row.Slug == slug))
            .Select(member => new
            {
                Member = member,
                Maintains = db.ProjectMaintainers.Any(row => row.OrganizationId == member.OrganizationId && row.MemberId == member.Id && db.ShortNames.Any(its =>
                    its.OrganizationId == member.OrganizationId && its.Kind == NamedKind.Project && its.Name == project && its.TargetId == row.ProjectId))
            }).SingleOrDefaultAsync(http.RequestAborted);
        return found is null ? (null, new(StatusCodes.Status401Unauthorized, "unknown-organization", $"There is no organization {slug} that you work in."))
            : (new(found.Member.OrganizationId, OrganizationAccess.DisplayName(http.User) ?? found.Member.DisplayName ?? found.Member.Email ?? name, account, [.. Rights.Of(found.Member, found.Maintains)], Member: found.Member), null);
    }
}
