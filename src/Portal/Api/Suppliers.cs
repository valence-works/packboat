using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal.Api;

/// <summary>The registries, package feeds and base images that projects use. Sending a registry or feed again gives it a new password.</summary>
internal static class Suppliers
{
    public static void MapSuppliers(this IEndpointRouteBuilder api)
    {
        var registries = api.MapGroup("/registries").WithTags("Registries");
        registries.MapGet("", async (HttpContext http, PortalDb db, CancellationToken ct) => Results.Ok(await RegistriesAsync(http, db, ct)))
            .RequirePermission(Permission.InfrastructureRead).WithSummary("Lists the registries for images").Produces<Registry[]>();
        registries.MapPost("", (SaveRegistry input, HttpContext http, PortalDb db, ResourceRegistration resources, CancellationToken ct) =>
                SaveAsync(NamedKind.Registry, input.Name, new(input.Title ?? input.Name, input.Address, input.Username, input.Password), http, db, resources, RegistriesAsync, row => row.Name, ct))
            .Saves<Registry>("Tries a registry that already exists and saves it, or gives it a new password");

        var feeds = api.MapGroup("/feeds").WithTags("Package feeds");
        feeds.MapGet("", async (HttpContext http, PortalDb db, CancellationToken ct) => Results.Ok(await FeedsAsync(http, db, ct)))
            .RequirePermission(Permission.InfrastructureRead).WithSummary("Lists the NuGet feeds that projects get packages from").Produces<Feed[]>();
        feeds.MapPost("", (SaveFeed input, HttpContext http, PortalDb db, ResourceRegistration resources, CancellationToken ct) =>
                SaveAsync(NamedKind.Feed, input.Name, new(input.Title ?? input.Name, input.Address, input.Username, input.Password), http, db, resources, FeedsAsync, row => row.Name, ct))
            .Saves<Feed>("Tries a NuGet feed and saves it, or gives it a new password");

        var images = api.MapGroup("/base-images").WithTags("Base images");
        images.MapGet("", async (HttpContext http, PortalDb db, CancellationToken ct) => Results.Ok((await ImagesAsync(http, db, ct)).Select(Describe)))
            .RequirePermission(Permission.InfrastructureRead).WithSummary("Lists the images that projects can start from").Produces<BaseImage[]>();
        images.MapPost("", SaveImageAsync).RequirePermission(Permission.InfrastructureManage).WithSummary("Lets projects start from a public image")
            .Produces<BaseImage>().Produces<BaseImage>(StatusCodes.Status201Created).Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict);
    }

    private static void Saves<T>(this RouteHandlerBuilder address, string summary) => address.RequirePermission(Permission.InfrastructureManage).WithSummary(summary)
        .Produces<T>().Produces<T>(StatusCodes.Status201Created).Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict, StatusCodes.Status503ServiceUnavailable);

    private static async Task<IResult> SaveAsync<T>(NamedKind kind, string? name, ResourceInput input, HttpContext http, PortalDb db, ResourceRegistration resources,
        Func<HttpContext, PortalDb, CancellationToken, Task<T[]>> list, Func<T, string> named, CancellationToken ct)
    {
        name ??= await http.FreeNameAsync(kind, input.Title);
        if (name is null || !ShortName.IsValid(name)) return PublicApi.InvalidName.AsResult();
        var organization = http.Caller().OrganizationId;
        if ((await http.NamesAsync(kind)).Find(row => row.Name == name) is { } known)
        {
            var row = await db.Resources.AsNoTracking().SingleAsync(row => row.OrganizationId == organization && row.Id == known.Id, ct);
            if (row.CloudConnectionId is not null) return Refusal.Conflict("name-taken", $"Packboat created the registry {name} itself, and needs no password for it.").AsResult();
            if (row.Address != input.Address?.Trim()) return Refusal.Conflict("other-address", $"{name} is {row.Address}. Projects use it, so its address can't change. Choose another name.").AsResult();
            if (input is { Username: null, Password: null }) return await AnswerAsync(StatusCodes.Status200OK);
            return await resources.RenewAsync(row, input, ct) is { } refusal ? refusal.AsResult() : await AnswerAsync(StatusCodes.Status200OK);
        }
        // An environment or registry that is on its way already has its name.
        if (await db.ShortNames.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Kind == kind && row.Name == name, ct) is { } taken)
            return await db.Resources.AnyAsync(row => row.OrganizationId == organization && row.Id == taken.TargetId, ct)
                ? Refusal.Conflict(AzureDeployments.Busy, $"Somebody else saved {name} at the same moment. Try again.").AsResult() : Refusal.Conflict("name-taken", $"Somebody asked for {name} in Azure. Choose another name.").AsResult();
        var added = await resources.AddAsync(organization, kind == NamedKind.Feed ? ResourceKind.Feed : ResourceKind.Registry, input, name, ct);
        return added.Refusal?.AsResult() ?? await AnswerAsync(StatusCodes.Status201Created);

        async Task<IResult> AnswerAsync(int status) => Results.Json((await list(http, db, ct)).Single(row => named(row) == name), statusCode: status);
    }

    private static async Task<IResult> SaveImageAsync(SaveBaseImage input, HttpContext http, PortalDb db, ResourceRegistration resources, CancellationToken ct)
    {
        var (image, title) = (input.Image?.Trim() ?? "", input.Title?.Trim());
        var rows = await ImagesAsync(http, db, ct);
        if (rows.Find(row => row.Address == image) is { } known)
            return title is null || title == known.Name ? Results.Ok(Describe(known)) : Refusal.Conflict("image-taken", $"{image} is in the list already, as {known.Name}.").AsResult();
        var (added, refusal) = await resources.AddAsync(http.Caller().OrganizationId, ResourceKind.BaseImage, new(title ?? Title(image, rows), image, null, null), null, ct);
        return added is null ? refusal!.AsResult() : Results.Json(Describe(added), statusCode: StatusCodes.Status201Created);
    }

    /// <summary>What the list in the portal calls an image when nobody said: its address, with a digest that people can read. The end says most, because that has the version.</summary>
    public static string Title(string image, List<WorkspaceResource> others)
    {
        const string digest = "@sha256:";
        var readable = image.IndexOf(digest, StringComparison.Ordinal) is >= 0 and var at ? image[..Math.Min(image.Length, at + digest.Length + 12)] : image;
        var end = readable[Math.Max(0, readable.Length - 90)..];
        var title = end;
        for (var number = 2; others.Exists(row => row.NameKey == title.ToUpperInvariant()); number++) title = $"{end} ({number})";
        return title;
    }

    private static BaseImage Describe(WorkspaceResource row) => new(row.Address, row.Name);

    // Compared outside the database, because SQL Server sees no difference between the tags RC1 and rc1.
    private static async Task<List<WorkspaceResource>> ImagesAsync(HttpContext http, PortalDb db, CancellationToken ct) =>
        [.. (await ResourcesAsync(http, db, ResourceKind.BaseImage, ct)).Values.OrderBy(row => row.NameKey, StringComparer.Ordinal)];

    private static async Task<Registry[]> RegistriesAsync(HttpContext http, PortalDb db, CancellationToken ct)
    {
        var connections = (await http.NamesAsync(NamedKind.Connection)).ToDictionary(row => row.Id, row => row.Name);
        // The names first, because the worker can add a registry in between.
        var names = await http.NamesAsync(NamedKind.Registry);
        var rows = await ResourcesAsync(http, db, ResourceKind.Registry, ct);
        return [.. names.Select(row => new Registry(row.Name, row.Title, rows[row.Id].Address, connections.GetValueOrDefault(rows[row.Id].CloudConnectionId ?? Guid.Empty)))];
    }

    private static async Task<Feed[]> FeedsAsync(HttpContext http, PortalDb db, CancellationToken ct)
    {
        var names = await http.NamesAsync(NamedKind.Feed);
        var rows = await ResourcesAsync(http, db, ResourceKind.Feed, ct);
        return [.. names.Select(row => new Feed(row.Name, row.Title, rows[row.Id].Address, rows[row.Id].Credential is not null))];
    }

    private static Task<Dictionary<Guid, WorkspaceResource>> ResourcesAsync(HttpContext http, PortalDb db, ResourceKind kind, CancellationToken ct)
    {
        var organization = http.Caller().OrganizationId;
        return db.Resources.AsNoTracking().Where(row => row.OrganizationId == organization && row.Kind == kind).ToDictionaryAsync(row => row.Id, ct);
    }
}
