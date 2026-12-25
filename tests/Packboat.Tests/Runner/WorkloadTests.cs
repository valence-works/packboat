using System.Text.Json;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Runner;

namespace Packboat.Tests.Runner;

public sealed class WorkloadTests
{
    [Fact]
    public void Kubernetes_puts_the_connection_string_together_from_the_secret()
    {
        var image = new OciArtifact("team", "registry.example", "team/web", "sha256:1", "sha256:1", "sha256:1", "linux/amd64", "Unknown")
        {
            Container = new("unless-stopped", null, "", "", null, "web")
        };
        var launch = new BerthLaunch(Guid.NewGuid(), null, 8080, "/", image, "web");
        var grant = new KubernetesGrant(Guid.NewGuid(), new(Guid.NewGuid(), 1), "web", new("registry.example", "team/web", "sha256:1"), "store",
            "postgresql", new("DB_", "app", "Site__Connection"), Guid.NewGuid(), "readWrite", "orders-db", Guid.NewGuid(), "1");
        var app = new ContainerApplication(Guid.NewGuid(), "Shop", [new(launch, true, true) { NetworkName = "pb-web", DatabaseGrant = grant }], Connections: [], Revision: Guid.NewGuid());
        var plan = new KubernetesPlan(new("team", "linux/amd64", "cluster"), new(app, [new(launch, image.Image, Variables: [])]));

        var objects = Workload.Objects(plan, 0).Select(item => JsonSerializer.SerializeToNode(item.Body, JsonSerializerOptions.Web)!).ToArray();
        var container = objects.Select(item => (item["spec"]?["containers"] ?? item["spec"]?["template"]?["spec"]?["containers"])?[0]).First(item => item is not null)!;
        var env = container["env"]!.AsArray().Select(item => item!.AsObject()).ToArray();
        // Kubernetes only fills in variables that come earlier in the list.
        Assert.Equal(["DB_HOST", "DB_USER", "DB_PASSWORD", "DB_DATABASE", "Site__Connection"], env.Select(item => (string)item["name"]!));
        Assert.Equal("Host=$(DB_HOST);Database=$(DB_DATABASE);Username=$(DB_USER);Password=$(DB_PASSWORD)", (string?)env[^1]["value"]);
    }
}
