using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal.Api;

/// <summary>Makes, lists and revokes keys, for the API and for the packboat command.</summary>
internal static partial class Keys
{
    private static readonly TimeSpan Normal = TimeSpan.FromDays(365), Powerful = TimeSpan.FromDays(90);
    private static readonly string[] PowerfulPermissions = [Permission.AccessManage, Permission.InstallationManage];
    // What these change belongs to the whole organization, so a limit would promise something that it can't do.
    private static readonly string[] UnlimitedPermissions = [.. PowerfulPermissions, Permission.InfrastructureManage];

    public static void MapKeys(this IEndpointRouteBuilder api)
    {
        api.MapGet("/me", MeAsync).RequirePermission().WithSummary("Shows which key you use and what it may do").Produces<Me>();
        var keys = api.MapGroup("/keys").WithTags("Keys").RequirePermission(Permission.AccessManage);
        keys.MapGet("", async (HttpContext http, PortalDb db, CancellationToken ct) => Results.Ok(await ListAsync(db, http.Key().OrganizationId, ct)))
            .WithSummary("Lists the keys of the organization that aren't revoked").Produces<Key[]>();
        keys.MapPost("", PostAsync).WithSummary("Makes a key").Produces<CreatedKey>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict);
        keys.MapDelete("/{name}", DeleteAsync).WithSummary("Revokes a key at once").Produces(StatusCodes.Status204NoContent).Refuses(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> MeAsync(HttpContext http, PortalDb db, CancellationToken ct)
    {
        var key = http.Key();
        var organization = await db.Organizations.AsNoTracking().SingleAsync(row => row.Id == key.OrganizationId, ct);
        return Results.Ok(new Me(new(organization.Slug, organization.Name), (await DescribeAsync(db, key.OrganizationId, [key], ct)).Single()));
    }

    private static async Task<IResult> PostAsync(NewKey input, HttpContext http, PortalDb db, TimeProvider clock, CancellationToken ct)
    {
        var maker = http.Key();
        var (created, refusal) = await CreateAsync(db, maker.OrganizationId, input, maker.Permissions, maker.Name, clock.GetUtcNow().UtcDateTime, ct);
        return refusal?.AsResult() ?? Results.Json(created, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> DeleteAsync(string name, HttpContext http, PortalDb db, TimeProvider clock, CancellationToken ct) =>
        await RevokeAsync(db, http.Key().OrganizationId, name, clock.GetUtcNow().UtcDateTime, ct) ? Results.NoContent()
            : new Refusal(StatusCodes.Status404NotFound, "unknown-key", $"There is no key {name}.").AsResult();

    public static async Task<Key[]> ListAsync(PortalDb db, Guid organization, CancellationToken ct) =>
        await DescribeAsync(db, organization, await Active(db, organization).AsNoTracking().OrderBy(row => row.Name).ToListAsync(ct), ct);

    public static async Task<bool> RevokeAsync(PortalDb db, Guid organization, string name, DateTime now, CancellationToken ct) =>
        await Active(db, organization).Where(row => row.Name == name).ExecuteUpdateAsync(set => set.SetProperty(row => row.RevokedUtc, now), ct) > 0;

    /// <summary>Nobody can give a permission that they don't have.</summary>
    public static async Task<(CreatedKey? Created, Refusal? Refusal)> CreateAsync(PortalDb db, Guid organization, NewKey input, string[] own, string maker,
        DateTime now, CancellationToken ct)
    {
        if (input.Name is not { Length: <= 60 } || !NamePattern().IsMatch(input.Name))
            return Invalid("invalid-name", "Name the key with lowercase letters, digits and hyphens, at most 60 characters.");
        string[] permissions = [.. (input.Permissions ?? []).Distinct().OrderBy(permission => Array.IndexOf(Permission.All, permission))];
        if (permissions.Length == 0) return Invalid("no-permissions", "Give the key at least one permission.");
        if (permissions.Except(Permission.All).ToArray() is { Length: > 0 } unknown)
            return Invalid("unknown-permission", $"There is no permission {string.Join(" or ", unknown)}. These exist: {string.Join(", ", Permission.All)}.");
        if (permissions.Except(own).ToArray() is { Length: > 0 } missing) return (null, KeySignIn.MissingPermission(missing));

        var powerful = permissions.Intersect(PowerfulPermissions).Any();
        var expires = input.ExpiresAt?.UtcDateTime ?? now + (powerful ? Powerful : Normal);
        if (expires <= now) return Invalid("invalid-expiry", "Let the key expire in the future.");
        if (powerful && expires > now + Powerful)
            return Invalid("invalid-expiry", $"A key with {string.Join(" or ", PowerfulPermissions)} lasts {Powerful.Days} days at most.");

        if ((input.Projects ?? input.Environments) is not null && permissions.Intersect(UnlimitedPermissions).ToArray() is { Length: > 0 } wide)
            return Invalid("invalid-limit", $"{string.Join(" and ", wide)} {(wide.Length == 1 ? "covers" : "cover")} the whole organization. Choose other permissions, or don't limit the key.");
        var (projects, refusal) = await LimitAsync(db, organization, NamedKind.Project, input.Projects, own.Contains(Permission.ProjectsRead), ct);
        if (refusal is not null) return (null, refusal);
        (var environments, refusal) = await LimitAsync(db, organization, NamedKind.Environment, input.Environments, own.Contains(Permission.InfrastructureRead), ct);
        if (refusal is not null) return (null, refusal);

        var taken = new Refusal(StatusCodes.Status409Conflict, "name-taken", $"There already is a key {input.Name}.");
        if (await IsTakenAsync()) return (null, taken);
        var id = Guid.NewGuid();
        var (secret, hash) = KeySecret.Create(id);
        var key = new ApiKey { Id = id, OrganizationId = organization, Name = input.Name, SecretHash = hash, Permissions = permissions, Projects = projects, Environments = environments,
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

    /// <param name="names">Null for a key without this limit.</param>
    /// <param name="mayRead">Whether the maker of the key may see which names exist.</param>
    private static async Task<(Guid[]? Ids, Refusal? Refusal)> LimitAsync(PortalDb db, Guid organization, NamedKind kind, string[]? names, bool mayRead, CancellationToken ct)
    {
        if (names is null) return (null, null);
        var word = kind.ToString().ToLowerInvariant();
        // Somebody whose list turned out empty would otherwise get a key without a limit.
        if (names.Length == 0) return (null, new(StatusCodes.Status400BadRequest, "invalid-limit", $"Name at least one {word}, or leave the list out."));
        var known = (await Names.ReadAsync(db, organization, kind, ct)).ToDictionary(row => row.Name, row => row.Id);
        var unknown = names.Where(name => name is null || !known.ContainsKey(name)).ToArray();
        return unknown.Length > 0 ? (null, new(StatusCodes.Status400BadRequest, "unknown-" + word, $"There is no {word} {string.Join(" or ", unknown)}." +
                (!mayRead ? "" : known.Count == 0 ? " There are none yet." : $" These exist: {string.Join(", ", known.Keys)}.")))
            : ([.. names.Distinct().Select(name => known[name])], null);
    }

    private static async Task<Key[]> DescribeAsync(PortalDb db, Guid organization, List<ApiKey> keys, CancellationToken ct)
    {
        var projects = await ReadAsync(NamedKind.Project, keys.Any(key => key.Projects is not null));
        var environments = await ReadAsync(NamedKind.Environment, keys.Any(key => key.Environments is not null));
        return [.. keys.Select(key => new Key(key.Name, KeySecret.Start(key.Id), key.Permissions, Named(projects, key.Projects), Named(environments, key.Environments),
            key.CreatedBy, Reading.Utc(key.CreatedUtc), Reading.Utc(key.ExpiresUtc), key.LastUsedUtc is { } used ? Reading.Utc(used) : null))];

        async Task<List<Named>> ReadAsync(NamedKind kind, bool needed) => needed ? await Names.ReadAsync(db, organization, kind, ct) : [];
        static string[]? Named(List<Named> names, Guid[]? limit) => limit is null ? null : [.. names.Where(row => limit.Contains(row.Id)).Select(row => row.Name)];
    }

    [GeneratedRegex(@"\A[a-z0-9]+(?:-[a-z0-9]+)*\z")]
    private static partial Regex NamePattern();
}
