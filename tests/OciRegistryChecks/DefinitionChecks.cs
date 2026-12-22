using Nuplane.Portal;
using Nuplane.Portal.Persistence;

internal static class DefinitionChecks
{
    public static void Run()
    {
        static void Check(bool success)
        {
            if (!success) throw new InvalidOperationException("Application version and deployment inputs departed from the reviewed contract.");
        }
        var image = new ImageIdentity("docker.io", "team/notes", "sha256:" + new string('b', 64));
        var settings = new SettingSpec[] { new("MESSAGE", false, "test"), new("API_KEY", true) };
        var service = new WorkloadSpec("notes", image, settings, 8080, "/", "/notes", "/uploads");
        var edge = new LinkSpec("notes", "store", "MONGO_HOST", "host", null, new("MONGO_", "notes"));
        var definition = new ApplicationDefinition("Notes", [service], [new("store", "mongodb")], [edge]);
        var document = PortalJson.Encode(definition);
        Check(definition.Validate() is null);
        Check((definition with { Services = [service with { Settings = [new("API_KEY", true, "must-never-save")] }] }).Validate() is not null);
        Check((definition with { Services = [service with { Settings = [new("MONGO_PASSWORD", false, "collision")] }] }).Validate() is not null);
        Check((definition with { Services = [service with { Image = image with { Digest = "latest" } }] }).Validate() is not null);
        Check((definition with { Resources = [] }).Validate() is not null);
        Check((definition with { Connections = [] }).Validate() is not null);
        Check((definition with { Services = [service, service with { Name = "reader" }], Resources = [],
            Connections = [new("notes","reader","PEER","host",null),new("reader","notes","PEER","host",null)] }).Validate() is not null);
        var source = new OciSource("team", "Team", image.Registry, "team");
        var first = new DeploymentInputs([new("notes","API_KEY","one-use-value")], [new("notes","my-data")],
            [new("store","shared",Guid.NewGuid(),null)]);
        var second = new DeploymentInputs([new("notes","API_KEY","other-value")], [new("notes","test-data")],
            [new("store","dedicated",null,"other-admin-value")]);
        ApplicationDraft? Bind(DeploymentInputs input) => DefinitionInputs.Bind(definition, input, [source], out _);
        var a = Bind(first)!;
        var b = Bind(second)!;
        Check(a.Services[0].Image!.Reference == image.Digest && b.Services[0].Image!.Reference == image.Digest);
        Check(a.Services[0].Image!.Container!.Volume == "my-data" && b.Services[0].Image!.Container!.Volume == "test-data");
        Check(a.Services[1].LaunchId == first.Resources[0].ExistingId && a.Services[1].RequiredKind == "mongodb");
        Check(b.Services[1].Resource?.Password == second.Resources[0].Password && b.Services[1].LaunchId is null);
        Check(a.Connections[0].Provider == "shared" && b.Connections[0].Provider == "dedicated");
        Check(a.Connections[0].Binding!.Prefix == "MONGO_" && a.Connections[0].Port == DatabaseProviders.Mongo.Port);
        Check(PortalJson.Encode(definition) == document && !document.Contains("one-use-value") && !document.Contains("my-data"));
        Check(Bind(first with { Secrets=[] }) is null);
        Check(Bind(first with { Secrets=[new("notes","MESSAGE","override")] }) is null);
        Check(Bind(first with { Resources=[] }) is null);
        Check(Bind(first with { Resources=[first.Resources[0] with { Password="must-not-override" }] }) is null);
        Check(Bind(first with { Storage=[] }) is null);
        Check(DefinitionInputs.Bind(definition,first,[source with { Namespace="someone-else" }],out _) is null);
        var saved = new SavedDefinition(new(Guid.NewGuid(), 1), definition);
        var grant = new KubernetesGrant(Guid.NewGuid(), saved.Reference, service.Name, image, edge.Provider,
            "mongodb", edge.Binding!, Guid.NewGuid(), "read", "notes-store", Guid.NewGuid(), "17");
        Check(PortalJson.Decode<KubernetesGrant>(PortalJson.Encode(grant)).Matches(saved));
        Check(!grant.Matches(saved with { Reference = saved.Reference with { Version = 2 } }));
        Check(!(grant with { Consumer = "other" }).Matches(saved));
        Check(!(grant with { Requirement = "another" }).Matches(saved));
        Check(!(grant with { Access = "admin" }).Matches(saved));
        Check(!(grant with { ServiceUid = Guid.Empty }).Matches(saved));
        Check(!(grant with { Host = "outside.invalid" }).Matches(saved));
        Check(!(grant with { Image = image with { Repository = "other/notes" } }).Matches(saved));
        Check(!(grant with { Binding = new("OTHER_", "notes") }).Matches(saved));
        Check(!(grant with { Binding = new("MONGO_", "private") }).Matches(saved));
        Check(!grant.Matches(saved with { Definition = definition with { Connections = [edge, edge with { Consumer = "another" }] } }));
        Console.WriteLine("Application definitions, pinned images, named secrets, storage, Docker assignments and scoped Kubernetes grants passed.");
    }
}
