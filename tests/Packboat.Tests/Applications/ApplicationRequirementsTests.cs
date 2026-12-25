using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class ApplicationRequirementsTests
{
    private static readonly byte[] SharedFile = Read("application-requirements.json");
    private static readonly byte[] SplitFile = Read("split-requirements.json");

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, name));
    private static void Reject(byte[] bytes) =>
        Assert.Throws<InvalidDataException>(() => { ApplicationRequirements.Import(bytes); });

    [Fact]
    public void Imports_a_shared_and_a_split_database_plan_for_the_same_image()
    {
        var shared = ApplicationRequirements.Import(SharedFile);
        var split = ApplicationRequirements.Import(SplitFile);
        Check(shared.ImageDigest == split.ImageDigest && shared.ManifestDigest != split.ManifestDigest &&
            shared.PlanDigest != split.PlanDigest && shared.Mapping == split.Mapping && shared.Settings.Length == 0);
        Check(shared.Requirements.Length == 2 && shared.Requirements.All(r => r.Connection == "primary" && r.Source == "default"));
        Check(split.Requirements.Single(r => r.Consumer == "example/decisions") is { Connection: "secondary", Source: "explicit", Slot: "store" });
        Check(split.Requirements.Single(r => r.Consumer == "example/workflows") is { Connection: "primary", Source: "default" });
    }

    [Fact]
    public void Manifest_digest_covers_the_exact_bytes() =>
        Check(ApplicationRequirements.Import([.. SharedFile, 32]).ManifestDigest != ApplicationRequirements.Import(SharedFile).ManifestDigest);

    [Fact]
    public void Rejects_any_unsupported_field_or_value()
    {
        foreach (Action<JsonNode> mutation in new Action<JsonNode>[] {
            m => m["schema"] = "unknown", m => m["credentials"] = "never", m => m["mapping"]!["sha256"] = "bad",
            m => m["requirements"]![0]!["role"] = "read", m => m["requirements"]![0]!["connection"] = "absent",
            m => m["requirements"]![0]!["stage"] = "build", m => m["requirements"]![0]!["source"] = "unknown",
            m => m["requirements"]![0] = m["requirements"]![1]!.DeepClone(), m => m["targets"]![0] = null,
            m => m["targets"]![0]!["imageDigest"] = "latest", m => m["connections"]![0]!["provider"] = "other"
        })
        {
            var json = JsonNode.Parse(SharedFile)!;
            mutation(json);
            Reject(JsonSerializer.SerializeToUtf8Bytes(json));
        }
    }

    [Fact]
    public void Rejects_a_duplicate_property() =>
        Reject(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(SharedFile).Replace("\"schema\":", "\"schema\":\"other\",\"schema\":")));

    [Fact]
    public void Rejects_a_file_over_16_KiB() => Reject(new byte[16385]);
}
