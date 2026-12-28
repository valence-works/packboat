using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Installation;

public sealed class InstallationNamespaceTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly Guid Connection = Guid.NewGuid();

    private static IConfiguration Installation(string? name)
    {
        var azure = $"Cloud:Connections:{Connection}:Azure:";
        return Settings.Of(("Portal:Namespace", name), ($"Cloud:Connections:{Connection}:OrganizationId", Org.ToString()),
            ($"Cloud:Connections:{Connection}:Name", "Azure"), ($"Cloud:Connections:{Connection}:Provider", "azure"),
            (azure + "SubscriptionId", Org.ToString()), (azure + "TenantId", Org.ToString()), (azure + "PublisherPrincipalId", Org.ToString()),
            (azure + "Location", "westeurope"), (azure + "ResourceGroup", "apps"));
    }

    private static CloudConnection Azure(string? name)
    {
        var configuration = Installation(name);
        return new CloudConnections(configuration, [new AzureCloudConnectionDefinition(configuration)], new(configuration)).FromServer(Org).Single();
    }

    [Fact]
    public void An_installation_from_before_the_rename_keeps_its_name() => Assert.Equal("nuplane", InstallationNamespace.Of(Installation(null)));

    [Fact]
    public void A_new_installation_is_called_packboat() => Assert.Equal("packboat", InstallationNamespace.Of(Installation("packboat")));

    [Theory]
    [InlineData("Packboat")]
    [InlineData("team/a")]
    [InlineData("")]
    public void Any_other_name_stops_the_program(string name) =>
        Assert.Throws<InvalidOperationException>(() => InstallationNamespace.Of(Installation(name)));

    [Fact]
    public void A_registry_made_by_Packboat_takes_images_under_the_name_of_the_installation()
    {
        Check(ManagedRegistry.IsRepository(Installation("packboat"), "packboat/shop") && !ManagedRegistry.IsRepository(Installation("packboat"), "nuplane/shop"));
        Check(ManagedRegistry.IsRepository(Installation(null), "nuplane/shop") && !ManagedRegistry.IsRepository(Installation(null), "packboat/shop"));
        Check(!ManagedRegistry.IsRepository(Installation("packboat"), "packboat/../shop"));
    }

    [Theory]
    [InlineData(null, "nuplane/")]
    [InlineData("packboat", "packboat/")]
    public void The_review_of_a_new_registry_shows_the_path_that_gets_access(string? name, string path) =>
        Assert.Contains($"repositories under {path}.", Azure(name).Scope.RegistryTarget("shopimages")!.Description, StringComparison.Ordinal);

    // Changing these would cut an existing installation off from its Pulumi state and its images.
    [Theory]
    [InlineData(null, "nuplane-registries", "StringLike 'nuplane/*'")]
    [InlineData("packboat", "packboat-registries", "StringLike 'packboat/*'")]
    public void Azure_and_Pulumi_know_a_registry_by_the_name_of_the_installation(string? name, string project, string condition)
    {
        Assert.Equal(project, AzureCloudProvider.RegistryProject(Azure(name).AzureScope()));
        Assert.EndsWith(condition, AzureCloudProvider.RepositoryCondition(Azure(name).AzureScope()), StringComparison.Ordinal);
    }

    // The hash of the connection is saved with every pending approval.
    [Fact]
    public void The_name_does_not_change_a_connection_that_was_already_approved()
    {
        var connection = Azure(null);
        Assert.DoesNotContain("nuplane", JsonSerializer.Serialize(connection.Scope, connection.Scope.GetType(), PortalJson.Options), StringComparison.Ordinal);
        Assert.Equal(connection.ScopeHash, Azure("packboat").ScopeHash);
    }

    [Theory]
    [InlineData(null, "nuplane")]
    [InlineData("packboat", "packboat")]
    public void Images_built_for_the_local_registry_belong_to_one_organization(string? name, string prefix)
    {
        var built = OciSources.For(Org, "127.0.0.1:5000", Installation(name)).Single(source => source.Id == "built");
        Assert.Equal($"{prefix}/{Org:N}", built.Namespace);
        Check(OciSources.BelongsToAnother(Guid.NewGuid(), built.Namespace + "/shop") && !OciSources.BelongsToAnother(Org, built.Namespace + "/shop"));
    }
}
