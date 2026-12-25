using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SaveSettings(int Previous, SettingValue[] Values, ServiceScale[]? Scales = null);
internal sealed record LoadedSettings(int Version, ApplicationSettings Settings);

internal static partial class OciRuntimeEndpoints
{
    private static async Task<SavedDefinition?> LatestDefinition(Guid org, Guid id, PortalDb db, CancellationToken ct)
    {
        var version = await db.ApplicationVersions.Where(x => x.OrganizationId == org && x.DefinitionId == id).MaxAsync(x => (int?)x.Version, ct);
        return version is { } number ? await LoadDefinition(org, id, number, db, ct) : null;
    }

    // Loads the newest settings unless a deployment names the version it used.
    internal static async Task<LoadedSettings?> LoadSettings(Guid org, Guid id, Guid environment, int? version, PortalDb db, CancellationToken ct)
    {
        var row = await db.ApplicationSettings.AsNoTracking()
            .Where(x => x.OrganizationId == org && x.DefinitionId == id && x.EnvironmentId == environment && (version == null || x.Version == version))
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        return row is null ? null : new(row.Version, PortalJson.Decode<ApplicationSettings>(row.Document));
    }

    private static async Task<IResult> ReadSettingsAsync(Guid org, Guid id, PortalDb db, CancellationToken ct)
    {
        if (await LatestDefinition(org, id, db, ct) is not { } saved) return Results.NotFound();
        var environments = await db.ServiceEnvironments.AsNoTracking().Where(e => e.OrganizationId == org)
            .OrderBy(e => e.NameKey).Select(e => new { e.Id, e.Name }).ToArrayAsync(ct);
        var rows = await db.ApplicationSettings.AsNoTracking().Where(x => x.OrganizationId == org && x.DefinitionId == id &&
                x.Version == db.ApplicationSettings.Where(y => y.OrganizationId == org && y.DefinitionId == id && y.EnvironmentId == x.EnvironmentId).Max(y => y.Version))
            .ToDictionaryAsync(x => x.EnvironmentId, ct);
        return Results.Ok(new { saved.Reference, saved.Definition, environments = environments.Select(e =>
        {
            var row = rows.GetValueOrDefault(e.Id);
            var settings = row is null ? ApplicationSettings.Empty : PortalJson.Decode<ApplicationSettings>(row.Document);
            return new { e.Id, e.Name, Version = row?.Version ?? 0, settings.Values, settings.Scales };
        }) });
    }

    private static async Task<IResult> SaveSettingsAsync(Guid org, Guid id, Guid environment, SaveSettings input,
        PortalDb db, IConfiguration config, CancellationToken ct)
    {
        if (await LatestDefinition(org, id, db, ct) is not { } saved ||
            !await db.ServiceEnvironments.AnyAsync(e => e.OrganizationId == org && e.Id == environment, ct)) return Results.NotFound();
        static IResult Changed() => Results.Conflict(new { error = "Someone saved newer values for this environment. Reload to see them, then make your change again." });
        var latest = await LoadSettings(org, id, environment, null, db, ct);
        if (input.Previous != (latest?.Version ?? 0)) return Changed();
        // A caller that says nothing about copies and sizes keeps them.
        var settings = new ApplicationSettings(input.Values, input.Scales ?? latest?.Settings.Scales);
        if (settings.Validate(saved.Definition, latest?.Settings ?? ApplicationSettings.Empty) is { } error) return Results.BadRequest(new { error });
        // An image can declare the type of a setting. Settings without a value are allowed here and stop a deployment later.
        var catalog = ComposerCatalog.Read(config, org);
        foreach (var service in saved.Definition.Services)
        foreach (var value in settings.Values.Where(v => v.Service == service.Name && service.Settings.Any(s => !s.Secret && s.Name == v.Name)))
            if (catalog.CheckValue(service.Image, value.Name, value.Value) is { } problem)
                return Results.BadRequest(new { error = $"{service.Name} · {problem}" });
        var version = input.Previous + 1;
        db.ApplicationSettings.Add(new() { OrganizationId = org, DefinitionId = id, EnvironmentId = environment, Version = version,
            Document = PortalJson.Encode(settings), CreatedUtc = DateTime.UtcNow });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            if (await db.ApplicationSettings.AsNoTracking().AnyAsync(x => x.OrganizationId == org && x.DefinitionId == id &&
                    x.EnvironmentId == environment && x.Version == version, ct)) return Changed();
            throw;
        }
        // Someone may have saved a newer application version since the screen loaded, with other settings to fill in.
        return Results.Ok(new { version, settings.Values, settings.Scales, saved.Reference, saved.Definition });
    }
}
