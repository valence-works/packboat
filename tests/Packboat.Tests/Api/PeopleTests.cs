using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;

namespace Packboat.Tests.Api;

public sealed class PeopleTests(PortalHost portal) : ApiTests(portal)
{
    private static readonly string[] Owner = [.. Permission.All.Except([Permission.InstallationManage])];

    [Fact]
    public async Task A_role_of_the_organization_works_for_people_and_a_change_counts_at_once()
    {
        var (ann, bo) = (await MemberAsync("ann", BuiltInRole.Owner), await MemberAsync("bo", BuiltInRole.Reader));
        using var http = await KeyAsync("admin", Owner);
        var client = new PackboatClient(http);
        using var browser = await Portal.SignInAsync(bo.Subject);
        async Task<HttpStatusCode> MembersAsync() => (await browser.GetAsync($"/api/orgs/{Acme.Id}/access", Stop)).StatusCode;

        var hr = (await client.Roles.SaveAsync(new("hr", [Permission.AccessManage]), Stop)).OrThrow();
        Assert.Equal((false, null, null), (hr.BuiltIn, hr.Projects, hr.Environments));
        Assert.Equal(HttpStatusCode.Forbidden, await MembersAsync());
        var member = (await client.Members.SetRolesAsync(bo.Id, ["reader", "hr"], Stop)).OrThrow();
        Assert.Equal(["hr", "reader"], member.Roles);
        Assert.Contains(Permission.AccessManage, member.Permissions);
        Assert.Equal(HttpStatusCode.OK, await MembersAsync());

        // Bo may let people in, but can't make anybody more than Bo is.
        var refused = await browser.PutAsJsonAsync($"/api/orgs/{Acme.Id}/access/members/{bo.Id}", new { Role = "Owner", CanBuild = true, CanPublish = true, Revision = 1 }, Stop);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsJsonAsync($"/api/orgs/{Acme.Id}/invitations", new { Email = "eve@example.com", Role = "Owner" }, Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.DeleteAsync($"/api/orgs/{Acme.Id}/access/members/{ann.Id}?revision={ann.Revision}", Stop)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.PostAsJsonAsync($"/api/orgs/{Acme.Id}/invitations", new { Email = "eve@example.com", Role = "Developer" }, Stop)).StatusCode);

        (await client.Roles.SaveAsync(new("hr", [Permission.ApplicationsRead]), Stop)).OrThrow();
        Assert.Equal(HttpStatusCode.Forbidden, await MembersAsync());
        Assert.Equal("in-use", Problem(await client.Roles.RemoveAsync("hr", Stop)));
        (await client.Members.SetRolesAsync(bo.Id, ["reader"], Stop)).OrThrow();
        (await client.Roles.RemoveAsync("hr", Stop)).OrThrow();
        Assert.Equal(BuiltInRole.All.Keys, (await client.Roles.ListAsync(Stop)).OrThrow().Select(role => role.Name));
    }

    [Fact]
    public async Task Nobody_hands_out_or_takes_away_more_than_they_have()
    {
        var (admin, reader) = (await MemberAsync("admin", BuiltInRole.Administrator), await MemberAsync("reader", BuiltInRole.Reader));
        await MemberAsync("owner", BuiltInRole.Owner);
        using var all = await KeyAsync("all", Permission.All);
        (await new PackboatClient(all).Roles.SaveAsync(new("deployer", [Permission.ApplicationsDeploy]), Stop)).OrThrow();
        using var http = await KeyAsync("people", [Permission.AccessManage, .. BuiltInRole.All[BuiltInRole.Reader]]);
        var client = new PackboatClient(http);

        const string missing = "missing-permission";
        Assert.Equal(missing, Problem(await client.Members.SetRolesAsync(reader.Id, ["owner"], Stop)));
        Assert.Equal(missing, Problem(await client.Members.SetRolesAsync(admin.Id, ["reader"], Stop)));
        Assert.Equal(missing, Problem(await client.Members.RemoveAsync(admin.Id, Stop)));
        Assert.Equal(missing, Problem(await client.Invitations.CreateAsync(new("eve@example.com", ["developer"]), Stop)));
        Assert.Equal(missing, Problem(await client.Roles.SaveAsync(new("strong", [Permission.ImagesBuild]), Stop)));
        Assert.Equal(missing, Problem(await client.Roles.SaveAsync(new("deployer", [Permission.ApplicationsRead]), Stop)));
        Assert.Equal(missing, Problem(await client.Roles.RemoveAsync("deployer", Stop)));
        Assert.Equal(missing, Problem(await client.Keys.CreateAsync(new("strong", Role: "deployer"), Stop)));
        var invitation = (await new PackboatClient(all).Invitations.CreateAsync(new("ann@example.com", ["developer"]), Stop)).OrThrow().Invitation;
        Assert.Equal(missing, Problem(await client.Invitations.RevokeAsync(invitation.Id, Stop)));
        // Removing somebody ends the links for their address too, so that takes the same.
        var ann = await MemberAsync("ann", BuiltInRole.Reader, "Ann@example.com");
        Assert.Equal(missing, Problem(await client.Members.RemoveAsync(ann.Id, Stop)));
        Assert.Equal([invitation.Id], (await client.Invitations.ListAsync(Stop)).OrThrow().Select(row => row.Id));
        (await new PackboatClient(all).Members.RemoveAsync(ann.Id, Stop)).OrThrow();
        Assert.Empty((await client.Invitations.ListAsync(Stop)).OrThrow());
        (await client.Members.RemoveAsync(reader.Id, Stop)).OrThrow();
        Assert.Equal(2, (await client.Members.ListAsync(Stop)).OrThrow().Length);
    }

    [Fact]
    public async Task Who_only_manages_projects_makes_nobody_a_maintainer()
    {
        var project = Seed.CreateSampleProject(Acme.Id);
        await Portal.SaveAsync(project);
        var (ann, bo) = (await MemberAsync("ann", BuiltInRole.Owner), await MemberAsync("bo", BuiltInRole.Reader));
        using var http = await KeyAsync("admin", Permission.All);
        var client = new PackboatClient(http);
        (await client.Roles.SaveAsync(new("projects", [Permission.ProjectsRead, Permission.ProjectsManage]), Stop)).OrThrow();
        (await client.Members.SetRolesAsync(bo.Id, ["projects"], Stop)).OrThrow();
        async Task<HttpStatusCode> MaintainAsync(Membership sender)
        {
            using var browser = await Portal.SignInAsync(sender.Subject);
            return (await browser.PutAsJsonAsync($"/api/orgs/{Acme.Id}/projects/{project.Id}/releases/maintainers/{bo.Id}", new { Enabled = true }, Stop)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.Forbidden, await MaintainAsync(bo));
        Assert.Equal(HttpStatusCode.OK, await MaintainAsync(ann));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_key_that_is_revoked_while_it_waits_changes_nothing(bool newOrganization)
    {
        var bo = await MemberAsync("bo", BuiltInRole.Reader);
        using var http = await KeyAsync("admin", Permission.All);
        // Once, so that it doesn't have to write down when it was used.
        (await new PackboatClient(http).MeAsync(Stop)).OrThrow();
        await using var scope = Portal.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        await using var tx = await db.Database.BeginTransactionAsync(Stop);
        await Rights.LockAsync(db, Acme.Id, Stop);
        Task change = newOrganization ? new PackboatClient(http).Installation.CreateOrganizationAsync(new("fabrikam"), Stop) : new PackboatClient(http).Members.SetRolesAsync(bo.Id, ["owner"], Stop);
        await Task.Delay(300, Stop);
        Assert.False(change.IsCompleted);
        await Keys.RevokeAsync(db, Acme.Id, "admin", DateTime.UtcNow, Stop);
        await tx.CommitAsync(Stop);
        Assert.Equal("key-revoked", (await Assert.ThrowsAsync<PackboatException>(() => change)).Error.Code);
        Assert.Equal([BuiltInRole.Reader], await InDatabaseAsync(db => db.Memberships.Where(row => row.Id == bo.Id).Select(row => row.Roles).SingleAsync(Stop)));
        Assert.False(await InDatabaseAsync(db => db.Organizations.AnyAsync(row => row.Slug == "fabrikam", Stop)));
    }

    [Fact]
    public async Task Somebody_in_a_group_can_accept_an_invitation_too()
    {
        var says = new Dictionary<string, object> { ["email"] = "bo@example.com", ["email_verified"] = true, ["groups"] = new[] { "/dev" } };
        await using var portal = new PortalHost { Provider = new(says) };
        await portal.SaveAsync(Acme);
        using var http = portal.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", await SecretAsync(portal));
        var client = new PackboatClient(http);
        (await client.Groups.SetRolesAsync("/dev", ["reader"], Stop)).OrThrow();
        // They came in with another address, and the one of the invitation counts from now on.
        says["email"] = "bo@old.example";
        await portal.Provider!.SignInAsync(portal);
        says["email"] = "bo@example.com";
        var first = (await client.Invitations.CreateAsync(new("bo@example.com", ["publisher"]), Stop)).OrThrow();
        async Task<HttpStatusCode> AcceptAsync(CreatedInvitation invitation)
        {
            using var browser = await portal.Provider!.SignInAsync(portal);
            browser.DefaultRequestHeaders.Add("X-CSRF", (await browser.GetFromJsonAsync<JsonElement>("/api/session", Stop)).GetProperty("csrfToken").GetString());
            return (await browser.PostAsJsonAsync("/api/invitations/redeem", new { Token = invitation.Link.Split('=')[1] }, Stop)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await AcceptAsync(first));
        var bo = Assert.Single((await client.Members.ListAsync(Stop)).OrThrow());
        Assert.Equal("bo@example.com", bo.Email);
        Assert.Equal(["publisher"], bo.Roles);
        Assert.Equal(["/dev"], bo.Groups);

        // A link for a member is only for another provider. It ends when they may do less, and not when they may do more.
        Assert.Equal("already-member", Problem(await client.Invitations.CreateAsync(new("bo@example.com", ["owner"]), Stop)));
        var second = (await client.Invitations.CreateAsync(new("bo@example.com", ["owner"], EvenIfMember: true), Stop)).OrThrow();
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(second));
        (await client.Members.SetRolesAsync(bo.Id, ["developer"], Stop)).OrThrow();
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(second));
        (await client.Members.SetRolesAsync(bo.Id, ["reader"], Stop)).OrThrow();
        Assert.Equal(HttpStatusCode.Gone, await AcceptAsync(second));

        // Another provider, or another registration, calls the same person something else. Whoever is only in through a group keeps the link until then too.
        (await client.Members.SetRolesAsync(bo.Id, [], Stop)).OrThrow();
        var third = (await client.Invitations.CreateAsync(new("bo@example.com", ["reader"], EvenIfMember: true), Stop)).OrThrow();
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(third));
        (await client.Groups.SetRolesAsync("/dev", [], Stop)).OrThrow();
        Assert.Empty((await client.Members.ListAsync(Stop)).OrThrow());
        Assert.Equal(HttpStatusCode.Conflict, await AcceptAsync(third));
        portal.Services.GetRequiredService<IConfiguration>()["Identity:ClientId"] = "another-registration";
        says["sub"] = "bo elsewhere";
        Assert.Equal(HttpStatusCode.OK, await AcceptAsync(third));
        var stranger = Assert.Single((await client.Members.ListAsync(Stop)).OrThrow());
        Assert.Equal(["reader"], stranger.Roles);

        // Whoever missed that gets a normal link, once the membership of before is gone.
        (await client.Members.RemoveAsync(stranger.Id, Stop)).OrThrow();
        Assert.Equal(HttpStatusCode.OK, await AcceptAsync((await client.Invitations.CreateAsync(new("bo@example.com", ["reader"]), Stop)).OrThrow()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_owner_through_a_group_doesnt_come_back_with_a_link_from_the_server(bool removedHere)
    {
        var says = new Dictionary<string, object> { ["email"] = "bo@old.example", ["email_verified"] = true, ["groups"] = new[] { "/admins" } };
        await using var portal = new PortalHost { Provider = new(says) };
        await portal.SaveAsync(Acme);
        var link = (await Identity.WithoutWebsiteTests.CommandAsync(portal, "invite-owner", "\"bo@example.com\"")).Trim();
        using var http = portal.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", await SecretAsync(portal));
        var client = new PackboatClient(http);
        (await client.Groups.SetRolesAsync("/admins", ["owner"], Stop)).OrThrow();
        await portal.Provider!.SignInAsync(portal);
        var bo = Assert.Single((await client.Members.ListAsync(Stop)).OrThrow());
        Assert.Contains(Permission.AccessManage, bo.Permissions);

        (says["email"], says["groups"]) = ("bo@example.com", new[] { "/none" });
        if (removedHere) (await client.Members.RemoveAsync(bo.Id, Stop)).OrThrow();
        var browser = await portal.Provider.SignInAsync(portal);
        Assert.Empty((await client.Members.ListAsync(Stop)).OrThrow());
        browser.DefaultRequestHeaders.Add("X-CSRF", (await browser.GetFromJsonAsync<JsonElement>("/api/session", Stop)).GetProperty("csrfToken").GetString());
        Assert.Equal(HttpStatusCode.Gone, (await browser.PostAsJsonAsync("/api/invitations/redeem", new { Token = link }, Stop)).StatusCode);
    }

    [Fact]
    public async Task An_organization_with_members_always_keeps_an_owner()
    {
        var (ann, bo) = (await MemberAsync("ann", BuiltInRole.Owner), await MemberAsync("bo", BuiltInRole.Owner));
        using var http = await KeyAsync("admin", Permission.All);
        var client = new PackboatClient(http);
        (await client.Members.SetRolesAsync(ann.Id, ["developer"], Stop)).OrThrow();
        Assert.Equal("last-owner", Problem(await client.Members.SetRolesAsync(bo.Id, ["developer"], Stop)));
        Assert.Equal("last-owner", Problem(await client.Members.RemoveAsync(bo.Id, Stop)));
        (await client.Members.SetRolesAsync(bo.Id, ["administrator"], Stop)).OrThrow();
        // What Ann approved for the infrastructure doesn't count any more, also when Ann becomes an owner again.
        var generations = await InDatabaseAsync(db => db.Memberships.Where(row => row.OrganizationId == Acme.Id).OrderBy(row => row.DisplayName).Select(row => row.OwnerGeneration).ToArrayAsync(Stop));
        Assert.Equal([1, 0], generations);
    }

    [Fact]
    public async Task Somebody_gets_in_with_the_link_of_an_invitation()
    {
        await using var portal = new PortalHost { Provider = new(new() { ["email"] = "bo@example.com", ["email_verified"] = true }) };
        await portal.SaveAsync(Acme);
        using var http = portal.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", await SecretAsync(portal));
        var client = new PackboatClient(http);
        (await client.Roles.SaveAsync(new("deployer", [Permission.ApplicationsRead, Permission.ApplicationsDeploy]), Stop)).OrThrow();

        var first = (await client.Invitations.CreateAsync(new("bo@example.com", ["reader"]), Stop)).OrThrow();
        var second = (await client.Invitations.CreateAsync(new("Bo@example.com", ["deployer", "publisher"]), Stop)).OrThrow();
        Assert.Null(second.Invitation.SentAt);
        Assert.DoesNotContain(second.Link, second.ToString());
        Assert.Equal(second.Invitation.Id, Assert.Single((await client.Invitations.ListAsync(Stop)).OrThrow()).Id);
        Assert.Equal("in-use", Problem(await client.Roles.RemoveAsync("deployer", Stop)));
        // A role that changes before somebody accepts counts as it is then.
        (await client.Roles.SaveAsync(new("deployer", [Permission.ApplicationsDeploy]), Stop)).OrThrow();

        var browser = await portal.Provider!.SignInAsync(portal);
        browser.DefaultRequestHeaders.Add("X-CSRF", (await browser.GetFromJsonAsync<JsonElement>("/api/session", Stop)).GetProperty("csrfToken").GetString());
        async Task<HttpStatusCode> AcceptAsync(CreatedInvitation invitation)
        {
            Assert.StartsWith("http://localhost/#invite=", invitation.Link);
            return (await browser.PostAsJsonAsync("/api/invitations/redeem", new { Token = invitation.Link.Split('=')[1] }, Stop)).StatusCode;
        }
        Assert.Equal(HttpStatusCode.Gone, await AcceptAsync(first));
        Assert.Equal(HttpStatusCode.OK, await AcceptAsync(second));

        var member = Assert.Single((await client.Members.ListAsync(Stop)).OrThrow());
        Assert.Equal("Bo@example.com", member.Email);
        Assert.Equal([Permission.ApplicationsRead, Permission.ApplicationsDeploy, Permission.ProjectsRead, Permission.ImagesPublish, Permission.InfrastructureRead], member.Permissions);
        Assert.Empty((await client.Invitations.ListAsync(Stop)).OrThrow());
        Assert.Equal("already-member", Problem(await client.Invitations.CreateAsync(new("bo@EXAMPLE.com", ["reader"]), Stop)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_group_at_the_provider_gives_roles(bool inUserInfo)
    {
        // Nobody checked this address, so it could be somebody else's.
        var (says, more) = (new Dictionary<string, object> { ["email"] = "bo@example.com", ["preferred_username"] = "bo" }, new Dictionary<string, object>());
        void InGroups(params string[] groups) => (inUserInfo ? more : says)["groups"] = groups;
        await using var portal = new PortalHost { Provider = new(says, more), More = new() { ["Identity:ReadUserInfo"] = inUserInfo.ToString() } };
        await portal.SaveAsync(Acme, Contoso);
        using var http = portal.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", await SecretAsync(portal));
        var client = new PackboatClient(http);
        async Task<Member?> MemberAsync() => (await client.Members.ListAsync(Stop)).OrThrow().SingleOrDefault();

        InGroups("/dev", "/other");
        await portal.Provider!.SignInAsync(portal);
        Assert.Null(await MemberAsync());

        (await client.Groups.SetRolesAsync("/dev", ["reader"], Stop)).OrThrow();
        using var browser = await portal.Provider.SignInAsync(portal);
        var bo = (await MemberAsync())!;
        Assert.Equal((BuiltInRole.All["reader"].Length, "bo", null), (bo.Permissions.Length, bo.Name, bo.Email));
        Assert.Equal(["/dev"], bo.Groups);
        Assert.Single((await browser.GetFromJsonAsync<JsonElement>("/api/organizations", Stop)).EnumerateArray());

        // What a group gives counts at once for whoever is in already.
        (await client.Groups.SetRolesAsync("/dev", ["publisher"], Stop)).OrThrow();
        Assert.Contains(Permission.ImagesPublish, (await MemberAsync())!.Permissions);
        (await client.Members.SetRolesAsync(bo.Id, ["builder"], Stop)).OrThrow();
        Assert.Contains(Permission.ImagesPublish, (await MemberAsync())!.Permissions);

        InGroups();
        await portal.Provider.SignInAsync(portal);
        bo = (await MemberAsync())!;
        Assert.Empty(bo.Groups);
        Assert.DoesNotContain(Permission.ImagesPublish, bo.Permissions);
        Assert.Equal("no-roles", Problem(await client.Members.SetRolesAsync(bo.Id, [], Stop)));

        InGroups("/dev");
        await portal.Provider.SignInAsync(portal);
        Assert.Empty((await client.Members.SetRolesAsync(bo.Id, [], Stop)).OrThrow().Roles);
        InGroups("/other");
        await portal.Provider.SignInAsync(portal);
        Assert.Null(await MemberAsync());

        InGroups("/dev");
        await portal.Provider.SignInAsync(portal);
        Assert.Empty((await client.Groups.SetRolesAsync("/dev", [], Stop)).OrThrow().Roles);
        Assert.Null(await MemberAsync());
        Assert.Empty((await client.Groups.ListAsync(Stop)).OrThrow());
    }

    [Fact]
    public async Task A_group_follows_the_same_rules_as_a_person()
    {
        await EnvironmentAsync("demo");
        using var all = await KeyAsync("all", Permission.All);
        using var few = await KeyAsync("few", [Permission.AccessManage, .. BuiltInRole.All[BuiltInRole.Reader]]);
        var (client, limited) = (new PackboatClient(all), new PackboatClient(few));
        (await client.Roles.SaveAsync(new("demo-only", [Permission.ApplicationsDeploy], null, ["demo"]), Stop)).OrThrow();
        (await client.Roles.SaveAsync(new("hr", [Permission.AccessManage]), Stop)).OrThrow();
        (await client.Groups.SetRolesAsync("admins", ["owner", "hr"], Stop)).OrThrow();

        Assert.Equal("missing-permission", Problem(await limited.Groups.SetRolesAsync("staff", ["owner"], Stop)));
        Assert.Equal("missing-permission", Problem(await limited.Groups.SetRolesAsync("admins", ["reader"], Stop)));
        Assert.Equal("missing-permission", Problem(await limited.Groups.SetRolesAsync("admins", [], Stop)));
        Assert.Equal("limited-role", Problem(await client.Groups.SetRolesAsync("staff", ["demo-only"], Stop)));
        Assert.Equal("unknown-role", Problem(await client.Groups.SetRolesAsync("staff", ["boss"], Stop)));
        Assert.Equal("invalid-group", Problem(await client.Groups.SetRolesAsync(" ", ["reader"], Stop)));
        Assert.Equal("invalid-group", Problem(await client.Groups.SetRolesAsync("/dev ", ["reader"], Stop)));
        Assert.Equal("no-roles", Problem(await client.Groups.SetRolesAsync("staff", null!, Stop)));
        Assert.Equal("in-use", Problem(await client.Roles.RemoveAsync("hr", Stop)));
        Assert.Equal(["admins"], (await client.Groups.ListAsync(Stop)).OrThrow().Select(group => group.Name));
    }

    [Fact]
    public async Task Wrong_input_and_other_organizations_are_refused()
    {
        var reader = await MemberAsync("reader", BuiltInRole.Reader);
        await EnvironmentAsync("demo");
        using var http = await KeyAsync("admin", Permission.All);
        using var others = await KeyAsync("admin", Permission.All, organization: Contoso);
        var (client, contoso) = (new PackboatClient(http), new PackboatClient(others));
        (await client.Roles.SaveAsync(new("demo-only", [Permission.ApplicationsDeploy], null, ["demo"]), Stop)).OrThrow();
        (await client.Roles.SaveAsync(new("hr", [Permission.AccessManage]), Stop)).OrThrow();
        var invitation = (await client.Invitations.CreateAsync(new("bo@example.com", ["hr"]), Stop)).OrThrow().Invitation;

        Assert.Equal("no-roles", Problem(await client.Members.SetRolesAsync(reader.Id, [], Stop)));
        Assert.Equal("unknown-role", Problem(await client.Members.SetRolesAsync(reader.Id, ["boss"], Stop)));
        Assert.Equal("limited-role", Problem(await client.Members.SetRolesAsync(reader.Id, ["demo-only"], Stop)));
        Assert.Equal("invalid-email", Problem(await client.Invitations.CreateAsync(new("bo", ["reader"]), Stop)));
        Assert.Equal("invalid-name", Problem(await client.Roles.SaveAsync(new("HR", [Permission.AccessManage]), Stop)));
        Assert.Equal("built-in-role", Problem(await client.Roles.SaveAsync(new("owner", [Permission.AccessManage]), Stop)));
        Assert.Equal("built-in-role", Problem(await client.Roles.RemoveAsync("owner", Stop)));
        Assert.Equal("no-permissions", Problem(await client.Roles.SaveAsync(new("hr", []), Stop)));
        Assert.Equal("invalid-limit", Problem(await client.Roles.SaveAsync(new("hr", [Permission.AccessManage], null, ["demo"]), Stop)));
        // Bo would get a role that doesn't work for people.
        Assert.Equal("in-use", Problem(await client.Roles.SaveAsync(new("hr", [Permission.ApplicationsDeploy], null, ["demo"]), Stop)));

        Assert.Equal("unknown-role", Problem(await contoso.Roles.RemoveAsync("hr", Stop)));
        Assert.Equal("unknown-member", Problem(await contoso.Members.SetRolesAsync(reader.Id, ["owner"], Stop)));
        Assert.Equal("unknown-member", Problem(await contoso.Members.RemoveAsync(reader.Id, Stop)));
        Assert.Equal("unknown-invitation", Problem(await contoso.Invitations.RevokeAsync(invitation.Id, Stop)));
        Assert.Empty((await contoso.Members.ListAsync(Stop)).OrThrow());
        (await client.Invitations.RevokeAsync(invitation.Id, Stop)).OrThrow();
        Assert.Empty((await client.Invitations.ListAsync(Stop)).OrThrow());
    }

    [Fact]
    public async Task A_key_gets_what_a_role_allows_at_that_moment()
    {
        await EnvironmentAsync("demo");
        using var http = await KeyAsync("admin", Permission.All);
        var client = new PackboatClient(http);
        (await client.Roles.SaveAsync(new("demo-only", [Permission.ApplicationsDeploy, Permission.ApplicationsRead], null, ["demo"]), Stop)).OrThrow();
        var key = (await client.Keys.CreateAsync(new("deploy", Role: "demo-only"), Stop)).OrThrow().Key;
        Assert.Equal([Permission.ApplicationsRead, Permission.ApplicationsDeploy], key.Permissions);
        Assert.Equal(["demo"], key.Environments!);
        Assert.Equal(["demo"], (await client.Keys.CreateAsync(new("pipeline", Environments: ["demo"], Role: "pipeline"), Stop)).OrThrow().Key.Environments!);

        (await client.Roles.SaveAsync(new("demo-only", [Permission.ApplicationsRead]), Stop)).OrThrow();
        Assert.Equal(2, (await client.Keys.ListAsync(Stop)).OrThrow().Single(row => row.Name == "deploy").Permissions.Length);

        (await client.Roles.SaveAsync(new("demo-only", [Permission.ApplicationsRead], null, ["demo"]), Stop)).OrThrow();
        Assert.Equal("invalid-limit", Problem(await client.Keys.CreateAsync(new("wide", Environments: ["demo"], Role: "demo-only"), Stop)));
        Assert.Equal("role-and-permissions", Problem(await client.Keys.CreateAsync(new("both", [Permission.ApplicationsRead], Role: "pipeline"), Stop)));
        Assert.Equal("unknown-role", Problem(await client.Keys.CreateAsync(new("boss", Role: "boss"), Stop)));
    }

    [Fact]
    public async Task A_Packboat_without_a_website_doesnt_invite_people()
    {
        await using var portal = new PortalHost { Website = false };
        await portal.SaveAsync(Acme);
        using var http = portal.CreateClient();
        http.DefaultRequestHeaders.Authorization = new("Bearer", await SecretAsync(portal));
        Assert.Equal("no-website", Problem(await new PackboatClient(http).Invitations.CreateAsync(new("bo@example.com", ["reader"]), Stop)));
    }

    private async Task<Membership> MemberAsync(string name, string role, string? email = null)
    {
        var member = new Membership { OrganizationId = Acme.Id, Issuer = PortalHost.Issuer, Subject = $"{name} {Guid.NewGuid()}", DisplayName = name, Email = email }.Give([role]);
        await Portal.SaveAsync(member);
        return member;
    }

    private async Task<string> SecretAsync(PortalHost portal)
    {
        await using var scope = portal.Services.CreateAsyncScope();
        var (created, _) = await Keys.CreateAsync(scope.ServiceProvider.GetRequiredService<PortalDb>(), Acme.Id, new("admin", Permission.All), Permission.All, "the server", DateTime.UtcNow, Stop);
        return created!.Secret;
    }

    private static string Problem<T>(Result<T> result) => result.Match(_ => "it worked", error => error.Code);
}
