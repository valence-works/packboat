using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class OciRuntimeEndpoints
{
    private sealed record SaveDescriptor(string SourceId, string Revision, bool Replace, JsonElement Image);

    private static async Task<IResult> SaveDescriptorAsync(Guid org, SaveDescriptor draft, HttpContext http,
        LocalBerthClient runner, OciRegistry registries, PortalDb db, IConfiguration config, CancellationToken ct)
    {
        if (http.Items[typeof(Membership)] is not Membership { Role: MembershipRole.Owner })
            return Results.StatusCode(403);
        if (config["Composer:Directory"] is not {Length: > 0} || TargetForCatalog(http) is not LocalDockerTarget)
            return Results.NotFound();
        ComposerCatalog.Image? image;
        try { image = draft.Image.ValueKind == JsonValueKind.Object
            ? draft.Image.Deserialize<ComposerCatalog.Image>(ComposerCatalog.Format) : null; }
        catch (JsonException) { image = null; }
        if (image is null || image.Resource is not null || image.Gallery is not null)
            return Results.BadRequest(new { error = "Choose an ordinary image descriptor without credentials or runtime instructions." });
        if (image.Error() is { } problem) return Results.BadRequest(new { error = problem });

        var sources = await SourcesAsync(org, runner, db, config, ct);
        var selected = new SelectImage(draft.SourceId, image.Repository, image.Digest, Guid.NewGuid(), "Descriptor", null, null);
        return await ResolveImageAsync(org, selected, http, runner, registries, db, config, ct, null, launch =>
        {
            if (launch.Source is not { } source || source.Registry != image.Registry ||
                source.Repository != image.Repository || source.SourceDigest != image.Digest)
                return Results.Conflict(new {error = "The inspected image does not match the descriptor."});
            var next = ComposerCatalog.Save(config, org, draft.Revision, image, draft.Replace);
            return Results.Ok(new { composerRevision = next.Revision, composer = next.Discover(sources) });
        });
    }

    private static IApplicationTarget? TargetForCatalog(HttpContext http) => http.Items[typeof(IApplicationTarget)] as IApplicationTarget;
}
