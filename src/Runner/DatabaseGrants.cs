using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal sealed partial class LocalBerths
{
    private string GrantEnvironment => environmentId?.ToString("D") ?? DatabaseGrant.Local;
    private string GrantDirectory(Guid org) => Path.Combine(ApplicationDir(org), "grants");

    public DatabaseGrant[] Grants(Guid org)
    {
        var dir = GrantDirectory(org);
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*.json").Select(file =>
        {
            using var stream = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
            return PortalJson.Decode<DatabaseGrant>(stream.ReadToEnd());
        }).Where(g => g.Workspace == org && g.Environment == GrantEnvironment &&
            g.Target == DatabaseGrant.Docker && g.State != "Revoked").ToArray();
    }

    private DatabaseGrant SaveGrant(DatabaseGrant grant)
    {
        var path = Path.Combine(Directory.CreateDirectory(GrantDirectory(grant.Workspace)).FullName, $"{grant.Id:N}.json");
        File.WriteAllText(path + ".tmp", PortalJson.Encode(grant));
        File.Move(path + ".tmp", path, true);
        return grant;
    }

    public async Task<DatabaseGrant?> IssueGrantAsync(Guid org, IssueDatabaseGrant input, CancellationToken ct)
    {
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (SettingsPending(org) || applicationJobs.ContainsKey(org) || input.Recipient is not { } recipient) return null;
            var groups = Groups(org).ToArray();
            if (groups.SingleOrDefault(r => r.Application.Id == input.Writer) is not { Phase:"Active", Application:var writer } ||
                writer.Revision != input.Revision ||
                writer.Connections?.Where(e => e.Binding?.Allocation?.Id == input.Allocation).ToArray() is not
                    [{ Binding: { GrantId:null, Allocation:{ } allocation } binding } edge]) return null;
            var server = writer.Members.Single(m => m.Service == edge.Provider);
            if (server.Owned || server.ResourceKind != recipient.Kind || !allocation.Matches(server) ||
                !groups.Any(r => r is { Phase:"Active", Application.ResourceOnly:true } && r.Application.Members[0].Launch == server.Launch) ||
                await ReadAsync(org, Guid.Empty, ct, serviceName:server.Service) is not { Status:"Running" } run ||
                run.Launch != server.Launch || Grants(org).Any(g => g.Recipient == recipient && g.Allocation == allocation)) return null;
            return SaveGrant(new(Guid.NewGuid(), org, GrantEnvironment, DatabaseGrant.Docker,
                allocation, binding.Scope, writer.Name, recipient, "Active"));
        }
        finally { gate.Release(); }
    }

    public async Task<DatabaseGrant?> RevokeGrantAsync(Guid org, RevokeDatabaseGrant input, CancellationToken ct)
    {
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (SettingsPending(org) || applicationJobs.ContainsKey(org) || input.Bindings is null ||
                Grants(org).SingleOrDefault(g => g.Id == input.Id) is not { } grant) return null;
            var uses = Groups(org).SelectMany(r => (r.Application.Connections ?? [])
                .Where(e => e.Binding?.GrantId == grant.Id).Select(e => (Receipt:r, Edge:e))).ToArray();
            if (!input.Bindings.Order().SequenceEqual(uses.Select(u => u.Edge.Binding!.Id).Order()) ||
                uses.Any(u => u.Receipt.Phase == "Needs review" || u.Edge.Binding!.Allocation != grant.Allocation)) return null;
            // A restart or unavailable database leaves a retryable denial of new use. Dropping an absent user is safe.
            SaveGrant(grant with { State = "Revoking" });
            foreach (var (receipt, edge) in uses)
                await ConfigureResourceAsync(org, receipt.Application, edge.Provider, edge.Binding, null, ct);
            return SaveGrant(grant with { State = "Revoked" });
        }
        catch (InvalidOperationException) { return null; }
        finally { gate.Release(); }
    }

    private static bool AllowsGrants(Guid org, ContainerApplication app, DatabaseGrant[] grants) =>
        (app.Connections ?? []).Where(e => e.Binding?.GrantId is not null).All(edge =>
            grants.Any(g => g.Matches(org, app, edge)));
}
