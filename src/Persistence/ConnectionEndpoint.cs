namespace Nuplane.Portal.Persistence;

// A connection only selects the host field of existing managed bindings. Roles, accounts,
// allocations, ports and the provider launch cannot be supplied by an endpoint edit.
public sealed record ConnectionEndpoint(Guid Server, string Name, SettingCatalog Catalog, SettingField[] Fields)
{
    public static string Alias(string name, Guid launch) => name + "-" + launch.ToString("N")[..8];
    public string[] Aliases => [Name, Alias(Name, Server)];

    public static ConnectionEndpoint? From(SettingSnapshot snapshot, Guid server)
    {
        if (snapshot.Deployments.Where(r => r.Application.ResourceOnly && r.Application.Members[0].Launch.Id == server)
            .ToArray() is not [{ Phase:"Active", Application.Members:[var owner] }]) return null;
        var fields = new List<SettingField>();
        foreach (var receipt in snapshot.Deployments)
        {
            var app = receipt.Application;
            if (app.ResourceOnly || !app.Members.Any(m => m.Launch.Id == server)) continue;
            foreach (var edge in (app.Connections ?? []).Where(e => e.Provider == owner.Service))
            {
                if (edge.Binding?.Resolve(owner) is not { Allocation: { } allocation } binding ||
                    app.Definition is null || edge.Variable != binding.Names.First) return null;
                var member = app.Members.Single(m => m.Service == edge.Consumer);
                fields.Add(new(new(app.Id, member.Service, edge.Variable), app.Name, owner.Service, member.Launch.Id,
                    member.Launch.Source!.Digest,
                    // A url and a complete connection string contain the host too, and they can't be written again without the password.
                    receipt.Phase == "Active" && binding is { ConnectionString: null, Names: { Url: null, Host: not null } } && SettingChanges.Supports(app, member),
                    allocation.Id, binding.GrantId.HasValue ? "Read only" : "Read and write"));
            }
        }
        var source = snapshot.Catalog.Connections?.GetValueOrDefault(server);
        return new(server, owner.Service, new(snapshot.Catalog.Revision, source is null ? [] : [source]),
            fields.OrderBy(f => f.ApplicationName,StringComparer.Ordinal).ToArray());
    }

    public SettingPlan? Review(SettingCatalog all, SettingEdit edit)
    {
        if (edit.Server != Server || edit.Name != "HOST" || edit.Suggested || !Aliases.Contains(edit.Value) ||
            SettingChanges.Plan(Catalog, Fields, edit) is not { } plan ||
            plan.Impact.Any(i => !Aliases.Contains(i.Before) || !Aliases.Contains(i.After))) return null;
        var connections = new Dictionary<Guid,SettingSource>(all.Connections ?? []) { [Server] = plan.Catalog.Sources.Single() };
        return plan with { Catalog = all with { Revision = plan.Catalog.Revision, Connections = connections } };
    }
}
