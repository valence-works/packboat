namespace Nuplane.Portal.Persistence;

/// <param name="Databases">The database providers this program can store its data in.</param>
/// <param name="Setup">The settings with which this program sets itself up on a database server, if it can.</param>
public sealed record KnownImage(string Name, string Registry, string[] Repositories, string[] Databases, KnownSetup? Setup = null);

/// <param name="Kind">The setting that says which kind of database to use.</param>
/// <param name="Connection">The setting with the complete connection string.</param>
/// <param name="Without">The kind that needs no connection, because it is a file.</param>
public sealed record KnownSetup(string Kind, string Connection, string Without);

/// <summary>Facts about public images that can't be read from the image. A program that isn't listed can use any database.</summary>
public static class KnownImages
{
    public static readonly KnownImage[] All =
    [
        new("Orchard Core", "docker.io", ["orchardproject/orchardcore-cms-linux", "orchardproject/orchardcore-cms-windows"], [DatabaseProviders.Postgres.Id],
            new(OrchardSetup + "DatabaseProvider", OrchardSetup + "DatabaseConnectionString", "Sqlite"))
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
    public static string? MissingDatabase(ApplicationDefinition definition)
    {
        foreach (var service in definition.Services)
        {
            if (Find(service.Image.Registry, service.Image.Repository) is not { Setup: { } setup } known ||
                service.Settings.FirstOrDefault(setting => setting.Name == setup.Kind)?.Value is not { Length: > 0 } kind || kind.Equals(setup.Without, StringComparison.OrdinalIgnoreCase) ||
                service.Settings.Any(setting => setting.Name == setup.Connection && (setting.Secret || setting.Value is { Length: > 0 }))) continue;
            var link = definition.Connections.FirstOrDefault(link => link.Consumer == service.Name && link.Binding is not null);
            if (link?.Binding!.ConnectionString == setup.Connection) continue;
            return link is null
                ? $"{service.Name} has no database, but its settings tell {known.Name} to use {kind}. In the design, connect it to {string.Join(" or ", known.Databases.Select(Label))}."
                : $"{service.Name} doesn't tell {known.Name} how to reach {link.Provider}. In the design, open that connection and set its connection string setting to {setup.Connection}.";
        }
        return null;
    }

    private static KnownImage? Find(string registry, string repository) => All.FirstOrDefault(known => known.Registry == registry && known.Repositories.Contains(repository));

    private static string Label(string kind) => DatabaseProviders.Find(kind)?.Name.Split(' ')[0] ?? kind;
}
