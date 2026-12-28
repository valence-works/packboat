using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Installation;

public sealed class InstallationDataTests : IAsyncLifetime
{
    private const string Address = "https://packboat.example.com/identity/realms/packboat";
    private readonly string file = Path.Combine(Path.GetTempPath(), $"packboat-{Guid.NewGuid():N}.db");
    private SqlitePortalDb db = null!;
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_first_owner_gets_the_organization()
    {
        await InstallationData.CreateOrganizationAsync(db, Address, new("Acme & Sons", "subject-1", "Ann", "ann@example.com"), Stop);

        var organization = await db.Organizations.SingleAsync(Stop);
        Assert.Equal(("Acme & Sons", "acme-sons"), (organization.Name, organization.Slug));
        var owner = await db.Memberships.SingleAsync(Stop);
        Assert.Equal((organization.Id, Address, "subject-1", BuiltInRole.Owner, "ann@example.com", "Ann"),
            (owner.OrganizationId, owner.Issuer, owner.Subject, Assert.Single(owner.Roles), owner.Email, owner.DisplayName));
    }

    [Theory]
    [InlineData("Über Café", "uber-cafe")]
    [InlineData("日本", "organization")]
    [InlineData("X", "organization-x")]
    public async Task Every_name_gets_a_usable_short_name(string name, string slug)
    {
        await InstallationData.CreateOrganizationAsync(db, Address, new(name, "subject-1", "Ann", "ann@example.com"), Stop);
        Assert.Equal(slug, (await db.Organizations.SingleAsync(Stop)).Slug);
    }

    [Fact]
    public async Task The_database_knows_what_it_made_in_the_cloud()
    {
        await InstallationData.CreateOrganizationAsync(db, Address, new("Acme", "subject-1", "Ann", "ann@example.com"), Stop);
        var organization = await InstallationData.OrganizationAsync(db, Stop);
        var (known, application, lost) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        db.AddRange(
            new ServiceEnvironment { Id = known, OrganizationId = organization, Name = "Production", NameKey = "production", ExecutionTargetId = AzureEnvironment.TargetId(known) },
            new ServiceEnvironment { Id = Guid.NewGuid(), OrganizationId = organization, Name = "Laptop", NameKey = "laptop" },
            Done(CloudOperationKind.Environment, new EnvironmentProvisionInput("Production", known, true)),
            Done(CloudOperationKind.Registry, new RegistryProvisionInput("Images", "acmeimages")),
            Done(CloudOperationKind.Application, new AzureApplicationInput(application, known, "Shop", AzureApplicationAction.Remove, null, null)),
            Done(CloudOperationKind.Application, new AzureApplicationInput(lost, known, "Blog", AzureApplicationAction.Remove, null, null), CloudOperationStatus.Discarded),
            new ApplicationMail { OrganizationId = organization, Target = "shop", Name = "shop-down", Actor = "Ann" },
            new SavedCloudConnection { Id = Guid.NewGuid(), OrganizationId = organization, Name = "Shop", Provider = "azure", Place = "subscription/shop", Settings = "{}", Credential = "", SavedBy = "Ann" },
            // It can have made the registry before it failed, and Packboat can try it again.
            Done(CloudOperationKind.Registry, new RegistryProvisionInput("Halfway", "acmehalfway"), CloudOperationStatus.Failed));
        await db.SaveChangesAsync(Stop);

        var found = await InstallationData.ListCloudAsync(db, Stop);
        Assert.Equal([known], found.Environments);
        Assert.Equal([known], found.Databases);
        Assert.Equal([$"{known}/{application}"], found.Applications);
        Assert.Equal(["acmehalfway", "acmeimages"], found.Registries.Order());
        Assert.Equal(["shop-down"], found.Mails);
        Assert.Equal(["subscription/shop"], found.Connections);

        CloudOperation Done(CloudOperationKind kind, object input, CloudOperationStatus status = CloudOperationStatus.Succeeded) => new()
        {
            Id = Guid.NewGuid(), OrganizationId = organization, ConnectionId = Guid.NewGuid(), ScopeHash = "hash", Kind = kind, Status = status,
            Target = Guid.NewGuid().ToString(), Input = System.Text.Json.JsonSerializer.Serialize(input, PortalJson.Options), Actor = "Ann", RequestedUtc = DateTime.UtcNow
        };
    }

    [Fact]
    public async Task An_installation_that_stopped_between_two_changes_of_the_database_can_be_repeated()
    {
        await db.Database.EnsureDeletedAsync(Stop);
        await db.Database.MigrateAsync(db.Database.GetMigrations().First(), Stop);
        // The lock of the portal that was killed.
        await db.Database.ExecuteSqlAsync($"INSERT INTO __EFMigrationsLock (Id, Timestamp) VALUES (1, '2026-12-25')", Stop);

        await InstallationData.RequireUnusedAsync(db, Stop);
        await Infrastructure.MigrateAsync(db, Stop).WaitAsync(TimeSpan.FromSeconds(30), Stop);

        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Stop));
    }

    [Fact]
    public async Task Ending_sessions_only_affects_who_signed_in_before_it()
    {
        var now = DateTime.UtcNow;
        var (early, late, other) = (Person("ann", now.AddHours(-1)), Person("ann", now.AddHours(1)), Person("bo", now.AddHours(-1)));
        var unmarked = new ClaimsPrincipal(new ClaimsIdentity([new("sub", "ann")]));
        Assert.False(await SignedIn.IsEndedAsync(db, unmarked, Stop));

        await InstallationData.EndSessionsAsync(db, "ann", now.AddHours(-3), Stop);
        Assert.False(await SignedIn.IsEndedAsync(db, early, Stop));
        await InstallationData.EndSessionsAsync(db, "ann", now, Stop);

        Assert.True(await SignedIn.IsEndedAsync(db, early, Stop));
        Assert.True(await SignedIn.IsEndedAsync(db, unmarked, Stop));
        Assert.False(await SignedIn.IsEndedAsync(db, late, Stop));
        Assert.False(await SignedIn.IsEndedAsync(db, other, Stop));

        static ClaimsPrincipal Person(string subject, DateTime at)
        {
            var identity = new ClaimsIdentity([new("sub", subject)]);
            SignedIn.Mark(identity, Address, "packboat", new(at));
            return new(identity);
        }
    }

    [Fact]
    public async Task An_interrupted_installation_can_be_repeated()
    {
        NewOrganization owner = new("Acme", "subject-1", "Ann", "ann@example.com");
        await InstallationData.CreateOrganizationAsync(db, Address, owner, Stop);
        db.ChangeTracker.Clear();
        await InstallationData.CreateOrganizationAsync(db, Address, owner, Stop);
        Assert.Equal((1, 1), (await db.Organizations.CountAsync(Stop), await db.Memberships.CountAsync(Stop)));
    }

    [Fact]
    public async Task Repeating_an_interrupted_installation_uses_the_last_answers()
    {
        await InstallationData.CreateOrganizationAsync(db, "https://typo.example.com/identity/realms/packboat", new("Amce", "subject-1", "An", "an@example.com"), Stop);
        db.ChangeTracker.Clear();
        await InstallationData.CreateOrganizationAsync(db, Address, new("Acme", "subject-2", "Ann", "ann@example.com"), Stop);
        db.ChangeTracker.Clear();

        Assert.Equal(("Acme", "acme"), await db.Organizations.Select(row => ValueTuple.Create(row.Name, row.Slug)).SingleAsync(Stop));
        Assert.Equal((Address, "subject-2", "ann@example.com"), await db.Memberships.Select(row => ValueTuple.Create(row.Issuer, row.Subject, row.Email)).SingleAsync(Stop));
    }

    [Theory]
    [InlineData("member")]
    [InlineData("invitation")]
    [InlineData("application")]
    [InlineData("environment")]
    public async Task An_organization_that_is_in_use_is_never_taken_over(string use)
    {
        await InstallationData.CreateOrganizationAsync(db, Address, new("Acme", "subject-1", "Ann", "ann@example.com"), Stop);
        var organization = (await db.Organizations.SingleAsync(Stop)).Id;
        db.Add(use switch
        {
            "member" => new Membership { OrganizationId = organization, Issuer = Address, Subject = "subject-2" }.Give([BuiltInRole.Developer]),
            "invitation" => new OrganizationInvitation { Id = Guid.NewGuid(), OrganizationId = organization, Email = "bo@example.com", Roles = [BuiltInRole.Developer], TokenHash = "hash",
                InvitedByIssuer = Address, InvitedBySubject = "subject-1", CreatedUtc = DateTime.UtcNow, ExpiresUtc = DateTime.UtcNow.AddDays(1) },
            "application" => new ApplicationVersion { OrganizationId = organization, DefinitionId = Guid.NewGuid(), Version = 1, Name = "Shop", Document = "{}" },
            _ => (object)new ServiceEnvironment { OrganizationId = organization, Id = Guid.NewGuid(), Name = "Test", NameKey = "TEST" }
        });
        await db.SaveChangesAsync(Stop);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            InstallationData.CreateOrganizationAsync(db, Address, new("Acme", "subject-3", "Eve", "eve@example.com"), Stop));
        Assert.Equal(use == "member" ? 2 : 1, await db.Memberships.CountAsync(row => row.Subject != "subject-3", Stop));
    }

    [Fact]
    public async Task An_installation_that_stopped_before_its_database_was_ready_can_be_repeated()
    {
        await db.Database.EnsureDeletedAsync(Stop);
        await InstallationData.RequireUnusedAsync(db, Stop);
    }

    [Fact]
    public async Task Members_and_invitations_follow_a_new_address()
    {
        await InstallationData.CreateOrganizationAsync(db, Address, new("Acme", "subject-1", "Ann", "ann@example.com"), Stop);
        var organization = (await db.Organizations.SingleAsync(Stop)).Id;
        db.Invitations.Add(new OrganizationInvitation { Id = Guid.NewGuid(), OrganizationId = organization, Email = "bo@example.com", Roles = [BuiltInRole.Developer], TokenHash = "hash",
            InvitedByIssuer = Address, InvitedBySubject = "subject-1", RedeemedByIssuer = Address, RedeemedBySubject = "subject-2",
            CreatedUtc = DateTime.UtcNow, ExpiresUtc = DateTime.UtcNow.AddDays(1) });
        await db.SaveChangesAsync(Stop);
        db.ChangeTracker.Clear();

        const string moved = "https://ship.example.com/identity/realms/packboat";
        await InstallationData.MoveMembersAsync(db, moved, Stop);
        await InstallationData.MoveMembersAsync(db, moved, Stop);

        Assert.Equal((moved, "subject-1"), await db.Memberships.Select(row => ValueTuple.Create(row.Issuer, row.Subject)).SingleAsync(Stop));
        Assert.Equal((moved, moved), await db.Invitations.Select(row => ValueTuple.Create(row.InvitedByIssuer, row.RedeemedByIssuer)).SingleAsync(Stop));
    }

    [Fact]
    public async Task A_copy_of_the_database_is_complete_and_replaces_an_older_copy()
    {
        var copy = file + ".copy";
        try
        {
            await InstallationData.CopyAsync(db, copy, Stop);
            await InstallationData.CreateOrganizationAsync(db, Address, new("Acme", "subject-1", "Ann", "ann@example.com"), Stop);
            await InstallationData.CopyAsync(db, copy, Stop);

            await using var restored = new SqlitePortalDb(new DbContextOptionsBuilder<SqlitePortalDb>().UseSqlite($"Data Source={copy};Pooling=False").Options);
            Assert.Equal("Acme", (await restored.Organizations.SingleAsync(Stop)).Name);
            Assert.False(restored.Database.HasPendingModelChanges());
            Assert.Empty(await restored.Database.GetPendingMigrationsAsync(Stop));
        }
        finally { File.Delete(copy); }
    }

    [Fact]
    public async Task A_deployment_that_a_worker_is_busy_with_is_noticed()
    {
        var now = new DateTime(2026, 12, 25, 12, 0, 0, DateTimeKind.Utc);
        var work = await DeployAsync(CloudOperationStatus.DeployQueued);
        Assert.False(await InstallationData.IsDeployingAsync(db, now, Stop));
        work.LeaseUntilUtc = now.AddMinutes(2);
        await db.SaveChangesAsync(Stop);
        Assert.True(await InstallationData.IsDeployingAsync(db, now, Stop));
        Assert.False(await InstallationData.IsDeployingAsync(db, now.AddMinutes(3), Stop));
    }

    [Fact]
    public async Task After_a_restore_unfinished_deployments_wait_for_a_person()
    {
        var busy = await DeployAsync(CloudOperationStatus.DeployQueued);
        var done = await DeployAsync(CloudOperationStatus.Succeeded);
        var project = new ImageProject { Id = Guid.NewGuid(), OrganizationId = busy.OrganizationId, Name = "Shop", BaseImage = "", Repository = "", ShellSettings = "{}" };
        var package = new PackageVersion { Id = Guid.NewGuid(), OrganizationId = busy.OrganizationId, ProjectId = project.Id, PackageId = "Shop", Version = "1.0.0", Sha512 = "hash" };
        var build = new Operation { Id = Guid.NewGuid(), OrganizationId = busy.OrganizationId, ProjectId = project.Id, PackageId = package.Id, Kind = OperationKind.Build, Status = OperationStatus.Running, InputJson = "{}" };
        var mail = new ApplicationMail { OrganizationId = busy.OrganizationId, Target = "shop", Name = "shop-down", Email = "ann@example.com", Actor = "Ann", Applied = "{}", Confirmed = true };
        db.AddRange(project, package, build, mail, new ProjectBuild { OrganizationId = busy.OrganizationId, ProjectId = project.Id, Id = build.Id, OperationId = build.Id, RequestedBy = "pipeline", RequestedUtc = DateTime.UtcNow });
        await db.SaveChangesAsync(Stop);
        await InstallationData.StopUnfinishedWorkAsync(db, Stop);
        db.ChangeTracker.Clear();

        var rows = await db.CloudOperations.ToDictionaryAsync(row => row.Id, Stop);
        Assert.Equal((CloudOperationStatus.Failed, null, null), (rows[busy.Id].Status, rows[busy.Id].ActiveTarget, rows[busy.Id].LeaseUntilUtc));
        Assert.Contains("restored from a backup", rows[busy.Id].Error, StringComparison.Ordinal);
        Assert.Equal(OperationStatus.Failed, (await db.Operations.SingleAsync(Stop)).Status);
        Assert.Contains("restored from a backup", (await db.ProjectBuilds.SingleAsync(row => row.CompletedUtc != null, Stop)).Error, StringComparison.Ordinal);
        // Somebody may have switched it off since. The worker finds out what Azure has.
        var after = await db.ApplicationMails.SingleAsync(Stop);
        Assert.Equal(("ann@example.com", null, null, true), (after.Email, after.Applied, after.Confirmed, after.StartedUtc is not null));
        Assert.Equal((CloudOperationStatus.Succeeded, null), (rows[done.Id].Status, rows[done.Id].Error));
    }

    private async Task<CloudOperation> DeployAsync(CloudOperationStatus status)
    {
        if (!await db.Organizations.AnyAsync(Stop))
            await InstallationData.CreateOrganizationAsync(db, Address, new("Acme", "subject-1", "Ann", "ann@example.com"), Stop);
        var target = status == CloudOperationStatus.Succeeded ? null : "shop";
        var work = new CloudOperation { Id = Guid.NewGuid(), OrganizationId = (await db.Organizations.SingleAsync(Stop)).Id, ConnectionId = Guid.NewGuid(), ScopeHash = "scope",
            Kind = CloudOperationKind.Application, Status = status, Target = "shop", ActiveTarget = target, Input = "{}", Actor = "Ann", RequestedUtc = DateTime.UtcNow };
        db.Add(work);
        await db.SaveChangesAsync(Stop);
        return work;
    }

    public async ValueTask InitializeAsync()
    {
        db = new SqlitePortalDb(new DbContextOptionsBuilder<SqlitePortalDb>().UseSqlite($"Data Source={file};Pooling=False;Foreign Keys=True").Options);
        await db.Database.MigrateAsync(Stop);
    }

    public async ValueTask DisposeAsync()
    {
        await db.DisposeAsync();
        File.Delete(file);
    }
}
