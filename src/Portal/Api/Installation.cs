using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Organization = Packboat.Client.Organization;

namespace Nuplane.Portal.Api;

/// <summary>What belongs to the whole Packboat instead of to one organization.</summary>
internal static class InstallationApi
{
    public static void MapInstallation(this IEndpointRouteBuilder api)
    {
        api.MapGet("/installation", async (IConfiguration configuration, BackupWarning backup, CancellationToken ct) => Results.Ok(new Installation(
                configuration["Portal:Version"] is { Length: > 0 } version ? version : null, configuration.GetValue("Portal:Website", true), await backup.ReadAsync(ct))))
            .WithTags("Installation").RequirePermission(Permission.InstallationManage).WithSummary("Shows the version of Packboat, and whether its backup works").Produces<Installation>();

        var organizations = api.MapGroup("/organizations").WithTags("Installation").RequirePermission(Permission.InstallationManage);
        organizations.MapGet("", async (PortalDb db, CancellationToken ct) =>
                Results.Ok(await db.Organizations.AsNoTracking().OrderBy(row => row.Name).ThenBy(row => row.Slug).Select(row => new Organization(row.Slug, row.Name)).ToListAsync(ct)))
            .WithSummary("Lists all organizations").Produces<Organization[]>();
        organizations.MapPost("", CreateAsync).WithSummary("Makes an organization, and the first key for it or an invitation for its owner").Produces<CreatedOrganization>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict);
        organizations.MapPost("/{name}/first-owner", InviteFirstOwnerAsync).WithSummary("Invites another first owner, as long as nobody accepted the first invitation").Produces<CreatedInvitation>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> CreateAsync(CreateOrganization input, HttpContext http, PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        // The pages of the portal need three characters.
        if (input.Name is not { Length: >= 3 } name || !ShortName.IsValid(name)) return Refusal.Invalid("invalid-name", $"Send a name with lowercase letters, digits and hyphens, from 3 to {ShortName.MaxLength} characters.").AsResult();
        var title = input.Title is null ? name : input.Title.Trim();
        if (title.Length is 0 or > 160 || title.Any(char.IsControl)) return Refusal.Invalid("invalid-title", "Enter a title of at most 160 characters.").AsResult();
        var owner = OnboardingEndpoints.ParseEmail(input.Owner);
        if (input.Owner is not null && owner is null) return InvalidEmail.AsResult();
        if (owner is not null && http.RequestServices.GetService<InvitationEmail>() is null) return People.NoWebsite.AsResult();
        if (await IsTakenAsync()) return Taken();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Rights.LockAsync(db, http.Caller().OrganizationId, ct);
        if ((await People.AgainAsync(http, db, [Permission.InstallationManage], ct)).Refusal is { } late) return late.AsResult();
        var organization = new Persistence.Organization { Id = Guid.NewGuid(), Name = title, Slug = name };
        db.Organizations.Add(organization);
        if (input.SampleProject) db.Projects.Add(Seed.CreateSampleProject(organization.Id));
        var invited = owner is null ? default : OnboardingEndpoints.Issue(organization.Id, owner, [BuiltInRole.Owner], http.Caller().Account, clock.GetUtcNow().UtcDateTime, isFirstOwner: true);
        if (owner is not null) db.Invitations.Add(invited.Invite);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            // Somebody else was just faster.
            if (await IsTakenAsync()) return Taken();
            throw;
        }
        if (owner is not null)
        {
            await tx.CommitAsync(ct);
            return Results.Json(new CreatedOrganization(new(name, title), null, await People.SendAsync(http, db, invited.Invite, invited.Token, ct)), statusCode: StatusCodes.Status201Created);
        }
        // Whoever makes an organization decides who owns it, so this key can do more there than its maker can elsewhere.
        var (key, refusal) = await Keys.CreateAsync(db, organization.Id, new("first-key", Role: BuiltInRole.Owner), Permission.All, http.Caller().Name, clock.GetUtcNow().UtcDateTime, ct);
        if (key is null) return refusal!.AsResult();
        await tx.CommitAsync(ct);
        return Results.Json(new CreatedOrganization(new(name, title), key, null), statusCode: StatusCodes.Status201Created);

        Task<bool> IsTakenAsync() => db.Organizations.AnyAsync(row => row.Slug == name, ct);
        IResult Taken() => Refusal.Conflict("name-taken", $"There already is an organization {name}.").AsResult();
    }

    private static async Task<IResult> InviteFirstOwnerAsync(string name, InviteFirstOwner input, HttpContext http, PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        if (OnboardingEndpoints.ParseEmail(input.Email) is not { } email) return InvalidEmail.AsResult();
        if (http.RequestServices.GetService<InvitationEmail>() is null) return People.NoWebsite.AsResult();
        if (await db.Organizations.AsNoTracking().SingleOrDefaultAsync(row => row.Slug == name, ct) is not { } organization)
            return new Refusal(StatusCodes.Status404NotFound, "unknown-organization", $"There is no organization {name}.").AsResult();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Rights.LockAsync(db, organization.Id, ct);
        if ((await People.AgainAsync(http, db, [Permission.InstallationManage], ct)).Refusal is { } late) return late.AsResult();
        var now = clock.GetUtcNow().UtcDateTime;
        // An expired one too, because this is how an organization that nobody joined gets another chance.
        if (await db.Invitations.Where(row => row.OrganizationId == organization.Id && row.IsFirstOwner && row.RedeemedUtc == null && row.RevokedUtc == null)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.RevokedUtc, now), ct) == 0)
            return Refusal.Conflict("no-first-owner", $"Nobody is invited as the first owner of {name}. Its owners invite others themselves.").AsResult();
        var (invitation, token) = OnboardingEndpoints.Issue(organization.Id, email, [BuiltInRole.Owner], http.Caller().Account, now, isFirstOwner: true);
        db.Invitations.Add(invitation);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Results.Json(await People.SendAsync(http, db, invitation, token, ct), statusCode: StatusCodes.Status201Created);
    }

    private static readonly Refusal InvalidEmail = Refusal.Invalid("invalid-email", "Enter a valid email address.");
}
