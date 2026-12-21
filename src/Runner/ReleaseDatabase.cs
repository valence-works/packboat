using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

// The operator grants individual databases to this project and build. Never accept access material from the browser.
internal sealed record ReleaseDatabase(Guid Organization, string Folder, string Token, TemplatePlacement Placement, bool Primary)
{
    internal sealed record Choice(Guid Id, string Name);
    internal sealed record Selection(Guid Id, string Name, string Environment, string Connection, string[] Consumers);
    internal sealed record Resolution(Selection Selection, string Fingerprint, WorkbenchProjectionAuthority.Inputs Inputs);

    // Retain the original folder and Docker scope for already deployed releases.
    internal static ReleaseDatabase[] Installed(Guid org, string root, string token)
    {
        if (!File.Exists(Path.Combine(root, "placement.json"))) return [];
        var extra = Path.Combine(root, "placements");
        IEnumerable<string> folders = Directory.Exists(extra) ? Directory.EnumerateDirectories(extra) : [];
        var entries = folders.Prepend(root).Select(folder =>
        {
            var placement = PortalJson.Decode<TemplatePlacement>(File.ReadAllText(Path.Combine(folder, "placement.json")));
            if (!placement.IsValid() || folder != root && Path.GetFileName(folder) != placement.Id.ToString("N"))
                throw new InvalidDataException();
            return new ReleaseDatabase(org, folder, token, placement, folder == root);
        }).ToArray();
        if (entries.DistinctBy(e => e.Placement.Id).Count() != entries.Length ||
            entries.DistinctBy(e => e.Placement.EnvironmentId).Count() != entries.Length ||
            entries.DistinctBy(e => e.Placement.EnvironmentName, StringComparer.OrdinalIgnoreCase).Count() != entries.Length)
            throw new InvalidDataException();
        return entries.OrderByDescending(e => e.Primary).ThenBy(e => e.Placement.EnvironmentName).ToArray();
    }

    internal Choice[] Options()
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.EnumerateFiles(Folder, "grant-*.json").Select(file =>
        {
            using var grant = JsonDocument.Parse(File.ReadAllBytes(file));
            var store = grant.RootElement.GetProperty("stores").EnumerateArray().Single();
            var id = store.GetProperty("identity").GetProperty("id").GetGuid();
            if (file != StudioImport.Grant(Folder, id) ||
                store.GetProperty("scope").GetProperty("organization").GetGuid() != Organization ||
                store.GetProperty("scope").GetProperty("environment").GetGuid() != Placement.EnvironmentId)
                throw new InvalidDataException();
            return new Choice(id, store.GetProperty("database").GetString()!);
        }).OrderBy(choice => choice.Name).ToArray();
    }

    internal async Task<Resolution?> ResolveAsync(LocalApplicationRequest input, string settings, string[] secrets, string connectionVariable,
        bool materialize, CancellationToken ct, string? member = null, bool existing = false)
    {
        if (input.Command.Database is not { } id || input.Requirements is not { } requirements) return null;
        var path = StudioImport.Grant(Folder, id);
        if (!File.Exists(path)) return null;
        var placement = PortalJson.Decode<TemplatePlacement>(await File.ReadAllTextAsync(Path.Combine(Folder, "placement.json"), ct));
        if (placement != Placement) return null;
        var authority = new WorkbenchProjectionAuthority(new ConfigurationManager
        {
            ["Runner:Token"] = Token, ["Runner:WorkbenchPostgres:AuthorityFile"] = path
        });
        var profile = new WorkbenchProjectionAuthority.SharedProfile(requirements.Digest, settings,
            input.Images.Single().Platform, secrets, ConnectionVariable: connectionVariable, ReleaseMember: member, InspectExisting: existing);
        var inputs = await authority.ResolveSharedAsync(Organization, placement, profile, materialize, ct);
        if (inputs.Review is not { State: "resolved", Projection: { } projection } ||
            projection.Assignments.Single().Connection.Id != id || inputs.Databases is not [var database]) return null;
        var selection = new Selection(id, database, placement.EnvironmentName, requirements.Connection, requirements.Consumers);
        return new(selection, PortalJson.Encode(new { placement, selection, inputs.Review }), inputs);
    }
}
