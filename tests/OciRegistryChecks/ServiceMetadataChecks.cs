using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;

internal static class ServiceMetadataChecks
{
    internal static void Run()
    {
        static void Check(bool success)
        {
            if (!success) throw new InvalidOperationException("Application input contract check failed.");
        }
        static void Reject(byte[] bytes)
        {
            try { ApplicationRequirements.Import(bytes); throw new Exception("Accepted unsupported requirements."); }
            catch (InvalidDataException) { }
        }
        static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, name));
        var bytes = Read("application-requirements.json");
        var shared = ApplicationRequirements.Import(bytes);
        var split = ApplicationRequirements.Import(Read("split-requirements.json"));
        Check(shared.ImageDigest == split.ImageDigest && shared.ManifestDigest != split.ManifestDigest &&
            shared.PlanDigest != split.PlanDigest && shared.Mapping == split.Mapping && shared.Settings.Length == 0);
        Check(shared.Requirements.Length == 2 && shared.Requirements.All(r => r.Connection == "primary" && r.Source == "default"));
        Check(split.Requirements.Single(r => r.Consumer == "example/decisions") is { Connection:"secondary", Source:"explicit", Slot:"store" });
        Check(split.Requirements.Single(r => r.Consumer == "example/workflows") is { Connection:"primary", Source:"default" });
        Check(ApplicationRequirements.Import([.. bytes, 32]).ManifestDigest != shared.ManifestDigest);
        foreach (Action<JsonNode> mutation in new Action<JsonNode>[] {
            m => m["schema"] = "unknown", m => m["credentials"] = "never", m => m["mapping"]!["sha256"] = "bad",
            m => m["requirements"]![0]!["role"] = "read", m => m["requirements"]![0]!["connection"] = "absent",
            m => m["requirements"]![0]!["stage"] = "build", m => m["requirements"]![0]!["source"] = "unknown",
            m => m["requirements"]![0] = m["requirements"]![1]!.DeepClone(), m => m["targets"]![0] = null,
            m => m["targets"]![0]!["imageDigest"] = "latest", m => m["connections"]![0]!["provider"] = "other"
        })
        {
            var json = JsonNode.Parse(bytes)!;
            mutation(json);
            Reject(JsonSerializer.SerializeToUtf8Bytes(json));
        }
        Reject(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace("\"schema\":", "\"schema\":\"other\",\"schema\":")));
        Reject(new byte[16385]);

        var pin = new ImageIdentity("docker.io", "team/example", shared.ImageDigest);
        var secret = new DeclaredSetting("DB_PASSWORD", "Access", "string", Required:true, Secret:true);
        var enabled = new DeclaredSetting("ENABLED", "Enabled", "boolean", Default:"true");
        var count = new DeclaredSetting("COUNT", "Count", "integer", Default:"0");
        var image = new ComposerCatalog.Image("Example", "example", pin.Registry, pin.Repository, pin.Digest,
            [], [], Settings:[secret, enabled, count]);
        var small = new ComposerCatalog.LaunchProfile("Small", new() { ["COUNT"]="2" });
        var listing = new ComposerCatalog.Listing("1.0.0", "Private service", [small]);
        var listed = image with { Gallery = listing };
        Check(listed.Error() is null && listed.Fingerprint() != image.Fingerprint());
        Check((listed with { Gallery = listing with { Version = "1.0.1" } }).Fingerprint() != listed.Fingerprint());
        foreach (var bad in new ComposerCatalog.Listing[]
        {
            listing with { Profiles = [] }, listing with { Profiles = [small,small] },
            listing with { Profiles = [small with { Values = new() { ["DB_PASSWORD"]="leak" } }] },
            listing with { Profiles = [small with { Values = new() { ["COUNT"]="NaN" } }] },
            listing with { Profiles = [small with { Include = ["example"] }] },
            listing with { PasswordInputs = new() { ["UNDECLARED"]="DB_PASSWORD" } }
        }) Check((listed with { Gallery = bad }).Error() is not null);
        var catalog = new ComposerCatalog("revision", [image], 0);
        Check(image.Error() is null && image.Describe(true) is { Origin:"Workspace descriptor", Settings.Length:3 });
        Check((secret with { Default="leak" }).Valid() == false && !(secret with { Type="integer" }).Valid());
        Check((image with { Settings = [secret, secret] }).Error() is not null);
        Check((image with { Settings = [enabled with { Default="yes" }] }).Error() is not null);
        Check(!count.Accepts("1.2") && !count.Accepts("2147483648") && count.Accepts("0") && enabled.Accepts("false"));
        Check(catalog.CheckSettings(pin, []) is not null);
        Check(catalog.CheckSettings(pin, [new(secret.Name, false, "leak")]) is not null);
        Check(catalog.CheckSettings(pin, [new(secret.Name, true)]) is null);
        Check(catalog.CheckSettings(pin, [new(secret.Name, true),new(enabled.Name,false,"false"),new(count.Name,false,"0")]) is null);
        Check(catalog.CheckSettings(pin, [new(secret.Name, true),new(enabled.Name,false,"yes")]) is not null);
        Check(catalog.CheckSettings(pin with { Repository="unknown" }, [new("MANUAL",false,"literal")]) is null);
        Check(image.Fingerprint() != (image with { Settings=[count] }).Fingerprint());
        Console.WriteLine("Shared and split ACS imports, descriptor settings, source identity, manual fallback and invalid inputs passed.");
    }
}
