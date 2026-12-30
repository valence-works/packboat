using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;

namespace Packboat.Tests.Api;

public sealed class ProjectSetupTests : ApiTests
{
    private const string Registries = "/api/v1/registries", Feeds = "/api/v1/feeds", Projects = "/api/v1/projects";
    private static readonly SaveRegistry Company = new("company", "acmeimages.azurecr.io", "pusher", "secret", "Company");

    public ProjectSetupTests(PortalHost portal) : base(portal)
    {
        var configuration = portal.Services.GetRequiredService<IConfiguration>();
        configuration["Workspace:CredentialKey"] = Convert.ToBase64String(new byte[32]);
        configuration["Workspace:AzureRegistries"] = "true";
        (portal.Packages.Broken, portal.Packages.Password) = (false, "secret");
    }

    private Task<HttpClient> ManagerAsync() => KeyAsync("manager", [Permission.InfrastructureRead, Permission.InfrastructureManage, Permission.ProjectsRead, Permission.ProjectsManage, Permission.ProjectsMaintain]);

    [Fact]
    public async Task A_script_sets_up_everything_for_a_build_and_can_run_again()
    {
        var packboat = new PackboatClient(await ManagerAsync());
        for (var run = 0; run < 2; run++)
        {
            Assert.Equal(new Packboat.Client.Registry("company", "Company", "acmeimages.azurecr.io", null), await packboat.Registries.SaveAsync(Company, Stop).OrThrow());
            Assert.Equal(new Feed("packages", "packages", SimulatedFeed.Address, true), await packboat.Feeds.SaveAsync(new("packages", SimulatedFeed.Address, "reader", "secret"), Stop).OrThrow());
            var project = await packboat.Projects.SaveAsync(new("webshop-api", "company", "Webshop API", Feed: "packages", Settings: JsonSerializer.SerializeToElement(new { CShells = new { } })), Stop).OrThrow();
            Assert.Equal(("webshop-api", "Webshop API", "company", "webshop-api", "packages", Seed.BaseImage), (project.Name, project.Title, project.Registry, project.Repository, project.Feed, project.BaseImage));
            Assert.Equal("""{"CShells":{}}""", project.Settings.GetRawText());
            await packboat.Projects.BuildAutomaticallyAsync("webshop-api", new("Webshop.Api", "[1.0,2.0)"), Stop).OrThrow();
        }
        Assert.Equal(new AutomaticBuilds("webshop.api", "[1.0,2.0)", false, 1), (await packboat.Projects.GetSettingsAsync("webshop-api", Stop).OrThrow()).AutomaticBuilds);
        // Another revision would end the builds that are going on.
        Assert.Equal(0, await InDatabaseAsync(db => db.Projects.Where(row => row.OrganizationId == Acme.Id).Select(row => row.Revision).SingleAsync(Stop)));
        Assert.Equal(["packages"], (await packboat.Feeds.ListAsync(Stop).OrThrow()).Select(row => row.Name));

        await packboat.Projects.StopBuildingAutomaticallyAsync("webshop-api", ct: Stop).OrThrow();
        var changed = await packboat.Projects.SaveAsync(new("webshop-api", BaseImage: "mcr.microsoft.com/dotnet/aspnet:10.0", Feed: ""), Stop).OrThrow();
        Assert.Equal(("Webshop API", "company", null, "mcr.microsoft.com/dotnet/aspnet:10.0", null), (changed.Title, changed.Registry, changed.Feed, changed.BaseImage, changed.AutomaticBuilds));
        Assert.Equal(1, await InDatabaseAsync(db => db.Projects.Where(row => row.OrganizationId == Acme.Id).Select(row => row.Revision).SingleAsync(Stop)));
    }

    [Fact]
    public async Task Nobody_overwrites_the_automatic_builds_that_somebody_else_just_set_up()
    {
        var packboat = new PackboatClient(await ManagerAsync());
        await packboat.Registries.SaveAsync(Company, Stop).OrThrow();
        await packboat.Feeds.SaveAsync(new("packages", SimulatedFeed.Address, "reader", "secret"), Stop).OrThrow();
        await packboat.Projects.SaveAsync(new("webshop-api", "company", Feed: "packages"), Stop).OrThrow();
        var first = new SaveAutomaticBuilds("Webshop.Api", "[1.0,2.0)", BasedOn: 0);
        await packboat.Projects.BuildAutomaticallyAsync("webshop-api", first, Stop).OrThrow();
        Assert.Equal("changed", Problem(await packboat.Projects.BuildAutomaticallyAsync("webshop-api", first with { Versions = "[1.0,3.0)" }, Stop)));

        var seen = (await packboat.Projects.GetSettingsAsync("webshop-api", Stop).OrThrow()).AutomaticBuilds!.Revision;
        await packboat.Projects.BuildAutomaticallyAsync("webshop-api", first with { Versions = "[2.0,3.0)", BasedOn = seen }, Stop).OrThrow();
        Assert.Equal("changed", Problem(await packboat.Projects.StopBuildingAutomaticallyAsync("webshop-api", seen, Stop)));
        Assert.Equal("[2.0,3.0)", (await packboat.Projects.GetSettingsAsync("webshop-api", Stop).OrThrow()).AutomaticBuilds!.Versions);
        await packboat.Projects.StopBuildingAutomaticallyAsync("webshop-api", seen + 1, Stop).OrThrow();
        Assert.Null((await packboat.Projects.GetSettingsAsync("webshop-api", Stop).OrThrow()).AutomaticBuilds);
        Assert.Equal("changed", Problem(await packboat.Projects.BuildAutomaticallyAsync("webshop-api", first with { BasedOn = seen }, Stop)));
        await packboat.Projects.BuildAutomaticallyAsync("webshop-api", first, Stop).OrThrow();
    }

    [Fact]
    public async Task A_new_password_replaces_the_old_one_only_when_it_works()
    {
        using var http = await ManagerAsync();
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsJsonAsync(Registries, Company, Stop)).StatusCode);
        Portal.Packages.Password = "renewed";
        await RefusedAsync(await http.PostAsJsonAsync(Registries, Company, Stop), HttpStatusCode.Conflict, "refused");
        Assert.Equal("secret", await PasswordAsync());
        var answer = await http.PostAsJsonAsync(Registries, Company with { Password = "renewed" }, Stop);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        Assert.DoesNotContain("renewed", await answer.Content.ReadAsStringAsync(Stop));
        Assert.Equal("renewed", await PasswordAsync());
        Portal.Packages.Broken = true;
        await RefusedAsync(await http.PostAsJsonAsync(Registries, Company, Stop), HttpStatusCode.ServiceUnavailable, "unreachable");

        async Task<string> PasswordAsync()
        {
            var row = await InDatabaseAsync(db => db.Resources.AsNoTracking().SingleAsync(row => row.OrganizationId == Acme.Id && row.Kind == ResourceKind.Registry, Stop));
            return Portal.Services.GetRequiredService<WorkspaceCredentials>().Read(row).Password;
        }
    }

    [Fact]
    public async Task What_a_request_leaves_out_stays_as_it_is()
    {
        using var http = await ManagerAsync();
        var packboat = new PackboatClient(http);
        await packboat.Feeds.SaveAsync(new("packages", SimulatedFeed.Address, "reader", "secret"), Stop).OrThrow();
        Assert.True((await packboat.Feeds.SaveAsync(new("packages", SimulatedFeed.Address), Stop).OrThrow()).HasLogin);
        Assert.False((await packboat.Feeds.SaveAsync(new("packages", SimulatedFeed.Address, "", ""), Stop).OrThrow()).HasLogin);

        // A new organization starts with this project, which has no registry yet.
        await InDatabaseAsync(async db =>
        {
            db.Projects.Add(Seed.CreateSampleProject(Acme.Id));
            return await db.SaveChangesAsync(Stop);
        });
        var sample = Assert.Single(await packboat.Projects.ListAsync(Stop).OrThrow());
        var renamed = await packboat.Projects.SaveAsync(new(sample.Name, Title: "Hello"), Stop).OrThrow();
        Assert.Equal(("Hello", null, null), (renamed.Title, renamed.Registry, renamed.Repository));
        await packboat.Registries.SaveAsync(Company, Stop).OrThrow();
        Assert.Equal(sample.Name, (await packboat.Projects.SaveAsync(new(sample.Name, "company", BaseImage: Seed.BaseImage), Stop).OrThrow()).Repository);
    }

    [Fact]
    public async Task Every_base_image_can_be_used_and_a_refused_project_leaves_none_behind()
    {
        using var http = await ManagerAsync();
        var packboat = new PackboatClient(http);
        await packboat.Registries.SaveAsync(Company, Stop).OrThrow();
        var path = "ghcr.io/" + string.Concat(Enumerable.Repeat("acme/", 20));
        foreach (var image in new[] { path + "base:RC1", path + "base:rc1", path.Replace("ghcr.io", "docker.io") + "base:rc1" })
            Assert.Equal(image, (await packboat.Projects.SaveAsync(new("api", "company", BaseImage: image), Stop).OrThrow()).BaseImage);
        await RefusedAsync(await http.PostAsJsonAsync(Projects, new SaveProject("api", Repository: "Not Valid", BaseImage: "ghcr.io/acme/other:1"), Stop), HttpStatusCode.BadRequest, "invalid-project");
        Assert.Equal(3, await InDatabaseAsync(db => db.Resources.CountAsync(row => row.OrganizationId == Acme.Id && row.Kind == ResourceKind.BaseImage, Stop)));
    }

    [Fact]
    public async Task What_comes_with_only_a_title_is_new_and_gets_a_short_name()
    {
        var packboat = new PackboatClient(await ManagerAsync());
        Assert.Equal("our-images", (await packboat.Registries.SaveAsync(Company with { Name = null, Title = "Our images" }, Stop).OrThrow()).Name);
        Assert.Equal("our-feed", (await packboat.Feeds.SaveAsync(new(null, SimulatedFeed.Address, Title: "Our feed"), Stop).OrThrow()).Name);
        Assert.Equal("title-taken", Problem(await packboat.Feeds.SaveAsync(new(null, SimulatedFeed.Address, Title: "our feed"), Stop)));
        foreach (var name in new[] { "my-api", "my-api-2" })
        {
            var project = await packboat.Projects.SaveAsync(new(null, "", "My API", BaseImage: ""), Stop).OrThrow();
            Assert.Equal((name, "My API", null, null, null), (project.Name, project.Title, project.Registry, project.Repository, project.BaseImage));
        }
        Assert.Equal("invalid-name", Problem(await packboat.Projects.SaveAsync(new(null, ""), Stop)));
    }

    [Fact]
    public async Task Nobody_overwrites_the_settings_that_somebody_else_saved()
    {
        var packboat = new PackboatClient(await ManagerAsync());
        var seen = await packboat.Projects.SaveAsync(new("api", "", "First"), Stop).OrThrow();
        Assert.Equal(seen.Revision + 1, (await packboat.Projects.SaveAsync(new("api", Title: "Second", BasedOn: seen.Revision), Stop).OrThrow()).Revision);
        Assert.Equal("changed", Problem(await packboat.Projects.SaveAsync(new("api", Title: "Third", BasedOn: seen.Revision), Stop)));
        Assert.Equal("Second", (await packboat.Projects.GetSettingsAsync("api", Stop).OrThrow()).Title);
        // What a project has, it can't lose.
        await packboat.Registries.SaveAsync(Company, Stop).OrThrow();
        await packboat.Projects.SaveAsync(new("api", "company"), Stop).OrThrow();
        Assert.Equal("invalid-project", Problem(await packboat.Projects.SaveAsync(new("api", ""), Stop)));
        Assert.Equal("invalid-project", Problem(await packboat.Projects.SaveAsync(new("api", BaseImage: ""), Stop)));
    }

    [Fact]
    public async Task Projects_choose_from_one_list_of_base_images()
    {
        var packboat = new PackboatClient(await ManagerAsync());
        var image = new SaveBaseImage("ghcr.io/acme/base:RC1", "Our base");
        for (var run = 0; run < 2; run++) Assert.Equal(new BaseImage("ghcr.io/acme/base:RC1", "Our base"), await packboat.BaseImages.SaveAsync(image, Stop).OrThrow());
        await packboat.BaseImages.SaveAsync(new("ghcr.io/acme/base:rc1"), Stop).OrThrow();
        Assert.Equal(["ghcr.io/acme/base:rc1", "Our base"], (await packboat.BaseImages.ListAsync(Stop).OrThrow()).Select(row => row.Title));
        Assert.Equal("image-taken", Problem(await packboat.BaseImages.SaveAsync(image with { Title = "Another" }, Stop)));
        Assert.Equal("title-taken", Problem(await packboat.BaseImages.SaveAsync(new("ghcr.io/acme/base:2", "our base"), Stop)));
        Assert.Equal("invalid-base-image", Problem(await packboat.BaseImages.SaveAsync(new("example.com/base:1"), Stop)));
        await packboat.Projects.SaveAsync(new("api", "", BaseImage: image.Image), Stop).OrThrow();
        Assert.Equal(2, (await packboat.BaseImages.ListAsync(Stop).OrThrow()).Length);
        // Without a title, a digest is short enough to read and two of them still differ.
        foreach (var (end, title) in new[] { ('0', "ghcr.io/acme/base@sha256:21a1a74aed51"), ('1', "ghcr.io/acme/base@sha256:21a1a74aed51 (2)") })
            Assert.Equal(title, (await packboat.BaseImages.SaveAsync(new("ghcr.io/acme/base@sha256:21a1a74aed51" + new string(end, 52)), Stop).OrThrow()).Title);
    }

    [Fact]
    public async Task A_mistake_gets_a_code()
    {
        using var http = await ManagerAsync();
        await http.PostAsJsonAsync(Registries, Company, Stop);
        await RefusedAsync(await http.PostAsJsonAsync(Registries, Company with { Address = "other.azurecr.io" }, Stop), HttpStatusCode.Conflict, "other-address");
        await RefusedAsync(await http.PostAsJsonAsync(Registries, Company with { Name = "second" }, Stop), HttpStatusCode.Conflict, "title-taken");
        await RefusedAsync(await http.PostAsJsonAsync(Registries, Company with { Name = "second", Title = null, Address = "ghcr.io" }, Stop), HttpStatusCode.BadRequest, "invalid-registry");
        await RefusedAsync(await http.PostAsJsonAsync(Feeds, new SaveFeed("Packages", SimulatedFeed.Address), Stop), HttpStatusCode.BadRequest, "invalid-name");
        await RefusedAsync(await http.PostAsJsonAsync(Feeds, new SaveFeed("packages", SimulatedFeed.Address, "reader"), Stop), HttpStatusCode.BadRequest, "invalid-login");
        await RefusedAsync(await http.PostAsJsonAsync(Projects, new SaveProject("api"), Stop), HttpStatusCode.BadRequest, "no-registry");
        await RefusedAsync(await http.PostAsJsonAsync(Projects, new SaveProject("api", "nowhere"), Stop), HttpStatusCode.NotFound, "unknown-registry");
        await RefusedAsync(await http.PostAsJsonAsync(Projects, new SaveProject("api", "company", Feed: "nowhere"), Stop), HttpStatusCode.NotFound, "unknown-feed");
        await RefusedAsync(await http.PostAsJsonAsync(Projects, new SaveProject("api", "company", BaseImage: "example.com/base:1"), Stop), HttpStatusCode.BadRequest, "invalid-base-image");
        await RefusedAsync(await http.PostAsJsonAsync(Projects, new SaveProject("api", "company", Repository: "Not Valid"), Stop), HttpStatusCode.BadRequest, "invalid-project");
        Assert.Equal(HttpStatusCode.Created, (await http.PostAsJsonAsync(Projects, new SaveProject("api", "company"), Stop)).StatusCode);
        await RefusedAsync(await http.PutAsJsonAsync(Projects + "/api/automatic-builds", new SaveAutomaticBuilds("Webshop.Api", "[1.0,2.0)"), Stop), HttpStatusCode.Conflict, "no-feed");
        await RefusedAsync(await http.PutAsJsonAsync(Projects + "/api/automatic-builds", new SaveAutomaticBuilds("Webshop.Api", "1.*"), Stop), HttpStatusCode.BadRequest, "invalid-package");
    }

    [Fact]
    public async Task A_key_for_one_project_sees_what_that_one_uses_and_makes_no_others()
    {
        using var http = await ManagerAsync();
        await http.PostAsJsonAsync(Registries, Company, Stop);
        await http.PostAsJsonAsync(Registries, Company with { Name = "other", Title = null, Address = "other.azurecr.io" }, Stop);
        await http.PostAsJsonAsync(Projects, new SaveProject("api", "company"), Stop);
        await http.PostAsJsonAsync(Projects, new SaveProject("blog", "other"), Stop);
        using var limited = await KeyAsync("limited", [Permission.InfrastructureRead, Permission.ProjectsRead, Permission.ProjectsManage], projects: ["api"]);
        Assert.Equal("company", Assert.Single((await limited.GetFromJsonAsync<Packboat.Client.Registry[]>(Registries, Stop))!).Name);
        Assert.Equal(HttpStatusCode.OK, (await limited.PostAsJsonAsync(Projects, new SaveProject("api", Title: "The API"), Stop)).StatusCode);
        foreach (var name in new[] { "blog", "new" })
            await RefusedAsync(await limited.PostAsJsonAsync(Projects, new SaveProject(name, "company"), Stop), HttpStatusCode.NotFound, "unknown-project");
        await RefusedAsync(await limited.GetAsync(Projects + "/blog/settings", Stop), HttpStatusCode.NotFound, "unknown-project");
        // Everybody chooses from the same list of base images.
        await RefusedAsync(await limited.PostAsJsonAsync(Projects, new SaveProject("api", BaseImage: "ghcr.io/other/base:1"), Stop), HttpStatusCode.Forbidden, "missing-permission");
        await http.PostAsJsonAsync(Projects, new SaveProject("blog", BaseImage: "ghcr.io/other/base:1"), Stop);
        Assert.Equal(HttpStatusCode.OK, (await limited.PostAsJsonAsync(Projects, new SaveProject("api", BaseImage: "ghcr.io/other/base:1"), Stop)).StatusCode);
        await EnvironmentAsync("Demo");
        using var demo = await KeyAsync("demo", [Permission.ProjectsManage], environments: ["demo"]);
        await RefusedAsync(await demo.PostAsJsonAsync(Projects, new SaveProject("new", "company"), Stop), HttpStatusCode.NotFound, "unknown-project");
        using var stranger = await KeyAsync("stranger", [Permission.InfrastructureRead], organization: Contoso);
        Assert.Empty((await stranger.GetFromJsonAsync<Packboat.Client.Registry[]>(Registries, Stop))!);
    }

    [Fact]
    public async Task Two_projects_never_share_a_repository()
    {
        using var http = await ManagerAsync();
        await http.PostAsJsonAsync(Registries, Company, Stop);
        await http.PostAsJsonAsync(Projects, new SaveProject("api", "company"), Stop);
        await http.PostAsJsonAsync(Projects, new SaveProject("blog", "company"), Stop);
        await RefusedAsync(await http.PostAsJsonAsync(Projects, new SaveProject("api", Repository: "blog"), Stop), HttpStatusCode.Conflict, "repository-taken");
        await RefusedAsync(await http.PostAsJsonAsync(Projects, new SaveProject("api", Repository: " blog"), Stop), HttpStatusCode.Conflict, "repository-taken");
        // The same registry under another name.
        await http.PostAsJsonAsync(Registries, Company with { Name = "again", Title = "Again" }, Stop);
        await RefusedAsync(await http.PostAsJsonAsync(Projects, new SaveProject("new", "again", Repository: "blog"), Stop), HttpStatusCode.Conflict, "repository-taken");
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync(Projects, new SaveProject("api", Repository: "api"), Stop)).StatusCode);
    }

    [Fact]
    public async Task The_same_request_at_the_same_moment_can_simply_be_sent_again()
    {
        using var http = await ManagerAsync();
        var feed = new SaveFeed("packages", SimulatedFeed.Address, "reader", "secret");
        foreach (var answer in await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => http.PostAsJsonAsync(Feeds, feed, Stop))))
            if (!answer.IsSuccessStatusCode) await RefusedAsync(answer, HttpStatusCode.Conflict, "busy");
        Assert.Equal(HttpStatusCode.OK, (await http.PostAsJsonAsync(Feeds, feed, Stop)).StatusCode);
        await http.PostAsJsonAsync(Registries, Company, Stop);
        foreach (var answer in await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => http.PostAsJsonAsync(Projects, new SaveProject("api", "company"), Stop))))
            if (!answer.IsSuccessStatusCode) await RefusedAsync(answer, HttpStatusCode.Conflict, "busy");
    }
}
