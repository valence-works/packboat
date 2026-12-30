using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class KnownImagesTests
{
    private const string OrchardCore = "orchardproject/orchardcore-cms-linux", Setup = "OrchardCore__OrchardCore_AutoSetup__Tenants__0__";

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

    [Theory]
    [InlineData("Postgres", null, null, "blog has no database, but its settings tell Orchard Core to use Postgres. In the design, connect it to PostgreSQL.")]
    [InlineData("Postgres", null, "", "blog doesn't tell Orchard Core how to reach store. In the design, open that connection and set its connection string setting to " + Setup + "DatabaseConnectionString.")]
    [InlineData("Postgres", null, Setup + "DatabaseConnectionString", null)]
    [InlineData("MySql", null, null, "blog has no database, but its settings tell Orchard Core to use MySql. In the design, connect it to PostgreSQL. Also set " + Setup + "DatabaseProvider to Postgres.")]
    [InlineData("MySql", null, Setup + "DatabaseConnectionString", "blog is connected to PostgreSQL, but its settings tell Orchard Core to use MySql. Set " + Setup + "DatabaseProvider to Postgres.")]
    // A database that Packboat doesn't manage.
    [InlineData("MySql", "Server=elsewhere", null, null)]
    [InlineData("Postgres", "Host=elsewhere", null, null)]
    [InlineData("Sqlite", null, null, null)]
    // Somebody sets the site up by hand.
    [InlineData(null, null, null, null)]
    public void Finds_a_program_that_can_not_set_itself_up_without_a_database(string? kind, string? typed, string? connection, string? problem)
    {
        var definition = Uses("postgresql", OrchardCore);
        SettingSpec[] settings = [.. kind is null ? [] : new[] { new SettingSpec(Setup + "DatabaseProvider", false, kind) }, .. typed is null ? [] : new[] { new SettingSpec(Setup.ToLowerInvariant() + "databaseConnectionString", true) }];
        definition = definition with
        {
            Services = [definition.Services[0] with { Settings = settings }],
            Connections = connection is null ? [] : [definition.Connections[0] with { Binding = new("DB_", "blog", connection.Length > 0 ? connection : null) }]
        };
        Assert.Equal(problem, KnownImages.MissingDatabase(definition));
    }

    [Fact]
    public void The_template_for_a_known_program_connects_its_database()
    {
        var setup = KnownImages.All.Single(image => image.Name == "Orchard Core").Setup!;
        var file = File.ReadAllText(Path.Combine(Root(), "src/Portal/Templates/orchard-core.yaml"));
        Assert.Contains(setup.Kind + ": Postgres", file);
        Assert.Contains("connection: " + setup.Connection, file);

        static string Root()
        {
            var folder = AppContext.BaseDirectory;
            while (!Directory.Exists(Path.Combine(folder, "src"))) folder = Path.GetDirectoryName(folder)!;
            return folder;
        }
    }

    [Fact]
    public void Only_names_database_providers_that_exist() =>
        Check(KnownImages.All.SelectMany(image => image.Databases).All(id => DatabaseProviders.Find(id) is not null));
}
