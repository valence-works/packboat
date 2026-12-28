using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>The one check on who may use an address of an organization.</summary>
internal static class Access
{
    private sealed record Required(string[] Permissions);
    private sealed record Granted(IReadOnlySet<string> Permissions);

    /// <summary>Starts the addresses of one organization. Only its members get in, and only with the permission that the address asks for.</summary>
    public static RouteGroupBuilder MapOrganization(this RouteGroupBuilder api, string path = "") =>
        api.MapGroup("/orgs/{org:guid}" + path).AddEndpointFilter(CheckAsync);

    /// <summary>Asks for all of these permissions. The request closest to the address counts, so an address can ask for something else than its group.</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder endpoints, params string[] permissions) where TBuilder : IEndpointConventionBuilder =>
        endpoints.WithMetadata(new Required(permissions));

    /// <summary>The permissions that an address asks for. Nothing when it forgot to ask.</summary>
    public static string[]? RequiredBy(Endpoint endpoint) => endpoint.Metadata.GetMetadata<Required>()?.Permissions;

    /// <summary>Whether the sender has a permission, for what an address shows or does only for some.</summary>
    public static bool Can(this HttpContext http, string permission) => ((Granted)http.Items[typeof(Granted)]!).Permissions.Contains(permission);

    public static Membership Member(this HttpContext http) => (Membership)http.Items[typeof(Membership)]!;

    public static IResult Forbidden() => Results.StatusCode(StatusCodes.Status403Forbidden);

    private static async ValueTask<object?> CheckAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        http.Response.Headers.CacheControl = "no-store";
        var db = http.RequestServices.GetRequiredService<PortalDb>();
        var org = Guid.Parse((string)http.Request.RouteValues["org"]!);
        Guid? project = http.Request.RouteValues["project"] is string id ? Guid.Parse(id) : null;
        var sender = await OnboardingEndpoints.MembershipsFor(db, http.User).AsNoTracking().Where(member => member.OrganizationId == org)
            .Select(member => new
            {
                Member = member,
                Maintains = db.ProjectMaintainers.Any(row => row.OrganizationId == org && row.ProjectId == project && row.MemberId == member.Id)
            }).SingleOrDefaultAsync(http.RequestAborted);
        if (sender is null) return Results.NotFound();

        var granted = new Granted(Rights.Of(sender.Member, sender.Maintains));
        var required = RequiredBy(http.GetEndpoint()!);
        // An address that forgot to ask for a permission stays closed.
        if (required is not { Length: > 0 } || !required.All(granted.Permissions.Contains)) return Forbidden();
        if (!HttpMethods.IsGet(http.Request.Method) && !await http.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(http))
            return Results.BadRequest(new { error = "Invalid request verification token." });

        http.Items[typeof(Membership)] = sender.Member;
        http.Items[typeof(Granted)] = granted;
        return await next(context);
    }
}
