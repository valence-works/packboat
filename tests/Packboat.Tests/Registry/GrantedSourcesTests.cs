using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Registry;

/// <summary>Which images people can put in an application.</summary>
public sealed class GrantedSourcesTests : IAsyncLifetime
{
    private readonly string folder = Directory.CreateTempSubdirectory("packboat-sources-").FullName;
    private readonly Organization acme = new() { Id = Guid.NewGuid(), Name = "Acme", Slug = "acme" }, other = new() { Id = Guid.NewGuid(), Name = "Other", Slug = "other" };
    private SqlitePortalDb db = null!;

    public async ValueTask InitializeAsync()
    {
        db = new(new DbContextOptionsBuilder<SqlitePortalDb>().UseSqlite($"Data Source={Path.Combine(folder, "portal.db")};Pooling=False").Options);
        await db.Database.MigrateAsync();
        db.AddRange(acme, other);
        await db.SaveChangesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await db.DisposeAsync();
        Directory.Delete(folder, recursive: true);
    }

    [Fact]
    public async Task A_registry_that_Packboat_made_supplies_only_what_Packboat_put_there()
    {
        var made = await RegisterAsync(acme, "packboatmade.azurecr.io", connection: Guid.NewGuid());

        var source = Assert.Single(await GrantedAsync(Settings.Of(("Portal:Namespace", "packboat"))));

        Assert.Equal((made, "packboatmade.azurecr.io"), (source.RegistryId, source.Registry));
        Assert.True(source.Contains("packboat/hello"));
        Assert.False(source.Contains("somebody-else/hello"));
    }

    [Fact]
    public async Task A_registry_with_a_token_supplies_everything_that_its_token_can_read()
    {
        await RegisterAsync(acme, "acmeteam.azurecr.io");

        Assert.True(Assert.Single(await GrantedAsync(Settings.Of())).Contains("shop/website"));
    }

    [Fact]
    public async Task The_local_registry_keeps_its_folder_per_organization()
    {
        await RegisterAsync(acme, "127.0.0.1:5000");

        Assert.All(await GrantedAsync(Settings.Of(("Workspace:DevelopmentRegistry", "127.0.0.1:5000"), ("Oci:PublicDockerHub", "false"))), source => Assert.Contains(acme.Id.ToString("N"), source.Namespace));
    }

    [Fact]
    public async Task Nobody_gets_the_registry_of_another_organization()
    {
        await RegisterAsync(other, "theirs.azurecr.io");

        Assert.Empty(await GrantedAsync(Settings.Of()));
    }

    [Fact]
    public async Task An_operator_can_limit_a_registry_to_one_folder()
    {
        var registry = await RegisterAsync(acme, "acmeteam.azurecr.io");

        var source = Assert.Single(await GrantedAsync(Settings.Of(("Oci:Sources:shop:OrganizationId", acme.Id.ToString()), ("Oci:Sources:shop:Registry", "acmeteam.azurecr.io"),
            ("Oci:Sources:shop:RegistryId", registry.ToString()), ("Oci:Sources:shop:Namespace", "shop"))));

        Assert.Equal("shop", source.Id);
        Assert.False(source.Contains("website"));
    }

    [Fact]
    public async Task A_mistake_in_that_limit_does_not_open_the_whole_registry()
    {
        var registry = await RegisterAsync(acme, "acmeteam.azurecr.io");

        Assert.Empty(await GrantedAsync(Settings.Of(("Oci:Sources:shop:OrganizationId", acme.Id.ToString()), ("Oci:Sources:shop:Registry", "acmeteam.azurecr.io"),
            ("Oci:Sources:shop:RegistryId", registry.ToString()), ("Oci:Sources:shop:Namespace", "/shop"))));
    }

    private Task<OciSource[]> GrantedAsync(IConfiguration settings) => OciRuntimeEndpoints.GrantedSourcesAsync(acme.Id, db, settings, TestContext.Current.CancellationToken);

    private async Task<Guid> RegisterAsync(Organization owner, string address, Guid? connection = null)
    {
        var registry = new WorkspaceResource { Id = Guid.NewGuid(), OrganizationId = owner.Id, Kind = ResourceKind.Registry, Name = address, NameKey = address.ToUpperInvariant(), Address = address, CloudConnectionId = connection };
        // The registry isn't the only thing that people register.
        db.AddRange(registry, new WorkspaceResource { Id = Guid.NewGuid(), OrganizationId = owner.Id, Kind = ResourceKind.Feed, Name = "Feed", NameKey = "FEED", Address = "https://feed.example/index.json" });
        await db.SaveChangesAsync();
        return registry.Id;
    }
}
