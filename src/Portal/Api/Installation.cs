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
        organizations.MapPost("", CreateAsync).WithSummary("Makes an organization, and the first key for it").Produces<CreatedOrganization>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> CreateAsync(CreateOrganization input, HttpContext http, PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        // The pages of the portal need three characters.
        if (input.Name is not { Length: >= 3 } name || !ShortName.IsValid(name)) return Refusal.Invalid("invalid-name", $"Send a name with lowercase letters, digits and hyphens, from 3 to {ShortName.MaxLength} characters.").AsResult();
        var title = input.Title is null ? name : input.Title.Trim();
        if (title.Length is 0 or > 160 || title.Any(char.IsControl)) return Refusal.Invalid("invalid-title", "Enter a title of at most 160 characters.").AsResult();
        if (await IsTakenAsync()) return Taken();

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await People.WaitAsync(http, db, ct) is { } revoked) return revoked.AsResult();
        var organization = new Persistence.Organization { Id = Guid.NewGuid(), Name = title, Slug = name };
        db.Organizations.Add(organization);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            await tx.RollbackAsync(ct);
            // Somebody else was just faster.
            if (await IsTakenAsync()) return Taken();
            throw;
        }
        // Whoever makes an organization decides who owns it, so this key can do more there than its maker can elsewhere.
        var (key, refusal) = await Keys.CreateAsync(db, organization.Id, new("first-key", Role: BuiltInRole.Owner), Permission.All, http.Key().Name, clock.GetUtcNow().UtcDateTime, ct);
        if (key is null) return refusal!.AsResult();
        await tx.CommitAsync(ct);
        return Results.Json(new CreatedOrganization(new(name, title), key), statusCode: StatusCodes.Status201Created);

        Task<bool> IsTakenAsync() => db.Organizations.AnyAsync(row => row.Slug == name, ct);
        IResult Taken() => Refusal.Conflict("name-taken", $"There already is an organization {name}.").AsResult();
    }
}
