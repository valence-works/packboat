using Microsoft.Extensions.Configuration;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Registry;

public sealed class OciSourceTests
{
    private static readonly Guid Org = Guid.NewGuid();

    private static IConfiguration Settings(params (string Key, string Value)[] values) => new ConfigurationBuilder()
        .AddInMemoryCollection(values.Select(v => KeyValuePair.Create(v.Key, (string?)v.Value))).Build();

    private static IConfiguration PrivateRegistry() => Settings(("Oci:Sources:review:OrganizationId", Org.ToString()),
        ("Oci:Sources:review:Registry", "review.azurecr.io"), ("Oci:Sources:review:RegistryId", Guid.NewGuid().ToString()),
        ("Oci:Sources:review:Namespace", "team"));

    [Fact]
    public void Local_workspace_gets_public_Docker_Hub_by_default()
    {
        var hub = OciSources.For(Org, "127.0.0.1:5000", Settings()).Single(s => s.Id == "docker-hub");
        Check(hub.Registry == "docker.io" && hub.RegistryId is null && hub.Contains("library/mongo") && hub.Contains("team/app"));
    }

    [Fact]
    public void Docker_Hub_is_absent_when_not_local_disabled_or_other_sources_are_configured()
    {
        Check(!OciSources.For(Org, null, Settings()).Any());
        Check(OciSources.For(Org, "127.0.0.1:5000", Settings(("Oci:PublicDockerHub", "false"))).All(s => s.Id != "docker-hub"));
        Check(OciSources.For(Org, "127.0.0.1:5000", PrivateRegistry()).All(s => s.Id != "docker-hub"));
    }

    [Fact]
    public void Local_namespaces_belong_to_one_organization()
    {
        var other = Guid.NewGuid();
        foreach (var source in OciSources.For(other, "127.0.0.1:5000", Settings()).Where(s => s.Id is "local" or "built"))
        {
            Check(OciSources.BelongsToAnother(Org, source.Namespace) && OciSources.BelongsToAnother(Org, source.Namespace + "/app"));
            Check(!OciSources.BelongsToAnother(other, source.Namespace + "/app"));
        }
        Check(!OciSources.BelongsToAnother(Org, "nuplane/hello") && !OciSources.BelongsToAnother(Org, "team/api"));
    }

    [Fact]
    public void Configured_source_is_limited_to_its_organization_and_namespace()
    {
        var config = PrivateRegistry();
        var grant = OciSources.For(Org, null, config).Single();
        Check(!OciSources.For(Guid.NewGuid(), null, config).Any());
        Check(grant.Contains("team/api") && !grant.Contains("team2/api") && !grant.Contains("team/../other"));
    }
}
