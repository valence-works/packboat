using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class KnownImagesTests
{
    private const string OrchardCore = "orchardproject/orchardcore-cms-linux";

    private static ApplicationDefinition Uses(string kind, string repository, string registry = "docker.io") => new("Blog",
        [new("blog", new(registry, repository, "sha256:" + new string('b', 64)), [], 80, "/", null, null)],
        [new("store", kind)], [new("blog", "store", "DB_HOST", "host", null, new("DB_", "blog"))]);

    [Fact]
    public void Refuses_a_database_that_a_known_program_cannot_use()
    {
        var problem = KnownImages.Problem(Uses("mongodb", OrchardCore));
        Check(problem == "blog runs Orchard Core, which can't use MongoDB. Connect it to PostgreSQL instead.");
    }

    [Fact]
    public void Accepts_a_database_that_a_known_program_can_use() => Check(KnownImages.Problem(Uses("postgresql", OrchardCore)) is null);

    [Fact]
    public void Leaves_every_other_image_alone()
    {
        Check(KnownImages.Problem(Uses("mongodb", "team/notes")) is null);
        Check(KnownImages.Problem(Uses("mongodb", OrchardCore, "registry.example.com")) is null);
    }

    [Fact]
    public void Only_names_database_providers_that_exist() =>
        Check(KnownImages.All.SelectMany(image => image.Databases).All(id => DatabaseProviders.Find(id) is not null));
}
