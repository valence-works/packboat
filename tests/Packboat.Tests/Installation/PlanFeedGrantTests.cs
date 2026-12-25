using Microsoft.Extensions.Configuration;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Installation;

public sealed class PlanFeedGrantTests
{
    private static PlanFeedGrants Grants(string portal)
    {
        IConfiguration configuration = Settings.Of(("Runner:PortalEndpoint", portal),
            ("Workspace:CredentialKey", Convert.ToBase64String(new byte[32])));
        return new(new WorkspaceCredentials(configuration), configuration);
    }

    [Theory]
    [InlineData("http://portal:8080/")]
    [InlineData("https://packboat.example.com/")]
    public void The_runner_reads_packages_through_the_portal(string portal)
    {
        var plan = Requests.Plan();
        var access = Grants(portal).Attach(plan).FeedAccess!;
        Assert.StartsWith(portal + "internal/runner-feed/", access.Endpoint.AbsoluteUri, StringComparison.Ordinal);
        Check(Grants(portal).Allows(plan, access.Grant));
    }

    [Theory]
    [InlineData("http://packboat.example.com/")]
    [InlineData("http://portal:8080/packboat/")]
    [InlineData("portal")]
    public void A_grant_never_leaves_for_an_address_that_is_not_safe(string portal) =>
        Assert.Throws<InvalidOperationException>(() => Grants(portal).Attach(Requests.Plan()));
}
