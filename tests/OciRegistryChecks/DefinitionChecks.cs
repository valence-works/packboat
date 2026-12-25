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
        RunSettings();
        Console.WriteLine("Application definitions, pinned images, named secrets, storage, Docker assignments and scoped Kubernetes grants passed.");
    }

    private static void RunSettings()
    {
        static void Check(bool success)
        {
            if (!success) throw new InvalidOperationException("Environment values departed from the reviewed contract.");
        }
        var image = new ImageIdentity("docker.io", "team/api", "sha256:" + new string('c', 64));
        var definition = new ApplicationDefinition("Shop", [new("api", image,
            [new("CURRENCY", false, "EUR"), new("MERCHANT", false), new("NOTE", false, ""), new("API_KEY", true)])], [], []);
        Check(definition.Validate() is null);
        Check(!PortalJson.Encode(PortalJson.Decode<ApplicationDefinition>(PortalJson.Encode(definition))).Contains("\"MERCHANT\",\"secret\":false,\"value\":\"\""));
        static ApplicationSettings Values(params (string Name, string Value)[] rows) => new([.. rows.Select(r => new SettingValue("api", r.Name, r.Value))]);
        string? Validate(ApplicationSettings next, ApplicationSettings? previous = null) => next.Validate(definition, previous ?? ApplicationSettings.Empty);

        // Without a value the environment is incomplete. Nothing falls back silently.
        var defaults = ApplicationSettings.Empty.Resolve(definition);
        Check(defaults.Missing is ["api · MERCHANT"] && defaults.Values.All(v => !v.FromEnvironment));
        var production = Values(("MERCHANT", "live-9002"), ("CURRENCY", ""));
        Check(Validate(production) is null);
        var resolved = production.Resolve(definition);
        Check(resolved.Missing.Length == 0 && resolved.Definition.Validate() is null);
        Check(resolved.Definition.Services[0].Settings.Select(s => s.Value).SequenceEqual(["", "live-9002", "", null]));
        Check(resolved.Values.Single(v => v.Name == "NOTE") is { FromEnvironment: false } && resolved.Values.Single(v => v.Name == "CURRENCY").FromEnvironment);
        Check(resolved.Values.All(v => v.Name != "API_KEY"));

        Check(Validate(Values(("MERCHAND", "typo"))) is not null);
        Check(Validate(Values(("API_KEY", "leak"))) is not null);
        Check(Validate(Values(("MERCHANT", "a"), ("MERCHANT", "b"))) is not null);
        Check(Validate(Values(("MERCHANT", "two\nlines"))) is not null);
        Check(Validate(Values(("MERCHANT", new string('x', 2049)))) is not null);
        Check(new ApplicationSettings([new("web", "MERCHANT", "x")]).Validate(definition, ApplicationSettings.Empty) is not null);
        Check(new ApplicationSettings([null!]).Validate(definition, ApplicationSettings.Empty) is not null);
        // An older application version may still need a name that the newest one dropped.
        var old = Values(("REGION", "eu"));
        Check(Validate(old, old) is null && Validate(Values(("REGION", "us")), old) is not null);
        Check(old.Resolve(definition).Values.All(v => v.Name != "REGION"));
        Console.WriteLine("Environment values keep to the names of the application and report what is missing.");
    }
}
