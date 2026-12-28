namespace Nuplane.Portal.Persistence;

/// <param name="Databases">The database providers this program can store its data in.</param>
public sealed record KnownImage(string Name, string Registry, string[] Repositories, string[] Databases);

/// <summary>Facts about public images that can't be read from the image. A program that isn't listed can use any database.</summary>
public static class KnownImages
{
    public static readonly KnownImage[] All =
    [
        new("Orchard Core", "docker.io", ["orchardproject/orchardcore-cms-linux", "orchardproject/orchardcore-cms-windows"], [DatabaseProviders.Postgres.Id])
    ];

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
        kind is not null && All.FirstOrDefault(known => known.Registry == registry && known.Repositories.Contains(repository)) is { } known &&
        !known.Databases.Contains(kind)
            ? $"{service} runs {known.Name}, which can't use {Label(kind)}. Connect it to {string.Join(" or ", known.Databases.Select(Label))} instead."
            : null;

    private static string Label(string kind) => DatabaseProviders.Find(kind)?.Name.Split(' ')[0] ?? kind;
}
