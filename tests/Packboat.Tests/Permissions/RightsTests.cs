using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Permissions;

public sealed class RightsTests
{
    private static readonly Guid Org = Guid.NewGuid();
    private static readonly string[] All = [.. typeof(Permission).GetFields(BindingFlags.Public | BindingFlags.Static).Where(field => field.IsLiteral).Select(field => (string)field.GetValue(null)!)];

    [Fact]
    public void The_list_of_permissions_is_complete() => Assert.Equal(All.Order(), Permission.All.Order());

    [Fact]
    public void An_owner_may_do_everything_except_manage_the_installation()
    {
        Assert.Equal(All.Except([Permission.InstallationManage]).Order(), Rights.Of(Member(BuiltInRole.Owner)).Order());
        Assert.Equal(All.Order(), Rights.Of(Member(BuiltInRole.Administrator)).Order());
    }

    [Fact]
    public void A_developer_gets_what_the_owner_switched_on()
    {
        string[] read = [Permission.ApplicationsRead, Permission.InfrastructureRead, Permission.ProjectsRead];
        string[] build = [Permission.ApplicationsDeploy, Permission.ApplicationsEdit, Permission.ImagesBuild, Permission.SettingsEdit];
        Assert.Equal(read, Rights.Of(Member(BuiltInRole.Reader)).Order());
        Assert.Equal(read.Concat(build).Order(), Rights.Of(Member(BuiltInRole.Builder)).Order());
        Assert.Equal(read.Append(Permission.ImagesPublish).Order(), Rights.Of(Member(BuiltInRole.Publisher)).Order());
        Assert.Equal(Rights.Of(Member(BuiltInRole.Builder, BuiltInRole.Publisher)).Order(), Rights.Of(Member(BuiltInRole.Developer)).Order());
        Assert.Equal(read.Append(Permission.ProjectsMaintain).Order(), Rights.Of(Member(BuiltInRole.Reader), maintainsProject: true).Order());
    }

    [Fact]
    public async Task A_check_inside_a_query_gives_the_same_answer()
    {
        Membership[] members = [.. BuiltInRole.All.Keys.Select(role => Member(role)), Member("deployer"), Member()];
        members[^2].Give(["deployer"], AccessRules.None with { Roles = new Dictionary<string, string[]> { ["deployer"] = [Permission.ApplicationsDeploy] } });
        await using var portal = new PortalHost();
        await portal.SaveAsync([new Organization { Id = Org, Name = "Acme", Slug = "acme" }, .. members]);
        await using var scope = portal.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        foreach (var permission in All)
            Assert.Equal(members.Where(member => Rights.Of(member).Contains(permission)).Select(member => member.Id).Order(),
                (await db.Memberships.Allowed(permission).Select(member => member.Id).ToListAsync(TestContext.Current.CancellationToken)).Order());
    }

    [Fact]
    public async Task A_new_version_of_Packboat_leaves_everybody_what_they_had()
    {
        var folder = Directory.CreateTempSubdirectory("packboat-");
        try
        {
            await using var db = new SqlitePortalDb(new DbContextOptionsBuilder<SqlitePortalDb>().UseSqlite($"Data Source={Path.Combine(folder.FullName, "portal.db")};Pooling=False").Options);
            var stop = TestContext.Current.CancellationToken;
            await db.GetService<IMigrator>().MigrateAsync("ApprovedInAdvance", stop);
            await db.Database.ExecuteSqlAsync($"INSERT INTO Organizations (Id, Name, Slug, AccessRevision) VALUES ({Org}, 'Acme', 'acme', 0)", stop);
            foreach (var (subject, role, build, publish) in new[] { ("owner", 1, 0, 0), ("developer", 0, 1, 1), ("builder", 0, 1, 0), ("publisher", 0, 0, 1), ("reader", 0, 0, 0) })
                await db.Database.ExecuteSqlAsync($"INSERT INTO Memberships (Id, OrganizationId, Issuer, Subject, Role, CanBuild, CanPublish, Revision, OwnerGeneration) VALUES ({Guid.NewGuid()}, {Org}, 'x', {subject}, {role}, {build}, {publish}, 3, 2)", stop);
            foreach (var role in new[] { 0, 1 })
                await db.Database.ExecuteSqlAsync($"INSERT INTO Invitations (Id, OrganizationId, Email, Role, TokenHash, IsFirstOwner, InvitedByIssuer, InvitedBySubject, CreatedUtc, ExpiresUtc) VALUES ({Guid.NewGuid()}, {Org}, {$"{role}@example.com"}, {role}, {$"hash {role}"}, 0, 'x', 'owner', {DateTime.UtcNow}, {DateTime.UtcNow})", stop);

            await db.Database.MigrateAsync(stop);

            var members = await db.Memberships.AsNoTracking().ToListAsync(stop);
            Assert.Equal(5, members.Count);
            Assert.All(members, member => Assert.Equal([member.Subject], member.Roles));
            Assert.All(members, member => Assert.Equal(Permission.All.Where(BuiltInRole.All[member.Subject].Contains), member.Permissions));
            Assert.Equal([BuiltInRole.Developer, BuiltInRole.Owner], (await db.Invitations.OrderBy(row => row.Email).ToListAsync(stop)).Select(row => Assert.Single(row.Roles)));
            // What owners approved for the infrastructure still counts.
            await Rights.RefreshAsync(db, Org, stop);
            Assert.All(await db.Memberships.AsNoTracking().ToListAsync(stop), member => Assert.Equal((3, 2), (member.Revision, member.OwnerGeneration)));

            // Going back gives nobody more than they have.
            db.ChangeTracker.Clear();
            db.Roles.Add(new() { OrganizationId = Org, Name = "hr", Permissions = [Permission.AccessManage] });
            db.Roles.Add(new() { OrganizationId = Org, Name = "images", Permissions = [Permission.ImagesBuild] });
            db.Roles.Add(new() { OrganizationId = Org, Name = "azure", Permissions = [Permission.InfrastructureManage] });
            db.GroupRoles.Add(new() { OrganizationId = Org, Group = "admins", Roles = [BuiltInRole.Owner] });
            await db.SaveChangesAsync(stop);
            var rules = await AccessRules.ReadAsync(db, Org, stop);
            db.Memberships.AddRange(new[] { "azure", "hr", "images" }.Select(role => new Membership { OrganizationId = Org, Issuer = "x", Subject = role }.Give([role], rules)));
            // The version before can't take away what a group gave, so that doesn't go back.
            db.Memberships.Add(new Membership { OrganizationId = Org, Issuer = "x", Subject = "only in a group" }.PutIn(["admins"], rules));
            db.Memberships.Add(new Membership { OrganizationId = Org, Issuer = "x", Subject = "publisher in a group" }.Give([BuiltInRole.Publisher], rules).PutIn(["admins"], rules));
            db.Invitations.Add(new() { Id = Guid.NewGuid(), OrganizationId = Org, Email = "2@example.com", Roles = ["reader"], TokenHash = "hash 2", InvitedByIssuer = "x", InvitedBySubject = "owner", ExpiresUtc = DateTime.UtcNow });
            db.Invitations.Add(new() { Id = Guid.NewGuid(), OrganizationId = Org, Email = "3@example.com", Roles = ["owner"], TokenHash = "hash 3", InvitedByIssuer = "x", InvitedBySubject = "owner", ExpiresUtc = DateTime.UtcNow, NotForRegistration = "x y" });
            await db.SaveChangesAsync(stop);
            await db.GetService<IMigrator>().MigrateAsync("ApprovedInAdvance", stop);
            Assert.Equal(["azure 0 0 0 1", "builder 0 1 0 2", "developer 0 1 1 2", "hr 0 0 0 0", "images 0 0 0 0", "owner 1 1 1 2", "publisher 0 0 1 2", "publisher in a group 0 0 1 1", "reader 0 0 0 2"],
                await db.Database.SqlQueryRaw<string>("SELECT Subject || ' ' || Role || ' ' || CanBuild || ' ' || CanPublish || ' ' || OwnerGeneration AS Value FROM Memberships ORDER BY Subject").ToListAsync(stop));
            Assert.Equal(["0@example.com 0 0", "1@example.com 1 0", "2@example.com 0 1", "3@example.com 1 1"],
                await db.Database.SqlQueryRaw<string>("SELECT Email || ' ' || Role || ' ' || (RevokedUtc IS NOT NULL) AS Value FROM Invitations ORDER BY Email").ToListAsync(stop));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static Membership Member(params string[] roles) =>
        new Membership { OrganizationId = Org, Issuer = PortalHost.Issuer, Subject = $"{string.Join(' ', roles)} {Guid.NewGuid()}" }.Give(roles);
}
