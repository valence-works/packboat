using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Api;

/// <summary>Something that programs call by its short name.</summary>
internal sealed record Named(Guid Id, string Name, string Title);

/// <summary>
/// Finds things by their short name. An address says which one it is about with {application}, {project}, {environment} or {connection}, and only gets to run
/// when that exists and the key reaches it. So an address can't forget to check that.
/// </summary>
internal static class Names
{
    private static readonly Dictionary<string, NamedKind> Parameters = Enum.GetValues<NamedKind>().ToDictionary(kind => kind.ToString().ToLowerInvariant());

    public static async ValueTask<object?> ResolveAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        foreach (var (parameter, kind) in Parameters)
        {
            if (http.Request.RouteValues[parameter] is not string name) continue;
            if ((await http.NamesAsync(kind)).Find(row => row.Name == name) is not { } found)
                return new Refusal(StatusCodes.Status404NotFound, "unknown-" + parameter, $"There is no {parameter} {name} that you can reach.").AsResult();
            http.Items[kind] = found;
        }
        return await next(context);
    }

    /// <summary>What the address of this request is about.</summary>
    public static Named Named(this HttpContext http, NamedKind kind) => (Named)http.Items[kind]!;

    /// <summary>Which one a file is about when its sender only gives the title in it. A new title gets a new short name.</summary>
    /// <param name="kind">What it is, in a word, such as application.</param>
    public static (string? Name, Refusal? Refusal) ByTitle(string title, string kind, IEnumerable<(string Name, string Title)> known)
    {
        var all = known.ToList();
        var same = all.FindAll(row => row.Title.Equals(title, StringComparison.OrdinalIgnoreCase));
        if (same.Count > 1)
            return (null, Refusal.Conflict("name-needed", $"More than one {kind} is called {title}. Send the name of the one that you mean: {string.Join(", ", same.Select(row => row.Name))}."));
        if (same is [var only]) return (only.Name, null);
        var name = ShortName.From(title, kind);
        // Two titles can have the same short form. Without a word from the sender, that must not turn one into the other.
        return all.Find(row => row.Name == name) is { Name: not null } other
            ? (null, Refusal.Conflict("name-taken", $"The name {name} belongs to {other.Title}. Send the name {name} to rename that {kind}, or another name to make a new one.")) : (name, null);
    }

    /// <summary>A short name for something new that only has a title, as the pages of the portal ask for it.</summary>
    public static async Task<string?> FreeNameAsync(this HttpContext http, NamedKind kind, string? title)
    {
        if (title is null) return null;
        var db = http.RequestServices.GetRequiredService<PortalDb>();
        var organization = http.Caller().OrganizationId;
        await http.NamesAsync(kind);
        return ShortName.From(title, kind, await db.ShortNames.Where(row => row.OrganizationId == organization && row.Kind == kind).Select(row => row.Name).ToHashSetAsync(http.RequestAborted));
    }

    /// <summary>Everything of this kind that the key of this request reaches.</summary>
    public static async Task<List<Named>> NamesAsync(this HttpContext http, NamedKind kind)
    {
        var caller = http.Caller();
        var db = http.RequestServices.GetRequiredService<PortalDb>();
        if (kind is NamedKind.Registry or NamedKind.Feed && caller.Projects is { } projects)
        {
            var needed = await db.Projects.Where(row => row.OrganizationId == caller.OrganizationId && projects.Contains(row.Id)).Select(row => kind == NamedKind.Feed ? row.FeedId : row.RegistryId).ToListAsync(http.RequestAborted);
            return (await ReadAsync(db, caller.OrganizationId, kind, http.RequestAborted)).FindAll(row => needed.Contains(row.Id));
        }
        if (kind != NamedKind.Connection) return (await ReadAsync(db, caller.OrganizationId, kind, http.RequestAborted)).FindAll(row => caller.Reaches(kind, row.Id));

        var all = await ReadConnectionsAsync(db, caller.OrganizationId, await http.RequestServices.GetRequiredService<CloudConnections>().ForOrganizationAsync(db, caller.OrganizationId, http.RequestAborted), http.RequestAborted);
        if (caller.Environments is not { } environments) return all;
        string[] targets = [.. environments.Select(environment => CloudRequests.Target(caller.OrganizationId, environment))];
        var used = await db.CloudOperations.Where(row => row.OrganizationId == caller.OrganizationId && row.Kind == CloudOperationKind.Environment && targets.Contains(row.Target) &&
            row.Status == CloudOperationStatus.Succeeded).Select(row => row.ConnectionId).ToListAsync(http.RequestAborted);
        return all.FindAll(row => used.Contains(row.Id));
    }

    /// <summary>Everything of this kind in the organization, by title. What has no short name yet gets one here, so nothing that creates them has to think of it.</summary>
    public static async Task<List<Named>> ReadAsync(PortalDb db, Guid organization, NamedKind kind, CancellationToken ct) =>
        await ReadAsync(db, organization, kind, await TitlesAsync(db, organization, kind, ct), ct);

    /// <summary>Some connections are only in the configuration of the server, so somebody has to find them first.</summary>
    public static Task<List<Named>> ReadConnectionsAsync(PortalDb db, Guid organization, IEnumerable<CloudConnection> connections, CancellationToken ct) =>
        ReadAsync(db, organization, NamedKind.Connection, [.. connections.Select(row => (row.Id, row.Name))], ct);

    /// <summary>Every short name of this kind, also those of what isn't there yet, such as an environment that is only planned.</summary>
    public static async Task<Dictionary<Guid, string>> ReadPlannedAsync(PortalDb db, Guid organization, NamedKind kind, CancellationToken ct)
    {
        await ReadAsync(db, organization, kind, ct);
        return await db.ShortNames.AsNoTracking().Where(row => row.OrganizationId == organization && row.Kind == kind).ToDictionaryAsync(row => row.TargetId, row => row.Name, ct);
    }

    private static async Task<List<Named>> ReadAsync(PortalDb db, Guid organization, NamedKind kind, List<(Guid Id, string Title)> titles, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var names = await db.ShortNames.AsNoTracking().Where(row => row.OrganizationId == organization && row.Kind == kind).ToDictionaryAsync(row => row.TargetId, row => row.Name, ct);
            var taken = names.Values.ToHashSet();
            foreach (var (id, title) in titles.Where(row => !names.ContainsKey(row.Id)))
            {
                var name = ShortName.From(title, kind, taken);
                taken.Add(name);
                names.Add(id, name);
                db.ShortNames.Add(new() { OrganizationId = organization, Kind = kind, TargetId = id, Name = name });
            }
            try
            {
                await db.SaveChangesAsync(ct);
                return [.. titles.Select(row => new Named(row.Id, names[row.Id], row.Title)).OrderBy(row => row.Title, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Name, StringComparer.Ordinal)];
            }
            // Another request gave the names at the same moment, so look again.
            catch (DbUpdateException) when (attempt < 3) { db.ChangeTracker.Clear(); }
        }
    }

    // The oldest comes first where that is known, so it gets the name without a number.
    private static async Task<List<(Guid Id, string Title)>> TitlesAsync(PortalDb db, Guid organization, NamedKind kind, CancellationToken ct)
    {
        switch (kind)
        {
            case NamedKind.Application:
                var versions = await db.ApplicationVersions.AsNoTracking().Where(row => row.OrganizationId == organization)
                    .Select(row => new { row.DefinitionId, row.Version, row.Name, row.CreatedUtc }).ToListAsync(ct);
                return [.. versions.GroupBy(row => row.DefinitionId).OrderBy(group => group.Min(row => row.CreatedUtc)).ThenBy(group => group.Key)
                    .Select(group => (group.Key, group.MaxBy(row => row.Version)!.Name))];
            case NamedKind.Project:
                return [.. (await db.Projects.AsNoTracking().Where(row => row.OrganizationId == organization).OrderBy(row => row.Name).ThenBy(row => row.Id)
                    .Select(row => new { row.Id, row.Name }).ToListAsync(ct)).Select(row => (row.Id, row.Name))];
            case NamedKind.Environment:
                // The business map also has environments, and nothing can be deployed to those.
                return [.. (await db.ServiceEnvironments.AsNoTracking().Where(row => row.OrganizationId == organization && row.ExecutionTargetId != null).OrderBy(row => row.NameKey)
                    .Select(row => new { row.Id, row.Name, row.ExecutionTargetId }).ToListAsync(ct))
                    .Where(row => row.ExecutionTargetId == AzureEnvironment.TargetId(row.Id)).Select(row => (row.Id, row.Name))];
            case NamedKind.Registry or NamedKind.Feed:
                var wanted = kind == NamedKind.Feed ? ResourceKind.Feed : ResourceKind.Registry;
                return [.. (await db.Resources.AsNoTracking().Where(row => row.OrganizationId == organization && row.Kind == wanted).OrderBy(row => row.NameKey)
                    .Select(row => new { row.Id, row.Name }).ToListAsync(ct)).Select(row => (row.Id, row.Name))];
            default: throw new ArgumentOutOfRangeException(nameof(kind));
        }
    }
}
