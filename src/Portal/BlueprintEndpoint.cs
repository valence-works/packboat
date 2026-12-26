using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static class BlueprintEndpoint
{
    internal static async Task<IResult> ReadAsync(Guid id, Guid? deployment, HttpContext http, PortalDb db, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        var project = BuildEndpoints.Project(http);
        var successful = db.Operations.AsNoTracking().Where(op => op.OrganizationId == project.OrganizationId &&
            op.ProjectId == project.Id && op.Status == OperationStatus.Succeeded);
        var chain = await (from publication in successful
            join build in successful on publication.ParentId equals (Guid?)build.Id
            join plan in successful on build.ParentId equals (Guid?)plan.Id
            where publication.Id == id && publication.Kind == OperationKind.Publish && build.Kind == OperationKind.Build &&
                plan.Kind == OperationKind.Plan && publication.PackageId == build.PackageId && build.PackageId == plan.PackageId
            select new { Publication = publication.ResultJson, BuildId = build.Id, PlanId = plan.Id,
                Plan = plan.ResultJson, Input = plan.InputJson }).SingleOrDefaultAsync(ct);
        if (chain?.Publication is null || chain.Plan is null) return Results.NotFound();
        var published = PortalJson.Decode<OperationResult>(chain.Publication);
        var planned = PortalJson.Decode<OperationResult>(chain.Plan);
        if (published.Digest is not { } digest || !ContainerRegistryReleases.IsDigest(digest) ||
            published.Image is not { } image || !image.EndsWith("@" + digest, StringComparison.Ordinal) ||
            planned.Plan is not { } manifest) return Results.NotFound();
        var input = PortalJson.Decode<OperationInput>(chain.Input);
        var rootId = input.NuGetId;
        if (Property(manifest, "packages") is { ValueKind: JsonValueKind.Array } packages)
            foreach (var package in packages.EnumerateArray())
                if (String(package, "id") is { } displayId && string.Equals(displayId, rootId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(String(package, "version"), input.Version, StringComparison.OrdinalIgnoreCase))
                {
                    rootId = displayId;
                    break;
                }
        DeploymentReceipt? receipt = null;
        if (deployment is { } operationId)
        {
            if (!http.Can(Permission.InfrastructureManage)) return Access.Forbidden();
            var row = await db.CloudOperations.AsNoTracking().SingleOrDefaultAsync(op => op.OrganizationId == project.OrganizationId &&
                op.Id == operationId && op.Kind == CloudOperationKind.Deployment, ct);
            if (row is null) return Results.NotFound();
            var selected = PortalJson.Decode<DeploymentInput>(row.Input);
            if (selected.ProjectId != project.Id || selected.PublicationId != id || selected.Image != image || selected.Digest != digest)
                return Results.NotFound();
            receipt = new(row.Id, row.Status.ToString(), row.Result is null ? null : PortalJson.Decode<DeploymentResult>(row.Result).Revision);
        }
        using var settings = JsonDocument.Parse(input.ShellSettings);
        var shells = ReadShells(Property(Property(settings.RootElement, "CShells"), "Shells"));
        var endpoints = from shell in shells
            from route in planned.DeclaredRoutes ?? []
            where shell.Features.Contains(route.Feature, StringComparer.OrdinalIgnoreCase)
            select new { Shell = shell.Name, route.Feature, route.Method, PackageId = route.PackageId ?? rootId,
                Path = "/" + string.Join('/', new[] { shell.Path?.Trim('/'), route.Path.Trim('/') }.Where(part => !string.IsNullOrEmpty(part))) };
        return Results.Ok(new { PublicationId = id, chain.BuildId, chain.PlanId, Image = image, Digest = digest,
            Package = new { Id = rootId, input.Version, input.Sha512 },
            Packages = input.DirectPackages().Select(p => new { Id = p.NuGetId == input.NuGetId ? rootId : p.NuGetId, p.Version, p.Sha512 }),
            Platform = String(manifest, "platform"), BaseImageDigest = String(manifest, "baseImageDigest"),
            SettingsHash = String(manifest, "shellSettingsSha256"), Shells = shells, Endpoints = endpoints, planned.DeclaredRoutes,
            Deployment = receipt });
    }

    private static Shell[] ReadShells(JsonElement shells) => shells.ValueKind != JsonValueKind.Object ? [] :
        shells.EnumerateObject().Select(shell =>
        {
            var features = Property(shell.Value, "Features");
            var enabled = features.ValueKind == JsonValueKind.Object ? features.EnumerateObject()
                .Where(entry => entry.Value.ValueKind is JsonValueKind.True or JsonValueKind.Object).Select(entry => entry.Name).ToArray() : [];
            var routing = Property(Property(shell.Value, "Configuration"), "WebRouting");
            return new Shell(shell.Name, String(routing, "Path"), enabled);
        }).ToArray();

    private static JsonElement Property(JsonElement parent, string name)
    {
        if (parent.ValueKind == JsonValueKind.Object)
            foreach (var item in parent.EnumerateObject())
                if (string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)) return item.Value;
        return default;
    }
    private static string? String(JsonElement parent, string name) =>
        Property(parent, name) is { ValueKind: JsonValueKind.String } element ? element.GetString() : null;
    private sealed record Shell(string Name, string? Path, string[] Features);
    private sealed record DeploymentReceipt(Guid Id, string Status, string? Revision);
}
