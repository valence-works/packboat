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

    public static KnownImage? Find(ImageIdentity image) =>
        All.FirstOrDefault(known => known.Registry == image.Registry && known.Repositories.Contains(image.Repository));

    /// <summary>The first database that its service can't use, in words that say what to change.</summary>
    public static string? Problem(ApplicationDefinition definition)
    {
        foreach (var link in definition.Connections.Where(link => link.Binding is not null))
        {
            var kind = definition.Resources.FirstOrDefault(resource => resource.Name == link.Provider)?.Kind;
            if (kind is not null && definition.Services.FirstOrDefault(service => service.Name == link.Consumer) is { } service &&
                Find(service.Image) is { } known && !known.Databases.Contains(kind))
                return $"{service.Name} runs {known.Name}, which can't use {Label(kind)}. Connect it to {string.Join(" or ", known.Databases.Select(Label))} instead.";
        }
        return null;
    }

    private static string Label(string kind) => DatabaseProviders.Find(kind)?.Name.Split(' ')[0] ?? kind;
}
