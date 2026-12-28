using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;

namespace Packboat.Tests.Api;

/// <summary>The pages of the portal use the same API as programs, for whoever is signed in.</summary>
public sealed class PersonTests(PortalHost portal) : ApiTests(portal)
{
    [Fact]
    public async Task Somebody_who_is_signed_in_can_do_in_their_organization_what_their_roles_allow()
    {
        var bo = await MemberAsync("bo", BuiltInRole.Reader);
        using var browser = await PersonAsync(bo.Subject);
        var client = new PackboatClient(browser);

        Assert.Empty((await client.Applications.ListAsync(Stop)).OrThrow());
        Assert.Equal("missing-permission", Problem(await client.Members.ListAsync(Stop)));
        Assert.Equal("no-key", Problem(await client.MeAsync(Stop)));

        var ann = await MemberAsync("ann", BuiltInRole.Owner);
        using var owner = await PersonAsync(ann.Subject);
        var made = (await new PackboatClient(owner).Keys.CreateAsync(new("robot", [Permission.ApplicationsRead]), Stop)).OrThrow();
        Assert.Equal("ann", made.Key.CreatedBy);
    }

    [Fact]
    public async Task Another_website_or_another_organization_gets_nothing()
    {
        var ann = await MemberAsync("ann", BuiltInRole.Owner);
        using var browser = await PersonAsync(ann.Subject);
        var token = browser.DefaultRequestHeaders.GetValues("X-CSRF").Single();

        browser.DefaultRequestHeaders.Remove("X-CSRF");
        Assert.Equal("key-required", await CodeAsync());
        browser.DefaultRequestHeaders.Add("X-CSRF", "wrong");
        Assert.Equal("session-changed", await CodeAsync(HttpMethod.Post));
        browser.DefaultRequestHeaders.Remove("X-CSRF");
        browser.DefaultRequestHeaders.Add("X-CSRF", token);
        browser.DefaultRequestHeaders.Remove(Caller.OrganizationHeader);
        Assert.Equal(HttpStatusCode.Forbidden, (await browser.GetAsync("/api/v1/members", Stop)).StatusCode);
        browser.DefaultRequestHeaders.Add(Caller.OrganizationHeader, Contoso.Slug);
        Assert.Equal("unknown-organization", await CodeAsync());

        // Somebody who isn't signed in can't get in with these headers either.
        using var nobody = Portal.CreateClient(new() { AllowAutoRedirect = false });
        nobody.DefaultRequestHeaders.Add("X-CSRF", token);
        nobody.DefaultRequestHeaders.Add(Caller.OrganizationHeader, Acme.Slug);
        await RefusedAsync(await nobody.GetAsync("/api/v1/members", Stop), HttpStatusCode.Unauthorized, "signed-out");

        async Task<string?> CodeAsync(HttpMethod? method = null)
        {
            var answer = await browser.SendAsync(new(method ?? HttpMethod.Get, "/api/v1/invitations") { Content = method is null ? null : JsonContent.Create(new CreateInvitation("eve@example.com", ["reader"])) }, Stop);
            Assert.Equal(HttpStatusCode.Unauthorized, answer.StatusCode);
            return (await answer.Content.ReadFromJsonAsync<JsonElement>(Stop)).GetProperty("code").GetString();
        }
    }

    [Fact]
    public async Task Nobody_overwrites_a_change_that_they_didnt_see()
    {
        var ann = await MemberAsync("ann", BuiltInRole.Owner);
        var bo = await MemberAsync("bo", BuiltInRole.Reader);
        using var browser = await PersonAsync(ann.Subject);
        var members = new PackboatClient(browser).Members;

        var changed = (await members.SetRolesAsync(bo.Id, [BuiltInRole.Developer], bo.Revision, Stop)).OrThrow();
        Assert.Equal(bo.Revision + 1, changed.Revision);
        Assert.Equal("changed", Problem(await members.SetRolesAsync(bo.Id, [BuiltInRole.Owner], bo.Revision, Stop)));
        Assert.Equal("changed", Problem(await members.RemoveAsync(bo.Id, bo.Revision, Stop)));
        (await members.RemoveAsync(bo.Id, changed.Revision, Stop)).OrThrow();
    }

    /// <param name="sender">A person on a page about an organization, a person on a page about the installation, or a program.</param>
    [Theory]
    [InlineData("member", "organization")]
    [InlineData("member", "key")]
    [InlineData("maintainer", "organization")]
    [InlineData("maintainer", "key")]
    [InlineData("new organization", "organization")]
    [InlineData("new organization", "installation")]
    [InlineData("new organization", "key")]
    [InlineData("first owner", "organization")]
    [InlineData("first owner", "installation")]
    [InlineData("first owner", "key")]
    public async Task Whoever_loses_their_rights_while_they_wait_changes_nothing(string what, string sender)
    {
        var (bo, ann) = (await MemberAsync("bo", BuiltInRole.Reader), await MemberAsync("ann", BuiltInRole.Administrator));
        var project = new ImageProject { OrganizationId = Acme.Id, Id = Guid.NewGuid(), Name = "Webshop", BaseImage = "host", ShellSettings = "{}" };
        var first = OnboardingEndpoints.Issue(Contoso.Id, "first@example.com", [BuiltInRole.Owner], (PortalHost.Issuer, "ann"), DateTime.UtcNow, isFirstOwner: true).Invite;
        await Portal.SaveAsync(project, first);
        using var http = sender switch
        {
            "key" => await KeyAsync("admin", Permission.All),
            "installation" => await Portal.SignInAsync(ann.Subject),
            _ => await PersonAsync(ann.Subject)
        };
        var client = new PackboatClient(http);
        // Once, so that a key doesn't have to write down when it was used.
        await client.Installation.ListOrganizationsAsync(Stop).OrThrow();
        var name = $"new-{Guid.NewGuid():N}";

        await using var scope = Portal.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PortalDb>();
        await using var tx = await db.Database.BeginTransactionAsync(Stop);
        await Rights.LockAsync(db, Acme.Id, Stop);
        await Rights.LockAsync(db, Contoso.Id, Stop);
        var change = what switch
        {
            "member" => CodeAsync(client.Members.SetRolesAsync(bo.Id, ["owner"], ct: Stop)),
            "maintainer" => CodeAsync(client.Projects.AddMaintainerAsync("webshop", bo.Id, Stop)),
            "new organization" => CodeAsync(client.Installation.CreateOrganizationAsync(new(name), Stop)),
            _ => CodeAsync(client.Installation.InviteFirstOwnerAsync(Contoso.Slug, "eve@example.com", Stop))
        };
        await Task.Delay(300, Stop);
        Assert.False(change.IsCompleted);
        if (sender == "key") await Keys.RevokeAsync(db, Acme.Id, "admin", DateTime.UtcNow, Stop);
        else (await db.Memberships.SingleAsync(row => row.Id == ann.Id, Stop)).Give([BuiltInRole.Reader]);
        await db.SaveChangesAsync(Stop);
        await tx.CommitAsync(Stop);

        Assert.Equal(sender == "key" ? "key-revoked" : "missing-permission", await change);
        Assert.Equal([BuiltInRole.Reader], await InDatabaseAsync(db => db.Memberships.Where(row => row.Id == bo.Id).Select(row => row.Roles).SingleAsync(Stop)));
        Assert.False(await InDatabaseAsync(db => db.ProjectMaintainers.AnyAsync(row => row.ProjectId == project.Id, Stop)));
        Assert.False(await InDatabaseAsync(db => db.Organizations.AnyAsync(row => row.Slug == name, Stop)));
        Assert.Equal(first.Id, await InDatabaseAsync(db => db.Invitations.Where(row => row.OrganizationId == Contoso.Id && row.RevokedUtc == null).Select(row => row.Id).SingleAsync(Stop)));

        static async Task<string> CodeAsync<T>(Task<Result<T>> answer)
        {
            try { return Problem(await answer); }
            // The client doesn't return an error with a key, because nothing works any more.
            catch (PackboatException stopped) { return stopped.Error.Code; }
        }
    }

    [Fact]
    public async Task Whoever_manages_the_installation_makes_an_organization_with_an_owner()
    {
        var root = await MemberAsync("root", BuiltInRole.Administrator);
        using var browser = await Portal.SignInAsync(root.Subject);
        var installation = new PackboatClient(browser).Installation;
        var name = $"new-{Guid.NewGuid():N}";

        Assert.Equal("invalid-email", Problem(await installation.CreateOrganizationAsync(new(name, Owner: "nobody"), Stop)));
        var made = (await installation.CreateOrganizationAsync(new(name, "New", "ann@example.com", SampleProject: true), Stop)).OrThrow();
        Assert.Null(made.Key);
        Assert.Equal(("ann@example.com", "owner"), (made.Invitation!.Invitation.Email, made.Invitation.Invitation.Roles.Single()));
        var id = await InDatabaseAsync(db => db.Organizations.Where(row => row.Slug == name).Select(row => row.Id).SingleAsync(Stop));
        Assert.Equal("hello-host", await InDatabaseAsync(db => db.Projects.Where(row => row.OrganizationId == id).Select(row => row.Name).SingleAsync(Stop)));

        var other = (await installation.InviteFirstOwnerAsync(name, "bo@example.com", Stop)).OrThrow();
        var open = await InDatabaseAsync(db => db.Invitations.Where(row => row.OrganizationId == id && row.RevokedUtc == null).SingleAsync(Stop));
        Assert.Equal((other.Invitation.Id, "bo@example.com", true, root.Subject), (open.Id, open.Email, open.IsFirstOwner, open.InvitedBySubject));
        Assert.Equal("unknown-organization", Problem(await installation.InviteFirstOwnerAsync("nothing-here", "bo@example.com", Stop)));
        Assert.Equal("no-first-owner", Problem(await installation.InviteFirstOwnerAsync(Acme.Slug, "bo@example.com", Stop)));

        var ann = await MemberAsync("ann", BuiltInRole.Owner);
        using var owner = await Portal.SignInAsync(ann.Subject);
        Assert.Equal("missing-permission", Problem(await new PackboatClient(owner).Installation.ListOrganizationsAsync(Stop)));
    }
}
