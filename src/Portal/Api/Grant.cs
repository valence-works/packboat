using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Api;

/// <summary>What a key or a role allows, checked against what its maker may do.</summary>
internal sealed record Grant(string[] Permissions, Guid[]? Projects, Guid[]? Environments)
{
    /// <summary>These let somebody decide what others may do, so a key with one of them doesn't last long.</summary>
    public static readonly string[] Powerful = [Permission.AccessManage, Permission.InstallationManage];
    // What these change belongs to the whole organization, so a limit would promise something that it can't do.
    private static readonly string[] Unlimited = [.. Powerful, Permission.InfrastructureManage];

    /// <summary>Nobody can give a permission that they don't have.</summary>
    /// <param name="kind">What it is for, such as key.</param>
    /// <param name="own">What the maker may do.</param>
    public static async Task<(Grant? Grant, Refusal? Refusal)> ReadAsync(PortalDb db, Guid organization, string kind, string[]? permissions, string[]? projects, string[]? environments,
        IReadOnlyCollection<string> own, CancellationToken ct)
    {
        string[] chosen = [.. (permissions ?? []).Distinct().OrderBy(permission => Array.IndexOf(Permission.All, permission))];
        if (chosen.Length == 0) return Invalid("no-permissions", $"Give the {kind} at least one permission.");
        if (chosen.Except(Permission.All).ToArray() is { Length: > 0 } unknown)
            return Invalid("unknown-permission", $"There is no permission {string.Join(" or ", unknown)}. These exist: {string.Join(", ", Permission.All)}.");
        if (chosen.Except(own).ToArray() is { Length: > 0 } missing) return (null, ApiSignIn.MissingPermission(missing));

        if ((projects ?? environments) is not null && chosen.Intersect(Unlimited).ToArray() is { Length: > 0 } wide)
            return Invalid("invalid-limit", $"{string.Join(" and ", wide)} {(wide.Length == 1 ? "covers" : "cover")} the whole organization. Choose other permissions, or don't limit the {kind}.");
        var (onlyProjects, refusal) = await LimitAsync(db, organization, NamedKind.Project, projects, own.Contains(Permission.ProjectsRead), ct);
        if (refusal is not null) return (null, refusal);
        (var onlyEnvironments, refusal) = await LimitAsync(db, organization, NamedKind.Environment, environments, own.Contains(Permission.InfrastructureRead), ct);
        return refusal is null ? (new(chosen, onlyProjects, onlyEnvironments), null) : (null, refusal);

        static (Grant?, Refusal?) Invalid(string code, string message) => (null, Refusal.Invalid(code, message));
    }

    /// <summary>The names behind limits. Nothing when there is no limit.</summary>
    public static async Task<Func<Guid[]?, string[]?>> NamesAsync(PortalDb db, Guid organization, NamedKind kind, IEnumerable<Guid[]?> limits, CancellationToken ct)
    {
        var names = limits.Any(limit => limit is not null) ? await Names.ReadAsync(db, organization, kind, ct) : [];
        return limit => limit is null ? null : [.. names.Where(row => limit.Contains(row.Id)).Select(row => row.Name)];
    }

    /// <param name="names">Null for no limit.</param>
    /// <param name="mayRead">Whether the maker may see which names exist.</param>
    private static async Task<(Guid[]? Ids, Refusal? Refusal)> LimitAsync(PortalDb db, Guid organization, NamedKind kind, string[]? names, bool mayRead, CancellationToken ct)
    {
        if (names is null) return (null, null);
        var word = kind.ToString().ToLowerInvariant();
        // Somebody whose list turned out empty would otherwise get no limit at all.
        if (names.Length == 0) return (null, Refusal.Invalid("invalid-limit", $"Name at least one {word}, or leave the list out."));
        var known = (await Names.ReadAsync(db, organization, kind, ct)).ToDictionary(row => row.Name, row => row.Id);
        var unknown = names.Where(name => name is null || !known.ContainsKey(name)).ToArray();
        return unknown.Length > 0 ? (null, Refusal.Invalid("unknown-" + word, $"There is no {word} {string.Join(" or ", unknown)}." +
                (!mayRead ? "" : known.Count == 0 ? " There are none yet." : $" These exist: {string.Join(", ", known.Keys)}.")))
            : ([.. names.Distinct().Select(name => known[name])], null);
    }
}
