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

    private static readonly Dictionary<string, Action<JsonNode>> Unsupported = new()
    {
        ["schema"] = m => m["schema"] = "unknown",
        ["extra property"] = m => m["credentials"] = "never",
        ["mapping digest"] = m => m["mapping"]!["sha256"] = "bad",
        ["role"] = m => m["requirements"]![0]!["role"] = "read",
        ["connection"] = m => m["requirements"]![0]!["connection"] = "absent",
        ["stage"] = m => m["requirements"]![0]!["stage"] = "build",
        ["source"] = m => m["requirements"]![0]!["source"] = "unknown",
        ["duplicate requirement"] = m => m["requirements"]![0] = m["requirements"]![1]!.DeepClone(),
        ["missing target"] = m => m["targets"]![0] = null,
        ["image digest"] = m => m["targets"]![0]!["imageDigest"] = "latest",
        ["provider"] = m => m["connections"]![0]!["provider"] = "other"
    };

    public static TheoryData<string> UnsupportedCases => [.. Unsupported.Keys];

    [Theory]
    [MemberData(nameof(UnsupportedCases))]
    public void Rejects_any_unsupported_field_or_value(string name)
    {
        var json = JsonNode.Parse(SharedFile)!;
        Unsupported[name](json);
        Reject(JsonSerializer.SerializeToUtf8Bytes(json));
    }

    [Fact]
    public void Rejects_a_duplicate_property() =>
        Reject(Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(SharedFile).Replace("\"schema\":", "\"schema\":\"other\",\"schema\":")));

    [Fact]
    public void Rejects_a_file_over_16_KiB() => 
        Reject([.. SharedFile, .. Enumerable.Repeat((byte)' ', 16385 - SharedFile.Length)]);
}
