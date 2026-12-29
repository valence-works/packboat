using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class ApplicationDefinitionTests
{
    private static readonly ImageIdentity Image = new("docker.io", "team/notes", "sha256:" + new string('b', 64));
    private static readonly WorkloadSpec Service = new("notes", Image,
        [new("MESSAGE", false, "test"), new("API_KEY", true)], 8080, "/", "/notes", "/uploads");
    private static readonly LinkSpec Edge = new("notes", "store", "MONGO_HOST", "host", null, new("MONGO_", "notes"));
    private static readonly ApplicationDefinition Definition = new("Notes", [Service], [new("store", "mongodb")], [Edge]);
    private static readonly OciSource Source = new("team", "Team", Image.Registry, "team");

    // The same definition deployed with a shared database and with a dedicated one.
    private static readonly DeploymentInputs SharedDatabase = new([new("notes", "API_KEY", "one-use-value")],
        [new("notes", "my-data")], [new("store", "shared", Guid.NewGuid(), null)]);
    private static readonly DeploymentInputs DedicatedDatabase = new([new("notes", "API_KEY", "other-value")],
        [new("notes", "test-data")], [new("store", "dedicated", null, "other-admin-value")]);

    private static ApplicationDraft? Bind(DeploymentInputs input) => DefinitionInputs.Bind(Definition, input, [Source], out _);

    [Fact]
    public void Accepts_a_complete_definition() => Check(Definition.Validate() is null);

    [Fact]
    public void Rejects_a_saved_secret_value() =>
        Check((Definition with { Services = [Service with { Settings = [new("API_KEY", true, "must-never-save")] }] }).Validate() is not null);

    [Fact]
    public void Rejects_a_setting_that_collides_with_a_database_variable() =>
        Check((Definition with { Services = [Service with { Settings = [new("MONGO_PASSWORD", false, "collision")] }] }).Validate() is not null);

    [Fact]
    public void Only_PostgreSQL_offers_a_connection_string_and_its_setting_must_be_free()
    {
        string? Validate(string kind, string setting) => (Definition with { Resources = [Definition.Resources[0] with { Kind = kind }],
            Connections = [Edge with { Binding = Edge.Binding! with { ConnectionString = setting } }] }).Validate();
        Check(Validate("postgresql", "ConnectionStrings__Notes") is null);
        Check(Validate("postgresql", "OrchardCore__OrchardCore_AutoSetup__Tenants__0__DatabaseConnectionString") is null);
        Check(Validate("mongodb", "ConnectionStrings__Notes") is not null);
        Check(Validate("postgresql", "API_KEY") is not null);
        Check(Validate("postgresql", "MONGO_PASSWORD") is not null);
        Check(Validate("postgresql", "NOT VALID") is not null);
        var url = Definition with { Connections = [Edge with { Variable = "DATABASE_URL", Binding = new("", "notes", Into: new(Url: "DATABASE_URL")) }] };
        Check(url.Validate() == "Only PostgreSQL offers a complete url.");
        Check((url with { Resources = [new("store", "postgresql")] }).Validate() is null);
    }

    [Fact]
    public void Rejects_an_image_without_a_digest() =>
        Check((Definition with { Services = [Service with { Image = Image with { Digest = "latest" } }] }).Validate() is not null);

    [Fact]
    public void Rejects_unmatched_resources_and_connections()
    {
        Check((Definition with { Resources = [] }).Validate() is not null);
        Check((Definition with { Connections = [] }).Validate() is not null);
    }

    [Fact]
    public void Rejects_services_that_depend_on_each_other() =>
        Check((Definition with { Services = [Service, Service with { Name = "reader" }], Resources = [],
            Connections = [new("notes", "reader", "PEER", "host", null), new("reader", "notes", "PEER", "host", null)] }).Validate() is not null);

    [Fact]
    public void Binds_each_deployment_to_its_own_inputs()
    {
        var a = Bind(SharedDatabase)!;
        var b = Bind(DedicatedDatabase)!;
        Check(a.Services[0].Image!.Reference == Image.Digest && b.Services[0].Image!.Reference == Image.Digest);
        Check(a.Services[0].Image!.Container!.Volume == "my-data" && b.Services[0].Image!.Container!.Volume == "test-data");
        Check(a.Services[1].LaunchId == SharedDatabase.Resources[0].ExistingId && a.Services[1].RequiredKind == "mongodb");
        Check(b.Services[1].Resource?.Password == DedicatedDatabase.Resources[0].Password && b.Services[1].LaunchId is null);
        Check(a.Connections[0].Provider == "shared" && b.Connections[0].Provider == "dedicated");
        var whole = Definition with { Resources = [new("store", "postgresql")], Connections = [Edge with { Binding = Edge.Binding! with { ConnectionString = "Site__Connection" } }] };
        Check(DefinitionInputs.Bind(whole, DedicatedDatabase, [Source], out _)!.Connections[0].Binding!.ConnectionString == "Site__Connection");
        var url = whole with { Connections = [Edge with { Variable = "DATABASE_URL", Binding = new("", "notes", Into: new(Url: "DATABASE_URL")) }] };
        Check(DefinitionInputs.Bind(url, DedicatedDatabase, [Source], out _)!.Connections[0].Binding!.Names.All is ["DATABASE_URL"]);
        Check(a.Connections[0].Binding!.Prefix == "MONGO_" && a.Connections[0].Port == DatabaseProviders.Mongo.Port);
    }

    [Fact]
    public void Binding_never_writes_inputs_into_the_definition()
    {
        var before = PortalJson.Encode(Definition);
        Bind(SharedDatabase);
        var after = PortalJson.Encode(Definition);
        Check(after == before && !after.Contains("one-use-value") && !after.Contains("my-data"));
    }

    [Fact]
    public void Rejects_missing_or_unexpected_inputs()
    {
        Check(Bind(SharedDatabase with { Secrets = [] }) is null);
        Check(Bind(SharedDatabase with { Secrets = [new("notes", "MESSAGE", "override")] }) is null);
        Check(Bind(SharedDatabase with { Resources = [] }) is null);
        Check(Bind(SharedDatabase with { Resources = [SharedDatabase.Resources[0] with { Password = "must-not-override" }] }) is null);
        Check(Bind(SharedDatabase with { Storage = [] }) is null);
    }

    [Fact]
    public void Rejects_an_image_outside_the_permitted_registry_namespace() =>
        Check(DefinitionInputs.Bind(Definition, SharedDatabase, [Source with { Namespace = "someone-else" }], out _) is null);

    [Fact]
    public void Kubernetes_grant_matches_only_the_reviewed_definition()
    {
        var saved = new SavedDefinition(new(Guid.NewGuid(), 1), Definition);
        var grant = new KubernetesGrant(Guid.NewGuid(), saved.Reference, Service.Name, Image, Edge.Provider,
            "mongodb", Edge.Binding!, Guid.NewGuid(), "read", "notes-store", Guid.NewGuid(), "17");
        Check(PortalJson.Decode<KubernetesGrant>(PortalJson.Encode(grant)).Matches(saved));
        Check(!grant.Matches(saved with { Reference = saved.Reference with { Version = 2 } }));
        Check(!(grant with { Consumer = "other" }).Matches(saved));
        Check(!(grant with { Requirement = "another" }).Matches(saved));
        Check(!(grant with { Access = "admin" }).Matches(saved));
        // Kubernetes doesn't offer names that a program chose itself.
        var named = Edge.Binding! with { Prefix = "", Into = new(Host: "MONGO_HOST", Password: "MONGO_PASSWORD") };
        Check(!(grant with { Binding = named }).Matches(saved with { Definition = Definition with { Connections = [Edge with { Binding = named }] } }));
        Check(!(grant with { ServiceUid = Guid.Empty }).Matches(saved));
        Check(!(grant with { Host = "outside.invalid" }).Matches(saved));
        Check(!(grant with { Image = Image with { Repository = "other/notes" } }).Matches(saved));
        Check(!(grant with { Binding = new("OTHER_", "notes") }).Matches(saved));
        Check(!(grant with { Binding = new("MONGO_", "private") }).Matches(saved));
        Check(!(grant with { Binding = Edge.Binding! with { ConnectionString = "Site__Connection" } }).Matches(saved));
        Check(!grant.Matches(saved with { Definition = Definition with { Connections = [Edge, Edge with { Consumer = "another" }] } }));
    }
}
