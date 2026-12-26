using System.Reflection;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Permissions;

public sealed class RightsTests
{
    private static readonly string[] All = [.. typeof(Permission).GetFields(BindingFlags.Public | BindingFlags.Static).Select(field => (string)field.GetValue(null)!)];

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
    public void A_check_inside_a_query_gives_the_same_answer()
    {
        bool[] choices = [true, false];
        foreach (var role in Enum.GetValues<MembershipRole>())
            foreach (var build in choices)
                foreach (var publish in choices)
                    foreach (var permission in All)
                    {
                        var member = Member(role, build, publish);
                        Assert.Equal(Rights.Of(member).Contains(permission), new[] { member }.AsQueryable().Allowed(permission).Any());
                    }
    }

    private static Membership Member(MembershipRole role, bool build, bool publish) =>
        new() { Issuer = "https://identity.test", Subject = "someone", Role = role, CanBuild = build, CanPublish = publish };
}
