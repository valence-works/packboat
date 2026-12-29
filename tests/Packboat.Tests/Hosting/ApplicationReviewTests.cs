using Microsoft.EntityFrameworkCore;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Hosting;

/// <summary>Someone reviews a deployment first, and confirms it up to half an hour later.</summary>
public sealed class ApplicationReviewTests : IAsyncLifetime
{
    private readonly Guid registry = Guid.NewGuid();
    private CloudWorkspace workspace = null!;
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        workspace = await CloudWorkspace.CreateAsync();
        await workspace.WithAsync(async db =>
        {
            db.Add(new ServiceEnvironment { OrganizationId = workspace.Organization, Id = workspace.Environment, Name = "Staging", NameKey = "STAGING", ExecutionTargetId = AzureEnvironment.TargetId(workspace.Environment) });
            db.Add(new WorkspaceResource { Id = registry, OrganizationId = workspace.Organization, Kind = ResourceKind.Registry, Name = "Shop", NameKey = "SHOP", Address = "acmeteam.azurecr.io" });
            return await db.SaveChangesAsync();
        });
    }

    public ValueTask DisposeAsync() => workspace.DisposeAsync();

    [Fact]
    public async Task A_reviewed_deployment_starts()
    {
        Assert.Null(await DeployAsync(Review()));
        Assert.Equal(1, await QueuedAsync());
    }

    [Fact]
    public async Task A_deployment_does_not_start_when_its_registry_left_the_workspace_after_the_review()
    {
        var review = Review();
        await workspace.WithAsync(db => db.Resources.Where(row => row.Id == registry).ExecuteDeleteAsync(Stop));

        Assert.Equal("changed", await DeployAsync(review));
        Assert.Equal(0, await QueuedAsync());
    }

    [Fact]
    public async Task A_deployment_does_not_start_when_an_operator_closed_that_part_of_the_registry_after_the_review() =>
        Assert.Equal("changed", await DeployAsync(Review(), ("Oci:Sources:shop:OrganizationId", workspace.Organization.ToString()),
            ("Oci:Sources:shop:Registry", "acmeteam.azurecr.io"), ("Oci:Sources:shop:RegistryId", registry.ToString()), ("Oci:Sources:shop:Namespace", "blog")));

    [Fact]
    public async Task A_start_command_needs_a_server_that_allows_it()
    {
        Assert.Equal("changed", await DeployAsync(Review(["sh", "-c", "exec web"])));
        Assert.Null(await DeployAsync(Review(["sh", "-c", "exec web"]), ("Oci:Commands", "true")));
        Assert.Equal(1, await QueuedAsync());
    }

    private ReviewedApplication Review(string[]? command = null)
    {
        var definition = Guid.NewGuid();
        var release = new AzureRelease(Guid.NewGuid(), new(definition, 1), "Orders", null,
            [AzureApplicationTests.Service("web") with { Image = "acmeteam.azurecr.io/shop/web@sha256:" + new string('0', 64), Command = command }]);
        return new(new(definition, workspace.Environment, "Orders", AzureApplicationAction.Deploy, release, null), [], null);
    }

    /// <returns>The code of the refusal, if it was refused.</returns>
    private Task<string?> DeployAsync(ReviewedApplication review, params (string, string?)[] settings) => workspace.WithAsync(async db =>
    {
        var config = Settings.Of(settings);
        var deployments = new AzureDeployments(db, workspace.Connections, null!, new(new(), new HostEnvironment("Production"), config), null!, config, TimeProvider.System);
        var place = (await deployments.PlaceAsync(workspace.Organization, workspace.Environment, Stop))!;
        return (await deployments.DeployAsync(workspace.Organization, place, review, [], "ann", Stop)).Refusal?.Code;
    });

    private Task<int> QueuedAsync() => workspace.WithAsync(db => db.CloudOperations.CountAsync(row => row.Kind == CloudOperationKind.Application, Stop));
}
