using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Hosting;

public sealed class WebServerTests
{
    private static readonly WorkloadSpec Web = new("web", new("docker.io", "acme/web", "sha256:1"), [new("Color", false, "blue"), new("ApiKey", true)], 8080, "/", Restart: "always");

    [Fact]
    public void A_web_server_refuses_what_it_would_leave_out()
    {
        Assert.Null(WebServers.Unsupported(Web));
        Assert.StartsWith("web has its own start command", WebServers.Unsupported(Web with { Command = ["web", "--fast"] }));
        Assert.StartsWith("web uses a password that Packboat makes", WebServers.Unsupported(Web with { Settings = [new("KEY", true, Password: "cache")] }));
    }

    // The program on that server compares the text of a website with what it stored, and changes nothing when they differ.
    [Fact]
    public void A_website_from_before_keeps_its_text()
    {
        const string stored = """{"name":"web","image":{"registry":"docker.io","repository":"acme/web","digest":"sha256:1"},"settings":[{"name":"Color","secret":false,"value":"blue"},{"name":"ApiKey","secret":true,"value":null}],"port":8080,"path":"/","readiness":null,"mount":null,"user":null,"restart":"always","tag":null}""";
        Assert.Equal(stored, PortalJson.Encode(PortalJson.Decode<WorkloadSpec>(stored)));
        Assert.Equal(stored, PortalJson.Encode(Web));
    }
}
