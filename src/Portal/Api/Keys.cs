using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal.Api;

/// <summary>Makes, lists and revokes keys, for the API and for the packboat command.</summary>
internal static class Keys
{
    private static readonly TimeSpan Normal = TimeSpan.FromDays(365), Powerful = TimeSpan.FromDays(90);

    public static void MapKeys(this IEndpointRouteBuilder api)
    {
        api.MapGet("/me", MeAsync).RequirePermission().WithSummary("Shows which key you use and what it may do").Produces<Me>().Refuses(StatusCodes.Status404NotFound);
        var keys = api.MapGroup("/keys").WithTags("Keys").RequirePermission(Permission.AccessManage);
        keys.MapGet("", async (HttpContext http, PortalDb db, CancellationToken ct) => Results.Ok(await ListAsync(db, http.Caller().OrganizationId, ct)))
            .WithSummary("Lists the keys of the organization that aren't revoked").Produces<Key[]>();
        keys.MapPost("", PostAsync).WithSummary("Makes a key").Produces<CreatedKey>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict);
        keys.MapDelete("/{name}", DeleteAsync).WithSummary("Revokes a key at once").Produces(StatusCodes.Status204NoContent).Refuses(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> MeAsync(HttpContext http, PortalDb db, CancellationToken ct)
    {
        if (http.Caller().Key is not { } key) return new Refusal(StatusCodes.Status404NotFound, "no-key", "You are signed in as a person, without a key.").AsResult();
        var organization = await db.Organizations.AsNoTracking().SingleAsync(row => row.Id == key.OrganizationId, ct);
        return Results.Ok(new Me(new(organization.Slug, organization.Name), (await DescribeAsync(db, key.OrganizationId, [key], ct)).Single()));
    }

    private static async Task<IResult> PostAsync(CreateKey input, HttpContext http, PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        CreatedKey? created = null;
        var refusal = await People.ChangeAsync(http, db, async maker =>
        {
            (created, var refused) = await CreateAsync(db, maker.Organization, input, maker.Giver.Permissions, http.Caller().Name, clock.GetUtcNow().UtcDateTime, ct);
            return refused;
        }, ct);
        return refusal?.AsResult() ?? Results.Json(created, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> DeleteAsync(string name, HttpContext http, PortalDb db, TimeProvider clock, CancellationToken ct) =>
        (await People.ChangeAsync(http, db, async sender =>
            // Also a key that may do more than the sender. One that leaked has to stop fast.
            await RevokeAsync(db, sender.Organization, name, clock.GetUtcNow().UtcDateTime, ct) ? null : new(StatusCodes.Status404NotFound, "unknown-key", $"There is no key {name}."), ct))?.AsResult() ?? Results.NoContent();

    public static async Task<Key[]> ListAsync(PortalDb db, Guid organization, CancellationToken ct) =>
        await DescribeAsync(db, organization, await Active(db, organization).AsNoTracking().OrderBy(row => row.Name).ToListAsync(ct), ct);

    public static async Task<bool> RevokeAsync(PortalDb db, Guid organization, string name, DateTime now, CancellationToken ct) =>
        await Active(db, organization).Where(row => row.Name == name).ExecuteUpdateAsync(set => set.SetProperty(row => row.RevokedUtc, now), ct) > 0;

    /// <summary>Nobody can give a permission that they don't have.</summary>
    public static async Task<(CreatedKey? Created, Refusal? Refusal)> CreateAsync(PortalDb db, Guid organization, CreateKey input, IReadOnlyCollection<string> own, string maker,
        DateTime now, CancellationToken ct)
    {
        if (input.Name is null || !ShortName.IsValid(input.Name))
            return Invalid("invalid-name", "Name the key with lowercase letters, digits and hyphens, at most 60 characters.");
        var (grant, refusal) = input.Role is { } role ? await FromRoleAsync(db, organization, role, input, own, ct)
            : await Grant.ReadAsync(db, organization, "key", input.Permissions, input.Projects, input.Environments, own, ct);
        if (grant is null) return (null, refusal);

        var powerful = grant.Permissions.Intersect(Grant.Powerful).Any();
        var expires = input.ExpiresAt?.UtcDateTime ?? now + (powerful ? Powerful : Normal);
        if (expires <= now) return Invalid("invalid-expiry", "Let the key expire in the future.");
        if (powerful && expires > now + Powerful)
            return Invalid("invalid-expiry", $"A key with {string.Join(" or ", Grant.Powerful)} lasts {Powerful.Days} days at most.");

        var taken = new Refusal(StatusCodes.Status409Conflict, "name-taken", $"There already is a key {input.Name}.");
        if (await IsTakenAsync()) return (null, taken);
        var id = Guid.NewGuid();
        var (secret, hash) = KeySecret.Create(id);
        var key = new ApiKey { Id = id, OrganizationId = organization, Name = input.Name, SecretHash = hash, Permissions = grant.Permissions, Projects = grant.Projects, Environments = grant.Environments,
            CreatedBy = maker, CreatedUtc = now, ExpiresUtc = expires };
        db.ApiKeys.Add(key);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            // Somebody else was just faster.
            if (await IsTakenAsync()) return (null, taken);
            throw;
        }
        return (new((await DescribeAsync(db, organization, [key], ct)).Single(), secret), null);

        Task<bool> IsTakenAsync() => Active(db, organization).AnyAsync(row => row.Name == input.Name, ct);
        static (CreatedKey?, Refusal?) Invalid(string code, string message) => (null, new(StatusCodes.Status400BadRequest, code, message));
    }

    private static IQueryable<ApiKey> Active(PortalDb db, Guid organization) => db.ApiKeys.Where(row => row.OrganizationId == organization && row.RevokedUtc == null);

    /// <summary>Copies what a role allows. The key keeps that when the role changes later.</summary>
    private static async Task<(Grant? Grant, Refusal? Refusal)> FromRoleAsync(PortalDb db, Guid organization, string name, CreateKey input, IReadOnlyCollection<string> own, CancellationToken ct)
    {
        if (input.Permissions is not null) return (null, Refusal.Invalid("role-and-permissions", "Choose a role or permissions, not both."));
        var roles = await People.RolesAsync(db, organization, ct);
        if (roles.FirstOrDefault(row => row.Name == name) is not { } role)
            return (null, Refusal.Invalid("unknown-role", $"There is no role {name}. These exist: {string.Join(", ", roles.Select(row => row.Name))}."));
        if (role.Projects is not null && input.Projects is not null || role.Environments is not null && input.Environments is not null)
            return (null, Refusal.Invalid("invalid-limit", $"The role {name} already says which {(role.Projects is not null && input.Projects is not null ? "projects" : "environments")} it reaches. Leave that out."));
        return await Grant.ReadAsync(db, organization, "key", role.Permissions, input.Projects ?? role.Projects, input.Environments ?? role.Environments, own, ct);
    }

    private static async Task<Key[]> DescribeAsync(PortalDb db, Guid organization, List<ApiKey> keys, CancellationToken ct)
    {
        var projects = await Grant.NamesAsync(db, organization, NamedKind.Project, keys.Select(key => key.Projects), ct);
        var environments = await Grant.NamesAsync(db, organization, NamedKind.Environment, keys.Select(key => key.Environments), ct);
        return [.. keys.Select(key => new Key(key.Name, KeySecret.Start(key.Id), key.Permissions, projects(key.Projects), environments(key.Environments),
            key.CreatedBy, Reading.Utc(key.CreatedUtc), Reading.Utc(key.ExpiresUtc), key.LastUsedUtc is { } used ? Reading.Utc(used) : null))];
    }
}
