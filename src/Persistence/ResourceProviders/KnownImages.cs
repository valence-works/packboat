namespace Nuplane.Portal.Persistence;

/// <param name="Databases">The database providers this program can store its data in.</param>
/// <param name="Setup">The settings with which this program sets itself up on a database server, if it can.</param>
public sealed record KnownImage(string Name, string Registry, string[] Repositories, string[] Databases, KnownSetup? Setup = null);

/// <param name="Kind">The setting that says which kind of database to use.</param>
/// <param name="Connection">The setting with the complete connection string.</param>
/// <param name="With">What the first setting says for a database that Packboat manages.</param>
/// <param name="Without">The kind that needs no connection, because it is a file.</param>
public sealed record KnownSetup(string Kind, string Connection, string With, string Without);

/// <summary>Facts about public images that can't be read from the image. A program that isn't listed can use any database.</summary>
public static class KnownImages
{
    public static readonly KnownImage[] All =
    [
        new("Orchard Core", "docker.io", ["orchardproject/orchardcore-cms-linux", "orchardproject/orchardcore-cms-windows"], [DatabaseProviders.Postgres.Id],
            new(OrchardSetup + "DatabaseProvider", OrchardSetup + "DatabaseConnectionString", "Postgres", "Sqlite"))
    ];
    private const string OrchardSetup = "OrchardCore__OrchardCore_AutoSetup__Tenants__0__";

    // These programs keep a SQLite file in their folder. They ignore the settings for a database server, so a connected one changes nothing.
    private static readonly string[] FileDatabases = ["elsaworkflows/elsa-server-v3", "elsaworkflows/elsa-server-and-studio-v3"];

    /// <summary>Whether a service writes a database file to its folder. That goes wrong where an update runs the old and the new version at the same time.</summary>
    public static bool KeepsDatabaseFile(WorkloadSpec service) =>
        service.Mount is not null && service.Image.Registry is "docker.io" or "registry-1.docker.io" && FileDatabases.Contains(service.Image.Repository);

    /// <summary>The first database that its service can't use, in words that say what to change.</summary>
    public static string? Problem(ApplicationDefinition definition) => FindProblem(definition)?.Message;

    /// <summary>The same, and which service it is about.</summary>
    public static DefinitionProblem? FindProblem(ApplicationDefinition definition)
    {
        foreach (var link in definition.Connections.Where(link => link.Binding is not null))
        {
            var kind = definition.Resources.FirstOrDefault(resource => resource.Name == link.Provider)?.Kind;
            if (definition.Services.FirstOrDefault(service => service.Name == link.Consumer) is { } service &&
                Problem(service.Name, service.Image.Registry, service.Image.Repository, kind) is { } problem) return new(problem, service.Name, "database");
        }
        return null;
    }

    public static string? Problem(string service, string registry, string repository, string? kind) =>
        kind is not null && Find(registry, repository) is { } known &&
        !known.Databases.Contains(kind)
            ? $"{service} runs {known.Name}, which can't use {Label(kind)}. Connect it to {string.Join(" or ", known.Databases.Select(Label))} instead."
            : null;

    /// <summary>
    /// A program that has to set itself up on a database server, and doesn't get told which one. It starts, but never becomes healthy.
    /// A design may still be saved like this, because somebody can be halfway.
    /// </summary>
    public static string? MissingDatabase(ApplicationDefinition definition) => definition.Services.Select(service =>
        MissingDatabase(service.Name, service.Image.Registry, service.Image.Repository, service.Settings.Select(setting => (setting.Name, setting.Secret ? null : setting.Value ?? "")),
            definition.Connections.FirstOrDefault(link => link.Consumer == service.Name && link.Binding is not null) is { } link ? (link.Provider, link.Binding!.ConnectionString) : null))
        .FirstOrDefault(problem => problem is not null);

    /// <param name="settings">What somebody typed, without what a connection adds. The value of a secret is null.</param>
    /// <param name="link">The database that the service is connected to, and the setting that gets its complete connection string.</param>
    public static string? MissingDatabase(string service, string registry, string repository, IEnumerable<(string Name, string? Value)> settings, (string Database, string? Connection)? link)
    {
        if (Find(registry, repository) is not { Setup: { } setup } known) return null;
        // .NET doesn't care about capitals in these names.
        static bool Same(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        var typed = settings.ToArray();
        if (typed.FirstOrDefault(setting => Same(setting.Name, setup.Kind)).Value is not { Length: > 0 } kind || Same(kind, setup.Without)) return null;
        var (database, right) = (string.Join(" or ", known.Databases.Select(Label)), Same(kind, setup.With));
        if (Same(link?.Connection, setup.Connection))
            return right ? null : $"{service} is connected to {database}, but its settings tell {known.Name} to use {kind}. Set {setup.Kind} to {setup.With}.";
        if (typed.Any(setting => Same(setting.Name, setup.Connection) && setting.Value is not "")) return null;
        var also = right ? "" : $" Also set {setup.Kind} to {setup.With}.";
        return link is null
            ? $"{service} has no database, but its settings tell {known.Name} to use {kind}. In the design, connect it to {database}.{also}"
            : $"{service} doesn't tell {known.Name} how to reach {link.Value.Database}. In the design, open that connection and set its connection string setting to {setup.Connection}.{also}";
    }

    private static KnownImage? Find(string registry, string repository) => All.FirstOrDefault(known => known.Registry == registry && known.Repositories.Contains(repository));

    private static string Label(string kind) => DatabaseProviders.Find(kind)?.Name.Split(' ')[0] ?? kind;
}
