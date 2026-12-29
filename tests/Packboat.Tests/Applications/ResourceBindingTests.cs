using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class ResourceBindingTests
{
    private static readonly DatabaseProvider Mongo = DatabaseProviders.Mongo;
    private static readonly ContainerVolume Storage = new("db-data", Mongo.Mount, Guid.NewGuid(), "New");
    private static readonly OciArtifact DatabaseImage = new("docker-hub", "docker.io", Mongo.Repository, Mongo.Digest, Mongo.Digest,
        "sha256:" + new string('a', 64), "linux/arm64", "Unknown")
    {
        Container = new("unless-stopped", Mongo.RunAs, Mongo.AdminKey, Mongo.PasswordKey, Storage, "db")
    };
    private static readonly ApplicationMember Database =
        new(new(Guid.NewGuid(), null, null, null, DatabaseImage, "db"), true, true, ResourceKind: Mongo.Id);
    private static readonly ContainerApplication Owner = new(Guid.NewGuid(), "db", [Database], ResourceOnly: true);
    private static readonly ResourceBinding Binding = new("notes", Mongo.Prefix, Guid.NewGuid(), Guid.NewGuid());
    private static readonly ResourceBinding Named = Binding with { Prefix = "" };
    private static readonly ResourceBinding Allocation = Binding.Resolve(Database)!;

    // An application whose client connects to the database that Owner created.
    private static readonly ContainerVariable[] Variables = Binding.Variables("db", "transient-password");
    private static readonly OciArtifact ClientImage = DatabaseImage with
    {
        Repository = "sample",
        Container = new("no", null, ContainerSettings.Names(Variables, false), ContainerSettings.Names(Variables, true),
            null, "client", new("db", Database.Launch.Id))
    };
    private static readonly ApplicationMember Client = new(new(Guid.NewGuid(), null, 8080, "/", ClientImage, "client"), true, true, "/health");
    private static readonly ApplicationConnection Edge = new("client", "db", Mongo.Prefix + "HOST", "host", Mongo.Port, Binding);
    private static readonly ContainerApplication Application = new(Guid.NewGuid(), "reader",
        [Database with { Create = false, Owned = false }, Client], Connections: [Edge], Revision: Guid.NewGuid());

    [Fact]
    public void Resource_application_must_own_its_database()
    {
        Check(Owner.IsOrdered());
        Check(!(Owner with { Members = [Database with { Owned = false }] }).IsOrdered());
    }

    [Fact]
    public void A_complete_connection_string_keeps_its_service_on_the_same_host()
    {
        Check(CanSwitch(Binding));
        Check(!CanSwitch(Binding with { ConnectionString = "Site__Connection" }));
        Check(CanSwitch(Named with { Into = new(Host: "DB_ADDR", Password: "DB_PASS") }));
        Check(!CanSwitch(Named with { Into = new(Url: "DATABASE_URL") }));
        Check(!CanSwitch(Named with { Into = new(Host: "DB_ADDR", Url: "DATABASE_URL") }));

        static bool CanSwitch(ResourceBinding binding)
        {
            var app = Application with { Definition = new(Guid.NewGuid(), 1), Connections = [Edge with { Variable = binding.Names.First, Binding = binding }] };
            var snapshot = new SettingSnapshot(new(1, []), [new(Owner, "Active"), new(app, "Active")], null);
            return ConnectionEndpoint.From(snapshot, Database.Launch.Id)!.Fields.Single().Supported;
        }
    }

    [Fact]
    public void Provider_requires_the_pinned_image_and_no_published_port()
    {
        Check(!Mongo.Matches(Database.Launch with { Source = DatabaseImage with { Reference = "latest" } }));
        Check(!Mongo.Matches(Database.Launch with { ContainerPort = Mongo.Port }));
    }

    [Fact]
    public void Validates_binding_input()
    {
        Check(Binding.ValidInput());
        Check(!(Binding with { Scope = "other/db" }).ValidInput());
        Check(!(Binding with { Prefix = "BAD=" }).ValidInput());
        Check(!(Binding with { ConnectionString = "BAD=" }).ValidInput());
    }

    [Fact]
    public void A_program_can_also_get_the_complete_connection_string()
    {
        var whole = (Binding with { ConnectionString = "Site__Connection" }).Variables("db", "pass")[^1];
        Check(whole == new ContainerVariable("Site__Connection", $"Host=db;Database={Binding.Database};Username={Binding.Username};Password=pass", true));
    }

    [Fact]
    public void A_program_gets_its_database_under_the_names_that_it_reads()
    {
        ContainerVariable[] Get(DatabaseNames into) => (Named with { Into = into }).Variables("db", "abc123");
        var url = new ContainerVariable("DATABASE_URL", $"postgresql://{Named.Username}:abc123@db:5432/{Named.Database}", true);
        Assert.Equal([url], Get(new(Url: "DATABASE_URL")));
        Assert.Equal([new("DB_ADDR", "db"), new("DB_NAME", Named.Database), new("DB_USER", Named.Username), new("DB_PASS", "abc123", true)], Get(new("DB_ADDR", "DB_NAME", "DB_USER", "DB_PASS")));
        Assert.EndsWith("?sslmode=require", ResourceBinding.PostgresUrl("db", "name", "user", "pass", encrypted: true));
    }

    [Fact]
    public void The_password_is_found_in_whatever_the_program_gets()
    {
        Assert.All([Binding, Named with { Into = new(Password: "DB_PASS") }, Named with { Into = new(Url: "DATABASE_URL") }, Named with { Into = new(User: "DB_USER"), ConnectionString = "Site__Connection" }],
            binding => Assert.Equal("ABC123", binding.PasswordIn(binding.Variables("db", "ABC123"))));
    }

    [Fact]
    public void Its_own_names_replace_the_prefix_and_include_a_password()
    {
        Check((Named with { Into = new(Url: "DATABASE_URL") }).ValidInput());
        Check(!(Binding with { Into = new(Url: "DATABASE_URL") }).ValidInput());
        Check(!(Named with { Into = new(Host: "DB_HOST") }).ValidInput());
        Check(!(Named with { Into = new(Url: "BAD=") }).ValidInput());
        Check(!(Named with { Into = new() }).ValidInput());
    }

    [Fact]
    public void An_application_must_receive_every_secret_of_its_database()
    {
        ContainerApplication With(ResourceBinding binding, string secrets) => Application with
        {
            Members = [Application.Members[0], Client with { Launch = Client.Launch with { Source = ClientImage with { Container = ClientImage.Container! with { Secrets = secrets } } } }],
            Connections = [Edge with { Variable = binding.Names.First, Binding = binding }]
        };
        Check(With(Named with { Into = new(Url: "DATABASE_URL") }, "DATABASE_URL").IsOrdered());
        Check(!With(Named with { Into = new(Url: "DATABASE_URL") }, "MONGO_PASSWORD").IsOrdered());
        Check(!With(Named with { Into = new(Url: "DATABASE_URL", Password: "DB_PASS") }, "DATABASE_URL").IsOrdered());
    }

    [Fact]
    public void Allocation_is_stable_across_credential_rotation_and_distinct_per_scope()
    {
        Check((Binding with { Credential = Guid.NewGuid() }).Database == Binding.Database);
        Check(Allocation.Database == Binding.Database && Allocation.Username == Binding.Username);
        Check(Allocation.Allocation!.Id != Binding.Id && Allocation.Allocation.Volume == Storage.Id);
        var rotated = Allocation.Rebind("notes", Guid.NewGuid());
        Check(rotated.Username != Allocation.Username && rotated.Allocation == Allocation.Allocation);
        var other = rotated.Rebind("archive", Guid.NewGuid());
        Check(other.Allocation != Allocation.Allocation && other.Rebind("notes", Guid.NewGuid()).Allocation == Allocation.Allocation);
        Check((Allocation with { Id = Guid.NewGuid() }).Allocation == Allocation.Allocation);
    }

    [Fact]
    public void Refuses_to_resolve_a_binding_for_another_database()
    {
        Check((Binding with { Id = Guid.NewGuid() }).Resolve(Database) is null);
        Check((Allocation with { Database = "notes_" + Guid.NewGuid().ToString("N") }).Resolve(Database) is null);
        Check(Allocation.Resolve(Database with { Launch = Database.Launch with { Id = Guid.NewGuid() } }) is null);
    }

    [Fact]
    public void Private_bindings_never_share_an_allocation() =>
        Check(ResourceBinding.CreatePrivate("notes", Mongo.Prefix, Database).Allocation !=
            ResourceBinding.CreatePrivate("notes", Mongo.Prefix, Database).Allocation);

    [Fact]
    public void Application_requires_complete_connections()
    {
        Check(Application.IsOrdered());
        Check(!(Application with { Connections = [] }).IsOrdered());
        Check(!(Application with { Connections = [Edge with { Port = 1 }] }).IsOrdered());
        Check(!(Application with { Connections = [Edge with { Binding = Binding with { Credential = Guid.Empty } }] }).IsOrdered());
        Check(!(Application with { Connections = [Edge with { Provider = "missing" }] }).IsOrdered());
    }

    [Fact]
    public void Resolves_allocations_only_with_exactly_one_provider()
    {
        Check(Application.ResolveAllocations()!.Connections![0].Binding == Allocation);
        Check((Application with { Members = [Client] }).ResolveAllocations() is null);
        Check((Application with { Members = [Database, Database, Client] }).ResolveAllocations() is null);
    }

    [Fact]
    public void Saved_application_omits_the_password()
    {
        var json = PortalJson.Encode(Application);
        Check(!json.Contains("transient-password") && PortalJson.Decode<ContainerApplication>(json).IsOrdered());
    }

    [Fact]
    public void Impact_fingerprint_changes_with_the_affected_applications()
    {
        static string Impact(params ContainerApplication[] apps) => BindingChange.Fingerprint(apps, Database.Launch.Id);
        Check(Impact(Application, Owner) == Impact(Owner, Application));
        Check(Impact(Application, Owner) != Impact(Owner));
        Check(Impact(Application, Owner) != Impact(Owner, Application with { Revision = Guid.NewGuid() }));
    }

    [Fact]
    public void Database_grant_matches_only_the_reviewed_recipient()
    {
        var org = Guid.NewGuid();
        var version = new DefinitionReference(Guid.NewGuid(), 1);
        var recipient = new GrantRecipient(version, "Reporting", "client", "documents", Mongo.Id, Mongo.Prefix,
            new(ClientImage.Registry, ClientImage.Repository, ClientImage.SourceDigest));
        var grant = new DatabaseGrant(Guid.NewGuid(), org, DatabaseGrant.Local, DatabaseGrant.Docker,
            Allocation.Allocation!, Allocation.Scope, "Writer", recipient, "Active");
        var read = Edge with { Binding = grant.Bind() };
        var reader = Application with { Definition = version, Connections = [read] };
        Check(reader.IsOrdered() && grant.Matches(org, reader, read));
        Check(!grant.Matches(Guid.NewGuid(), reader, read));
        Check(!(grant with { Environment = "other" }).Matches(org, reader, read));
        Check(!(grant with { Target = "other" }).Matches(org, reader, read));
        Check(!(grant with { State = "Revoking" }).Matches(org, reader, read));
        Check(!grant.Matches(org, reader with { Definition = version with { Version = 2 } }, read));
        Check(!grant.Matches(org, reader, read with { Binding = read.Binding! with { Requirement = "other" } }));
        Check(!(grant with { Recipient = recipient with { Consumer = "another" } }).Matches(org, reader, read));
        Check(!(grant with { Recipient = recipient with { Image = recipient.Image with { Repository = "another" } } }).Matches(org, reader, read));
        Check(!grant.Permits(org, version, "client", "documents", Database));
        Check(grant.Bind().Credential != read.Binding!.Credential);
    }
}
