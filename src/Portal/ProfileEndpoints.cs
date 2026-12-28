using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static class ProfileEndpoints
{
    internal sealed record Review(Guid[]? PackageIds, JsonElement ShellSettings, int ProjectRevision, Guid? ProfilePlanId);

    internal static async Task<IResult> ReadAsync(Guid? planId, HttpContext http, PortalDb db, ConfiguredFeed feed, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        var operations = BuildEndpoints.ProjectOperations(db, project);
        var plans = operations.Where(row => row.Kind == OperationKind.Plan);
        var sourceId = planId ?? project.ProfilePlanId;
        var plan = sourceId.HasValue ? await operations.SingleOrDefaultAsync(row => row.Id == sourceId, ct)
            : await plans.Where(row => row.AutomaticBaselineId == null).OrderByDescending(row => row.CreatedUtc).ThenByDescending(row => row.Id).FirstOrDefaultAsync(ct);
        if (plan?.Kind == OperationKind.Publish) plan = await operations.SingleOrDefaultAsync(row => row.Id == plan.ParentId && row.Kind == OperationKind.Build, ct);
        if (plan?.Kind == OperationKind.Build) plan = await plans.SingleOrDefaultAsync(row => row.Id == plan.ParentId, ct);
        if (planId.HasValue && plan is null) return Results.NotFound();
        var input = plan is null ? null : PortalJson.Decode<OperationInput>(plan.InputJson);
        var feeds = await ProfileFeeds.AvailableAsync(http, db, feed, ct);
        return Results.Ok(new { PlanId = plan?.Id, PlanStatus = plan?.Status.ToString(), project.ProfilePlanId, ProjectRevision = project.Revision,
            PackageIds = input?.DirectPackages().Select(p => p.PackageId) ?? [],
            ShellSettings = input is null ? project.ShellSettings : SettingsOf(input, project),
            Feeds = feeds.Select(s => new { s.Id, s.Name }) });
    }

    internal static async Task<IResult> FeaturesAsync(Guid package, HttpContext http, PortalDb db, ArtifactStore artifacts, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        if (!await db.Packages.AnyAsync(p => p.OrganizationId == project.OrganizationId && p.ProjectId == project.Id && p.Id == package, ct))
            return Results.NotFound();
        await using var stream = await artifacts.OpenPackageAsync(project.OrganizationId, project.Id, package, ct);
        try { return Results.Ok(await PackageFeatures.ReadAsync(stream, ct)); }
        catch (Exception e) when (PackageFeatures.Unreadable(e))
        {
            return Results.UnprocessableEntity(new { error = "This package has unreadable feature metadata. Use shell settings JSON to configure it." });
        }
    }

    internal static async Task<IResult> PlanAsync(Review request, HttpContext http, PortalDb db, IConfiguration config, ConfiguredFeed feed,
        ArtifactStore artifacts, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        if (request.ProfilePlanId != project.ProfilePlanId) return ProfileChanged();
        if (request.ProjectRevision != project.Revision) return Results.Conflict(new { error = "Project settings changed. Reopen the profile to review the current settings." });
        if (request.PackageIds is not { Length: > 0 and <= 32 } ids || ids.Distinct().Count() != ids.Length)
            return Results.BadRequest(new { error = "Choose between 1 and 32 distinct packages." });
        if (request.ShellSettings.ValueKind != JsonValueKind.Object || request.ShellSettings.GetRawText().Length > 65536)
            return Results.BadRequest(new { error = "Enter shell settings as a JSON object of up to 65536 characters." });
        var rows = await db.Packages.AsNoTracking().Where(p => p.OrganizationId == project.OrganizationId && p.ProjectId == project.Id && ids.Contains(p.Id)).ToDictionaryAsync(p => p.Id, ct);
        if (rows.Count != ids.Length) return Results.NotFound(new { error = "A selected package is unavailable in this project." });
        var packages = ids.Select(id => rows[id]).ToArray();
        if (packages.DistinctBy(p => p.PackageId, StringComparer.OrdinalIgnoreCase).Count() != packages.Length)
            return Results.BadRequest(new { error = "Choose one version of each package." });
        var error = await ValidateSettingsAsync(request.ShellSettings, project, packages, artifacts, ct);
        if (error is not null) return Results.BadRequest(new { error });
        var feeds = await ProfileFeeds.AvailableAsync(http, db, feed, ct);
        var sourceIds = packages.SelectMany(p => feeds.Where(s => s.Resource != null && s.Resource.Address == p.SourceFeed)
            .Select(s => s.Id)).Prepend(project.FeedId ?? Guid.Empty).Where(id => id != Guid.Empty).Distinct().ToArray();
        try
        {
            return await BuildEndpoints.QueuePlanAsync(project, packages[0], http, db, config, ct, request.ShellSettings.GetRawText(),
                Others(packages), sourceIds);
        }
        catch (DbUpdateConcurrencyException) { return ProfileChanged(); }
    }

    internal static async Task<string?> ValidateSettingsAsync(JsonElement settings, ImageProject project, PackageVersion[] packages,
        ArtifactStore artifacts, CancellationToken ct)
    {
        var features = new List<PackageFeatures.Feature>();
        foreach (var package in packages)
        {
            await using var stream = await artifacts.OpenPackageAsync(project.OrganizationId, project.Id, package.Id, ct);
            try { features.AddRange(await PackageFeatures.ReadAsync(stream, ct)); }
            catch (Exception error) when (PackageFeatures.Unreadable(error))
            {
                // This archive has no usable declarations. The runner still verifies the selected package and host.
            }
        }
        return ProfileSettingValidation.Check(settings, features, ct);
    }

    /// <summary>The settings of this image, unless somebody changed those of the project since.</summary>
    internal static string SettingsOf(OperationInput image, ImageProject project) =>
        image.ProjectRevision == project.Revision || image.ProjectSettingsHash == Hash(project.ShellSettings) ? image.ShellSettings : project.ShellSettings;

    /// <summary>The packages after the first one, as an operation stores them.</summary>
    internal static ProfilePackage[] Others(IEnumerable<PackageVersion> packages) =>
        [.. packages.Skip(1).Select(package => new ProfilePackage(package.Id, package.PackageId, package.Version, package.Sha512, package.SourceFeed))];

    internal static string Hash(string settings) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(settings)));

    private static IResult ProfileChanged() => Results.Conflict(new { error = "Another review changed this profile. Reopen the current profile before reviewing." });
}
