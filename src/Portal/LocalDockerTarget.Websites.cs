using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Nuplane.Portal.Persistence;
using static Nuplane.Portal.OciRuntimeEndpoints;

namespace Nuplane.Portal;

internal sealed partial class LocalDockerTarget
{
    internal static void MapWebsites(RouteGroupBuilder operations)
    {
        static LocalDockerTarget? Docker(HttpContext http) => http.Items[typeof(IApplicationTarget)] as LocalDockerTarget;
        operations.MapGet("/websites", (Guid org, HttpContext http, CancellationToken ct) =>
            Docker(http)?.WebsitesAsync(org, ct) ?? Task.FromResult(Results.NotFound()));
        var changes = operations.MapGroup("/websites").RequirePermission(Permission.ApplicationsDeploy);
        changes.MapPost("/review", (Guid org, WebsiteEdit edit, HttpContext http, CancellationToken ct) =>
            Docker(http)?.WebsiteAsync(org, edit, null, http, ct) ?? Task.FromResult(Results.NotFound()));
        changes.MapPost("", (Guid org, ApplyApplication input, HttpContext http, CancellationToken ct) =>
            Docker(http)?.WebsiteAsync(org, null, input, http, ct) ?? Task.FromResult(Results.NotFound()));
    }

    private Task<IResult> WebsitesAsync(Guid org, CancellationToken ct) =>
        runner.ForwardAsync<WebsiteDirectory>(org, Slot, HttpMethod.Get, "websites", null, Results.Ok, ct);

    private Task<IResult> WebsiteAsync(Guid org, WebsiteEdit? edit, ApplyApplication? input, HttpContext http, CancellationToken ct)
    {
        var protector = Tickets(org, http, protection).CreateProtector("local-website.v1").ToTimeLimitedDataProtector();
        WebsitePlan? approved = null;
        if (input is not null)
        {
            if (input.Ticket is not { Length: >0 and <= 32768 }) return Task.FromResult(Invalid("Review the website first."));
            try { approved = PortalJson.Decode<WebsitePlan>(protector.Unprotect(input.Ticket)); }
            catch (CryptographicException) { return Task.FromResult(Invalid("The website review expired. Review again.")); }
        }
        return runner.ForwardAsync<WebsiteResult>(org, Slot, HttpMethod.Post, "websites",
            new WebsiteCommand(approved?.Edit ?? edit!, approved), result =>
            {
                if (result.Plan is not { } plan) return Results.Conflict(new { error = result.Error });
                return approved is null ? Results.Ok(new { plan, ticket = protector.Protect(PortalJson.Encode(plan), TimeSpan.FromMinutes(15)) })
                    : Results.Ok(result.Directory);
            }, ct);
    }
}
