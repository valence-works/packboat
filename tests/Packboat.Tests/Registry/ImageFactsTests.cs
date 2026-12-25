using System.Text.Json;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Registry;

public sealed class ImageFactsTests
{
    private readonly ImageFacts _facts = ImageFacts.Read(JsonSerializer.SerializeToElement(new
    {
        Env = new[] { "PASSWORD=image-default", "PATH=/bin", "bad name=x", "PATH=/usr/bin" },
        ExposedPorts = new Dictionary<string, object> { ["8080/tcp"] = new(), ["53/udp"] = new(), ["70000/tcp"] = new() },
        Volumes = new Dictionary<string, object> { ["/data"] = new(), ["/proc/sys"] = new() },
        Labels = new { token = "label-secret" },
    }));

    [Fact]
    public void Keeps_only_valid_variable_names_ports_and_volumes()
    {
        Assert.Equal(["PASSWORD", "PATH"], _facts.Variables);
        Assert.Equal([8080], _facts.Ports);
        Assert.Equal(["/data"], _facts.Volumes);
    }

    [Fact]
    public void Never_exposes_environment_values_or_labels()
    {
        var sent = PortalJson.Encode(_facts);
        Assert.DoesNotContain("image-default", sent);
        Assert.DoesNotContain("label-secret", sent);
    }
}
