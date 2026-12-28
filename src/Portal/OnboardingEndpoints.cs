using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Identity;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class OnboardingEndpoints
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    public static void MapOnboarding(this RouteGroupBuilder api)
    {
        api.MapGet("/organizations", OrganizationsAsync);
        var commands = api.MapGroup("").AddEndpointFilter(ValidateRequestAsync);
        var operatorCommands = commands.MapGroup("/operator/organizations").RequireAuthorization(Permission.InstallationManage);
        operatorCommands.MapPost("/", ProvisionAsync);
        operatorCommands.MapPost("/{slug}/owner-invitations", ReplaceOwnerInviteAsync);
        api.MapOrganization("/invitations").MapPost("", InviteAsync).RequirePermission(Permission.AccessManage).AddEndpointFilter(OrganizationAccess.SerializeAsync);
        commands.MapPost("/invitations/preview", PreviewAsync);
        commands.MapPost("/invitations/redeem", RedeemAsync);
    }

    internal static async ValueTask<object?> ValidateRequestAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        var antiforgery = http.RequestServices.GetRequiredService<IAntiforgery>();
        return await antiforgery.IsRequestValidAsync(http)
            ? await next(context)
            : Results.BadRequest(new { error = "Invalid request verification token." });
    }

    internal static IQueryable<Membership> MembershipsFor(PortalDb db, ClaimsPrincipal user)
    {
        var issuer = user.FindFirstValue(PortalFeature.IssuerClaim);
        var subject = user.FindFirstValue("sub");
        return db.Memberships.Where(x => x.Issuer == issuer && x.Subject == subject);
    }

    private static async Task<IResult> OrganizationsAsync(ClaimsPrincipal user, PortalDb db, CancellationToken ct)
    {
        var organizations = await (from membership in MembershipsFor(db, user)
            join org in db.Organizations on membership.OrganizationId equals org.Id
            orderby org.Name, org.Id
            select new { org, membership }).AsNoTracking().ToListAsync(ct);
        return Results.Ok(from row in organizations
            let rights = Rights.Of(row.membership)
            select new { row.org.Id, row.org.Name, row.org.Slug, Role = OrganizationAccess.Role(row.membership),
                CanBuild = rights.Contains(Permission.ImagesBuild), CanPublish = rights.Contains(Permission.ImagesPublish) });
    }

    private static async Task<IResult> ProvisionAsync(ProvisionRequest request, ClaimsPrincipal user,
        PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        var name = request.Name?.Trim();
        var slug = request.Slug?.Trim().ToLowerInvariant();
        var email = ParseEmail(request.OwnerEmail);
        if (name is not { Length: > 0 and <= 160 } || slug is not { Length: >= 3 and <= 80 } || !SlugPattern().IsMatch(slug) || email is null)
            return Results.BadRequest(new { error = "Enter an organization name, a slug using letters, digits and hyphens, and a valid email for the first owner." });
        if (await db.Organizations.AnyAsync(x => x.Slug == slug, ct)) return SlugTaken();

        var org = new Organization { Id = Guid.NewGuid(), Name = name, Slug = slug };
        var (invitation, token) = Issue(org.Id, email, [BuiltInRole.Owner], user, clock, isFirstOwner: true);
        db.AddRange(org, invitation);
        if (request.IncludeSampleProject is not false) db.Projects.Add(Seed.CreateSampleProject(org.Id));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            if (!await db.Organizations.AnyAsync(x => x.Slug == slug, ct)) throw;
            return SlugTaken();
        }
        return new InvitationResponse(db, invitation, org.Name, token);
    }

    private static async Task<IResult> ReplaceOwnerInviteAsync(string slug, InviteRequest request, ClaimsPrincipal user,
        PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        var email = ParseEmail(request.Email);
        slug = slug.Trim().ToLowerInvariant();
        if (email is null || slug.Length > 80 || !SlugPattern().IsMatch(slug))
            return Results.BadRequest(new { error = "Enter the organization slug and a valid email for the first owner." });
        var previous = await (from invite in db.Invitations
            join org in db.Organizations on invite.OrganizationId equals org.Id
            where org.Slug == slug && invite.IsFirstOwner && invite.RedeemedUtc == null && invite.RevokedUtc == null
            select new { Invitation = invite, org.Name }).SingleOrDefaultAsync(ct);
        if (previous is null)
            return Results.NotFound(new { error = "This organization has no first-owner invitation to replace." });

        var (replacement, token) = Issue(previous.Invitation.OrganizationId, email, [BuiltInRole.Owner], user, clock, isFirstOwner: true);
        previous.Invitation.RevokedUtc = replacement.CreatedUtc;
        db.Invitations.Add(replacement);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException)
        {
            return Results.Conflict(new { error = "This invitation just changed. Check its status and try again." });
        }
        return new InvitationResponse(db, replacement, previous.Name, token);
    }

    private static async Task<IResult> InviteAsync(Guid org, InviteRequest request, HttpContext http, PortalDb db, AccessControl access, CancellationToken ct)
    {
        if (OrganizationAccess.Roles(request.Role ?? OrganizationAccess.DeveloperName) is not { } roles)
            return Results.BadRequest(new { error = "Enter a valid email address and organization role." });
        var (invitation, token, refusal) = await access.InviteAsync(org, request.Email, roles, replace: false, evenIfMember: false, OrganizationAccess.Giver(http), ct);
        if (invitation is null) return refusal!.AsError();
        var organization = await db.Organizations.Where(row => row.Id == org).Select(row => row.Name).SingleAsync(ct);
        return new InvitationResponse(db, invitation, organization, token!);
    }

    internal static async Task<IResult> ResendAsync(Guid org, Guid invitation, HttpContext http, PortalDb db,
        AccessControl access, TimeProvider clock, CancellationToken ct)
    {
        var email = http.Features.Get<PortalHostServices>()!.Provider.GetRequiredService<InvitationEmail>();
        if (!email.Enabled) return Results.NotFound();
        var previous = await access.Pending(org).SingleOrDefaultAsync(row => row.Id == invitation, ct);
        if (previous is null) return NoLongerActive();
        if (await access.CheckAsync(org, previous.Roles, OrganizationAccess.Giver(http), ct) is { } refusal) return refusal.AsError();

        var organization = await db.Organizations.Where(row => row.Id == org).Select(row => row.Name).SingleAsync(ct);
        // Only a link from the server can make an owner of a member, so it stays one from the server.
        var by = previous.InvitedByIssuer == InstallationData.ByServer ? (previous.InvitedByIssuer, previous.InvitedBySubject) : Sender(http.User);
        var (replacement, token) = Issue(org, previous.Email, previous.Roles, by, clock.GetUtcNow().UtcDateTime, previous.IsFirstOwner, previous.NotForRegistration);
        previous.RevokedUtc = replacement.CreatedUtc;
        db.Invitations.Add(replacement);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return NoLongerActive(); }
        return new InvitationResponse(db, replacement, organization, token);
    }

    private static async Task<IResult> PreviewAsync(InviteToken request, ClaimsPrincipal user, PortalDb db,
        TimeProvider clock, CancellationToken ct)
    {
        var invitation = await FindAsync(request, db.Invitations, ct);
        var failure = Validate(invitation, user, clock.GetUtcNow().UtcDateTime);
        if (failure is not null) return failure;
        var org = await db.Organizations.FindAsync([invitation!.OrganizationId], ct);
        return Results.Ok(new { Organization = org!.Name, Role = OrganizationAccess.Describe(invitation.Roles), ExpiresUtc = DateTime.SpecifyKind(invitation.ExpiresUtc, DateTimeKind.Utc) });
    }

    private static async Task<IResult> RedeemAsync(InviteToken request, ClaimsPrincipal user, PortalDb db, IConfiguration configuration,
        TimeProvider clock, CancellationToken ct)
    {
        // A role that changes at this moment must also count for this new member.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await FindAsync(request, db.Invitations.AsNoTracking(), ct) is { } found) await Rights.LockAsync(db, found.OrganizationId, ct);
        var invitation = await FindAsync(request, db.Invitations, ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var failure = Validate(invitation, user, now);
        if (failure is not null) return failure;
        var issuer = user.FindFirstValue(PortalFeature.IssuerClaim)!;
        var subject = user.FindFirstValue("sub")!;
        var org = invitation!.OrganizationId;
        var member = await MembershipsFor(db, user).AsTracking().SingleOrDefaultAsync(x => x.OrganizationId == org, ct);
        // Signing in can make somebody a member because of a group, and then the invitation adds its roles.
        // With a role of their own, only the server still makes somebody an owner. In the portal, owners change a role themselves.
        if (member is { Roles.Length: > 0 } && (invitation.InvitedByIssuer != InstallationData.ByServer || Rights.IsOwner(member.Roles))) return AlreadyMember();
        if (invitation.NotForRegistration == configuration.Registration())
            return Results.Conflict(new { error = "This link is for when Packboat changes to another sign-in provider. Keep it, and open it again after that." });

        invitation.RedeemedUtc = now;
        invitation.RedeemedByIssuer = issuer;
        invitation.RedeemedBySubject = subject;
        if (member is not null) (member.Email, member.Revision) = (invitation.Email, member.Revision + 1);
        else db.Memberships.Add(member = new()
        {
            OrganizationId = org, Issuer = issuer, Subject = subject, Email = invitation.Email, DisplayName = OrganizationAccess.DisplayName(user)
        });
        member.Give(invitation.Roles, await AccessRules.ReadAsync(db, org, ct));
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await db.Invitations.AnyAsync(x => x.Id == invitation.Id && (x.RedeemedUtc != null || x.RevokedUtc != null), ct)) return NoLongerActive();
            if (await MembershipsFor(db, user).AnyAsync(x => x.OrganizationId == org, ct)) return AlreadyMember();
            throw;
        }
        return Results.Ok(new { OrganizationId = org });
    }

    /// <summary>Whoever controls the server controls Packboat, so it can always let an owner in. Also when nobody can sign in any more.</summary>
    /// <returns>The secret of the link.</returns>
    internal static async Task<string> InviteOwnerAsync(PortalDb db, Guid org, string? address, DateTime now, CancellationToken ct)
    {
        var email = ParseEmail(address) ?? throw new InvalidOperationException("Enter a valid email address.");
        var (invitation, token) = Issue(org, email, [BuiltInRole.Owner], (InstallationData.ByServer, "the server"), now);
        db.Invitations.Add(invitation);
        await db.SaveChangesAsync(ct);
        return token;
    }

    private static Task<OrganizationInvitation?> FindAsync(InviteToken request, IQueryable<OrganizationInvitation> invitations, CancellationToken ct) =>
        request.Token is { } token && IsInvitationToken(token)
            ? invitations.SingleOrDefaultAsync(x => x.TokenHash == Hash(token), ct)
            : Task.FromResult<OrganizationInvitation?>(null);

    private static IResult? Validate(OrganizationInvitation? invitation, ClaimsPrincipal user, DateTime now)
    {
        if (invitation is null) return Results.NotFound(new { error = "This invitation was not found. Request a new link from the sender." });
        if (invitation.RedeemedUtc is not null || invitation.RevokedUtc is not null || invitation.ExpiresUtc <= now) return NoLongerActive();
        if (!bool.TryParse(user.FindFirstValue("email_verified"), out var verified) || !verified ||
            !string.Equals(user.FindFirstValue("email"), invitation.Email, StringComparison.OrdinalIgnoreCase))
            return Results.Json(new { error = "Sign in with the verified email address that received this invitation." }, statusCode: 403);
        return null;
    }

    private static (OrganizationInvitation Invite, string Token) Issue(Guid org, string email,
        string[] roles, ClaimsPrincipal user, TimeProvider clock, bool isFirstOwner = false) =>
        Issue(org, email, roles, Sender(user), clock.GetUtcNow().UtcDateTime, isFirstOwner);

    private static (string Issuer, string Subject) Sender(ClaimsPrincipal user) => (user.FindFirstValue(PortalFeature.IssuerClaim)!, user.FindFirstValue("sub")!);

    internal static (OrganizationInvitation Invite, string Token) Issue(Guid org, string email, string[] roles, (string Issuer, string Subject) by, DateTime now, bool isFirstOwner = false, string? notFor = null)
    {
        var token = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        return (new OrganizationInvitation
        {
            Id = Guid.NewGuid(), OrganizationId = org, Email = email, Roles = roles, TokenHash = Hash(token), IsFirstOwner = isFirstOwner, NotForRegistration = notFor,
            InvitedByIssuer = by.Issuer, InvitedBySubject = by.Subject,
            CreatedUtc = now, ExpiresUtc = now + Lifetime
        }, token);
    }

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token)));

    internal static string? ParseEmail(string? input)
    {
        var email = input?.Trim();
        return email is { Length: > 0 and <= 254 } && MailAddress.TryCreate(email, out var parsed)
            && email == parsed.Address ? email : null;
    }

    private static bool IsInvitationToken(string? token) => token is { Length: 43 } && TokenPattern().IsMatch(token);

    private sealed class InvitationResponse(PortalDb db, OrganizationInvitation invite, string organization, string token)
        : IResult, IStatusCodeHttpResult
    {
        public int? StatusCode => StatusCodes.Status201Created;

        public async Task ExecuteAsync(HttpContext http)
        {
            // Execute after the owner authorization filter has committed the invitation.
            var host = http.Features.Get<PortalHostServices>()!.Provider;
            var delivery = host.GetRequiredService<InvitationEmail>();
            var sent = await delivery.SendAsync(db, invite, organization, token, http.RequestServices.GetService<IInvitationAccounts>(), http.RequestAborted);
            await Results.Json(new { invite.Id, invite.OrganizationId, invite.Email, Role = OrganizationAccess.Describe(invite.Roles),
                invite.ExpiresUtc, Token = sent ? null : token, EmailDelivery = !delivery.Enabled ? "manual" : sent ? "sent" : "unconfirmed" },
                statusCode: StatusCode).ExecuteAsync(http);
        }
    }

    private static IResult SlugTaken() => Results.Conflict(new { error = "This organization slug is already in use." });
    private static IResult AlreadyMember() => Results.Conflict(new { error = "This account already belongs to the organization." });
    private static IResult NoLongerActive() => Results.Json(new { error = "This invitation is no longer active. Request a new link from the sender." }, statusCode: 410);

    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z")]
    private static partial Regex SlugPattern();
    [GeneratedRegex(@"\A[A-Za-z0-9_-]{43}\z")]
    private static partial Regex TokenPattern();

    internal sealed record ProvisionRequest(string? Name, string? Slug, string? OwnerEmail, bool? IncludeSampleProject);
    internal sealed record InviteRequest(string? Email, string? Role);
    internal sealed record InviteToken(string? Token);
}
