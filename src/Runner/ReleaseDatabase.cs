using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

// The operator grants individual databases to this project and build. Never accept access material from the browser.
internal sealed record ReleaseDatabase(Guid Organization, string Folder, string Token)
{
    internal sealed record Choice(Guid Id, string Name);
    internal sealed record Selection(Guid Id, string Name, string Environment, string Connection, string[] Consumers);
    internal sealed record Resolution(Selection Selection, string Fingerprint, WorkbenchProjectionAuthority.Inputs Inputs);

    internal Choice[] Options()
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.EnumerateFiles(Folder, "grant-*.json").Select(file =>
        {
            using var grant = JsonDocument.Parse(File.ReadAllBytes(file));
            var store = grant.RootElement.GetProperty("stores").EnumerateArray().Single();
            var id = store.GetProperty("identity").GetProperty("id").GetGuid();
            if (file != StudioImport.Grant(Folder, id) ||
                store.GetProperty("scope").GetProperty("organization").GetGuid() != Organization)
                throw new InvalidDataException();
            return new Choice(id, store.GetProperty("database").GetString()!);
        }).OrderBy(choice => choice.Name).ToArray();
    }

    internal async Task<Resolution?> ResolveAsync(LocalApplicationRequest input, string settings, string[] secrets, string connectionVariable,
        bool materialize, CancellationToken ct)
    {
        if (input.Command.Database is not { } id || input.Requirements is not { } requirements) return null;
        var path = StudioImport.Grant(Folder, id);
        if (!File.Exists(path)) return null;
        var placement = PortalJson.Decode<TemplatePlacement>(await File.ReadAllTextAsync(Path.Combine(Folder, "placement.json"), ct));
        var authority = new WorkbenchProjectionAuthority(new ConfigurationManager
        {
            ["Runner:Token"] = Token, ["Runner:WorkbenchPostgres:AuthorityFile"] = path
        });
        var profile = new WorkbenchProjectionAuthority.SharedProfile(requirements.Digest, settings,
            input.Images.Single().Platform, secrets, ConnectionVariable: connectionVariable);
        var inputs = await authority.ResolveSharedAsync(Organization, placement, profile, materialize, ct);
        if (inputs.Review is not { State: "resolved", Projection: { } projection } ||
            projection.Assignments.Single().Connection.Id != id || inputs.Databases is not [var database]) return null;
        var selection = new Selection(id, database, placement.EnvironmentName, requirements.Connection, requirements.Consumers);
        return new(selection, PortalJson.Encode(new { placement, selection, inputs.Review }), inputs);
    }
}
