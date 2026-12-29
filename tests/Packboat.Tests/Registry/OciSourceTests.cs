using Microsoft.Extensions.Configuration;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Registry;

public sealed class OciSourceTests
{
    private static readonly Guid Org = Guid.NewGuid();

    private static IConfiguration PrivateRegistry() => Settings.Of(("Oci:Sources:review:OrganizationId", Org.ToString()),
        ("Oci:Sources:review:Registry", "review.azurecr.io"), ("Oci:Sources:review:RegistryId", Guid.NewGuid().ToString()),
        ("Oci:Sources:review:Namespace", "team"));

    [Fact]
    public void Local_workspace_gets_public_Docker_Hub_by_default()
    {
        var hub = OciSources.For(Org, "127.0.0.1:5000", Settings.Of()).Single(s => s.Id == "docker-hub");
        Check(hub.Registry == "docker.io" && hub.RegistryId is null && hub.Contains("library/mongo") && hub.Contains("team/app"));
    }

    [Fact]
    public void Docker_Hub_is_absent_when_not_local_disabled_or_other_sources_are_configured()
    {
        Check(!OciSources.For(Org, null, Settings.Of()).Any());
        Check(OciSources.For(Org, "127.0.0.1:5000", Settings.Of(("Oci:PublicDockerHub", "false"))).All(s => s.Id != "docker-hub"));
        Check(OciSources.For(Org, "127.0.0.1:5000", PrivateRegistry()).All(s => s.Id != "docker-hub"));
    }

    [Fact]
    public void Other_public_registries_come_with_Docker_Hub_unless_an_operator_limits_them()
    {
        Assert.Equal(["docker.io", "quay.io", "ghcr.io", "mcr.microsoft.com"], Registries(("Oci:PublicDockerHub", "true")));
        Assert.Empty(Registries(("Oci:PublicDockerHub", "false")));

        (string, string?)[] limit = [("Oci:PublicDockerHub", "true"), ("Oci:Sources:ours:OrganizationId", Org.ToString()), ("Oci:Sources:ours:Registry", "GHCR.io"), ("Oci:Sources:ours:Namespace", "acme")];
        // The mistake in the name closes the registry, and doesn't open all of it.
        Assert.Equal(["docker.io", "quay.io", "mcr.microsoft.com"], Registries(limit));
        limit[2] = ("Oci:Sources:ours:Registry", "ghcr.io");
        Assert.Equal("acme", OciSources.For(Org, null, Settings.Of(limit)).Single(source => source.Registry == "ghcr.io").Namespace);
        // What another organization may use says nothing about this one.
        limit[1] = ("Oci:Sources:ours:OrganizationId", Guid.NewGuid().ToString());
        Assert.Contains("ghcr.io", Registries(limit));
        // Also when its key is the name of the registry.
        Assert.Contains("ghcr.io", Registries([.. limit.Select(setting => (setting.Item1.Replace("ours", "github"), setting.Item2))]));

        static string[] Registries(params (string, string?)[] settings) => [.. OciSources.For(Org, null, Settings.Of(settings)).Select(source => source.Registry)];
    }

    [Fact]
    public void A_start_command_is_off_where_an_operator_chose_the_images()
    {
        Assert.True(Allowed("127.0.0.1:5000"));
        Assert.True(Allowed(null, ("Oci:PublicDockerHub", "true")));
        Assert.False(Allowed(null));
        Assert.False(Allowed("127.0.0.1:5000", ("Oci:PublicDockerHub", "false")));
        Assert.False(StartCommand.Allowed(Org, "127.0.0.1:5000", PrivateRegistry()));
        Assert.True(Allowed(null, ("Oci:Commands", "true")));
        Assert.False(Allowed(null, ("Oci:PublicDockerHub", "true"), ("Oci:Commands", "false")));

        // One registry where everybody can publish is enough to run anything. Only Microsoft publishes to its own.
        var limits = new[] { "docker.io", "quay.io", "ghcr.io" }.Select((registry, i) => (Key: registry == "docker.io" ? "docker-hub" : "ours" + i, registry))
            .SelectMany(grant => new (string, string?)[] { ($"Oci:Sources:{grant.Key}:OrganizationId", Org.ToString()),
                ($"Oci:Sources:{grant.Key}:Registry", grant.registry), ($"Oci:Sources:{grant.Key}:Namespace", "acme") }).Prepend(("Oci:PublicDockerHub", "true")).ToArray();
        Assert.True(Allowed(null, limits[..^3]));
        Assert.False(Allowed(null, limits));
        Assert.Contains(OciSources.For(Org, null, Settings.Of(limits)), source => source.Id == "public-microsoft");
        Assert.True(Allowed(null, [.. limits, ("Oci:Commands", "true")]));
        // The limits of one organization say nothing about another.
        Assert.True(StartCommand.Allowed(Guid.NewGuid(), null, Settings.Of(limits)));
        // An operator can also give one organization a whole registry.
        Assert.True(Allowed(null, ("Oci:Sources:all:OrganizationId", Org.ToString()), ("Oci:Sources:all:Registry", "quay.io"), ("Oci:Sources:all:Namespace", "")));

        static bool Allowed(string? local, params (string, string?)[] settings) => StartCommand.Allowed(Org, local, Settings.Of(settings));
    }

    [Fact]
    public void Local_namespaces_belong_to_one_organization()
    {
        var other = Guid.NewGuid();
        foreach (var source in OciSources.For(other, "127.0.0.1:5000", Settings.Of()).Where(s => s.Id is "local" or "built"))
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
