using System.Reflection;
using Microsoft.EntityFrameworkCore;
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
    public void An_owner_may_do_everything_except_manage_the_installation() =>
        Assert.Equal(All.Except([Permission.InstallationManage]).Order(), Rights.Of(Member(MembershipRole.Owner, false, false)).Order());

    [Fact]
    public void A_developer_gets_what_the_owner_switched_on()
    {
        string[] read = [Permission.ApplicationsRead, Permission.InfrastructureRead, Permission.ProjectsRead];
        string[] build = [Permission.ApplicationsDeploy, Permission.ApplicationsEdit, Permission.ImagesBuild, Permission.SettingsEdit];
        Assert.Equal(read, Rights.Of(Member(MembershipRole.Developer, false, false)).Order());
        Assert.Equal(read.Concat(build).Order(), Rights.Of(Member(MembershipRole.Developer, true, false)).Order());
        Assert.Equal(read.Append(Permission.ImagesPublish).Order(), Rights.Of(Member(MembershipRole.Developer, false, true)).Order());
        Assert.Equal(read.Append(Permission.ProjectsMaintain).Order(), Rights.Of(Member(MembershipRole.Developer, false, false), maintainsProject: true).Order());
    }

    [Fact]
    public async Task A_check_inside_a_query_gives_the_same_answer()
    {
        bool[] choices = [true, false];
        Membership[] members = [.. from role in Enum.GetValues<MembershipRole>() from build in choices from publish in choices select Member(role, build, publish)];
        await using var portal = new PortalHost();
        await portal.SaveAsync([new Organization { Id = Org, Name = "Acme", Slug = "acme" }, .. members]);
        await using var scope = portal.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        foreach (var permission in All)
            Assert.Equal(members.Where(member => Rights.Of(member).Contains(permission)).Select(member => member.Id).Order(),
                (await db.Memberships.Allowed(permission).Select(member => member.Id).ToListAsync(TestContext.Current.CancellationToken)).Order());
    }

    private static Membership Member(MembershipRole role, bool build, bool publish) =>
        new() { OrganizationId = Org, Issuer = PortalHost.Issuer, Subject = $"{role} {build} {publish}", Role = role, CanBuild = build, CanPublish = publish };
}
