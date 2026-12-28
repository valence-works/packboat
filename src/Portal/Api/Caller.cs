using System.Security.Claims;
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
/// <param name="Person">Whom the session of a person belongs to.</param>
internal sealed record Caller(Guid OrganizationId, string Name, (string Issuer, string Subject) Account, string[] Permissions, ApiKey? Key = null, Membership? Member = null, ClaimsPrincipal? Person = null)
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
    /// <param name="person">Whom the session belongs to.</param>
    public static async Task<(Caller? Caller, Refusal? Refusal)> ReadPersonAsync(HttpContext http, ClaimsPrincipal person, PortalDb db)
    {
        var name = OrganizationAccess.DisplayName(person) ?? person.FindFirstValue("email") ?? "Somebody";
        var account = OnboardingEndpoints.Account(person);
        if (http.Request.Headers[OrganizationHeader].ToString() is not { Length: > 0 } slug)
        {
            var manages = await http.RequestServices.GetRequiredService<IAuthorizationService>().AuthorizeAsync(person, Permission.InstallationManage);
            return (new(Guid.Empty, name, account, manages.Succeeded ? [Permission.InstallationManage] : [], Person: person), null);
        }
        var project = http.Request.RouteValues["project"] as string;
        var found = await OnboardingEndpoints.MembershipsFor(db, person).AsNoTracking().Where(member => db.Organizations.Any(row => row.Id == member.OrganizationId && row.Slug == slug))
            .Select(member => new
            {
                Member = member,
                Maintains = db.ProjectMaintainers.Any(row => row.OrganizationId == member.OrganizationId && row.MemberId == member.Id && db.ShortNames.Any(its =>
                    its.OrganizationId == member.OrganizationId && its.Kind == NamedKind.Project && its.Name == project && its.TargetId == row.ProjectId))
            }).SingleOrDefaultAsync(http.RequestAborted);
        return found is null ? (null, new(StatusCodes.Status401Unauthorized, "unknown-organization", $"There is no organization {slug} that you work in."))
            : (new(found.Member.OrganizationId, OrganizationAccess.DisplayName(person) ?? found.Member.DisplayName ?? found.Member.Email ?? name, account, [.. Rights.Of(found.Member, found.Maintains)], Member: found.Member, Person: person), null);
    }
}
