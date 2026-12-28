using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;
using ApplicationDefinition = Nuplane.Portal.Persistence.ApplicationDefinition;

namespace Packboat.Tests.Api;

public sealed class DefiningTests(PortalHost portal) : ApiTests(portal)
{
    private const string Shop = """
        packboat: 1
        name: My shop
        services:
          web:
            image: acme/web:1
            port: 80
            path: /
            settings:
              Color: blue
              Region:
            secrets: [ApiKey]
        """;

    [Fact]
    public async Task Saving_again_adds_a_version_only_when_something_changed()
    {
        using var http = await EditorAsync();
        var first = await http.PostAsJsonAsync("/api/v1/applications", new SaveApplication(Shop), Stop);
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(new("my-shop", "My shop", 1, true), await first.Content.ReadFromJsonAsync<SavedApplication>(Stop));
        Assert.Equal(new("my-shop", "My shop", 1, false), await SaveAsync(http, Shop));
        Assert.Equal(new("my-shop", "My shop", 2, true), await SaveAsync(http, Shop.Replace("blue", "red")));

        var content = (await http.GetFromJsonAsync<ApplicationContent>("/api/v1/applications/my-shop/versions/2", Stop))!;
        Assert.Contains($"image: docker.io/acme/web:1@{Portal.Images.Digest("acme/web", "1")}", content.File);
        // What Packboat shows is a file that it accepts, and it means the same.
        Assert.Equal(new("my-shop", "My shop", 2, false), await SaveAsync(http, content.File));

        // The same tag is another image now, so this is another application.
        Portal.Images.Push("acme/web", "1");
        Assert.Equal(new("my-shop", "My shop", 3, true), await SaveAsync(http, Shop.Replace("blue", "red")));
    }

    [Fact]
    public async Task A_program_can_send_the_file_as_JSON()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Shop);
        Assert.False((await SaveAsync(http, """
            { "packboat": 1, "name": "My shop", "services": { "web": { "image": "acme/web:1", "port": 80, "path": "/",
              "settings": { "Color": "blue", "Region": null }, "secrets": ["ApiKey"], "folder": null, "connections": null } }, "needs": null }
            """)).Changed);
        // Some tools on Windows start a file with a mark that nobody sees.
        Assert.False((await SaveAsync(http, "\uFEFF" + Shop)).Changed);
        await RefusedAsync(await PostAsync(http, new("""{ "packboat": 1, "name": "My shop", "services": { "web": null } }""")), HttpStatusCode.BadRequest, "invalid-file");
    }

    [Fact]
    public async Task Somebody_who_says_what_they_edited_never_overwrites_a_newer_version()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Shop, basedOn: 0);
        await SaveAsync(http, Shop.Replace("blue", "red"), basedOn: 1);
        await RefusedAsync(await PostAsync(http, new(Shop.Replace("blue", "green"), BasedOn: 1)), HttpStatusCode.Conflict, "newer-version");
        await RefusedAsync(await PostAsync(http, new(Shop.Replace("blue", "green"), BasedOn: 0)), HttpStatusCode.Conflict, "newer-version");
        await RefusedAsync(await PostAsync(http, new(Shop.Replace("My shop", "Other"), BasedOn: 1)), HttpStatusCode.NotFound, "unknown-application");
        // A script that tries once more after a lost answer isn't a conflict.
        Assert.Equal(new("my-shop", "My shop", 2, false), await SaveAsync(http, Shop.Replace("blue", "red"), basedOn: 1));
        Assert.Equal(3, (await SaveAsync(http, Shop.Replace("blue", "green"))).Version);
    }

    [Fact]
    public async Task A_pipeline_can_replace_only_the_images_that_it_built()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Shop + "\n  jobs:\n    image: acme/jobs:1");
        var built = $"docker.io/acme/web@{Portal.Images.Digest("acme/web", "2")}";
        Assert.Equal(new("my-shop", "My shop", 2, true), await UseAsync(new() { ["web"] = built }));
        var file = (await http.GetFromJsonAsync<ApplicationContent>("/api/v1/applications/my-shop/versions/2", Stop))!.File;
        Assert.Contains("image: " + built, file);
        Assert.Contains($"image: docker.io/acme/jobs:1@{Portal.Images.Digest("acme/jobs", "1")}", file);
        Assert.Contains("Color: blue", file);
        // A pipeline that runs again changes nothing. A tag works too.
        Assert.False((await UseAsync(new() { ["web"] = built })).Changed);
        Assert.Equal(3, (await UseAsync(new() { ["web"] = "acme/web:3", ["jobs"] = "acme/jobs:2" })).Version);

        await RefusedAsync(await SendAsync(new() { ["api"] = built }), HttpStatusCode.Conflict, "unknown-service");
        foreach (var wrong in new Dictionary<string, string>?[] { null, [], new() { ["web"] = "acme/web@" }, new() { ["web"] = null! } })
            await RefusedAsync(await SendAsync(wrong!), HttpStatusCode.BadRequest, "invalid-image");
        var missing = await SendAsync(new() { ["web"] = "acme/web:missing" });
        // There is no file, so the message must not name a line.
        Assert.StartsWith("docker.io/acme/web has no tag missing", (await missing.Content.ReadFromJsonAsync<Problem>(Stop))!.Detail);
        Assert.Equal(3, (await http.GetFromJsonAsync<Application>("/api/v1/applications/my-shop", Stop))!.Version);

        Task<HttpResponseMessage> SendAsync(Dictionary<string, string> images) => http.PostAsJsonAsync("/api/v1/applications/my-shop/images", new UseImages(images), Stop);
        async Task<SavedApplication> UseAsync(Dictionary<string, string> images)
        {
            var answer = await SendAsync(images);
            Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Stop));
            return (await answer.Content.ReadFromJsonAsync<SavedApplication>(Stop))!;
        }
    }

    [Fact]
    public async Task Two_titles_with_the_same_short_form_stay_two_applications()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Shop);
        await RefusedAsync(await PostAsync(http, new(Shop.Replace("My shop", "My-shop"))), HttpStatusCode.Conflict, "name-taken");
        Assert.Equal(new("my-shop-nl", "My-shop", 1, true), await SaveAsync(http, Shop.Replace("My shop", "My-shop"), "my-shop-nl"));
        Assert.Equal(new("my-shop", "Webshop", 2, true), await SaveAsync(http, Shop.Replace("My shop", "Webshop"), "my-shop"));
        await RefusedAsync(await PostAsync(http, new(Shop, "Not good")), HttpStatusCode.BadRequest, "invalid-name");
    }

    [Fact]
    public async Task A_file_without_a_name_goes_to_the_application_with_that_title()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Shop);
        // Somebody gave it another title, for example in the portal.
        await SaveAsync(http, Shop.Replace("My shop", "Webshop"), "my-shop");
        Assert.Equal(new("my-shop", "Webshop", 3, true), await SaveAsync(http, Shop.Replace("My shop", "Webshop").Replace("blue", "red")));
        await RefusedAsync(await PostAsync(http, new(Shop)), HttpStatusCode.Conflict, "name-taken");

        await SaveAsync(http, Shop.Replace("My shop", "Webshop"), "webshop-nl");
        await RefusedAsync(await PostAsync(http, new(Shop.Replace("My shop", "Webshop"))), HttpStatusCode.Conflict, "name-needed");
        Assert.Equal(2, (await SaveAsync(http, Shop.Replace("My shop", "Webshop").Replace("blue", "red"), "webshop-nl")).Version);
    }

    [Fact]
    public async Task An_application_from_before_a_check_can_still_be_sent_unchanged()
    {
        using var http = await EditorAsync();
        const string file = """
            packboat: 1
            name: Old site
            services:
              web: { image: orchardproject/orchardcore-cms-linux:3.0.1, port: 80, path: /, database: { server: data, name: site, prefix: DATA_ } }
            needs: { data: postgresql }
            """;
        await SaveAsync(http, file);
        await RefusedAsync(await PostAsync(http, new(file.Replace("postgresql", "mongodb"))), HttpStatusCode.BadRequest, "invalid-application");
        var row = await InDatabaseAsync(db => db.ApplicationVersions.AsNoTracking().SingleAsync(row => row.OrganizationId == Acme.Id, Stop));
        await Portal.SaveAsync(new Nuplane.Portal.Persistence.ApplicationVersion
        {
            OrganizationId = Acme.Id, DefinitionId = row.DefinitionId, Version = 2, Name = row.Name, CreatedUtc = DateTime.UtcNow, Document = row.Document.Replace("postgresql", "mongodb")
        });
        Assert.Equal(new("old-site", "Old site", 2, false), await SaveAsync(http, file.Replace("postgresql", "mongodb")));
    }

    [Fact]
    public async Task Another_order_is_the_same_application()
    {
        using var http = await EditorAsync();
        var shop = Shop + "\n  jobs:\n    image: acme/jobs:1\n    settings: { One: 1, Two: 2 }";
        await SaveAsync(http, shop);
        Assert.False((await SaveAsync(http, shop.Replace("{ One: 1, Two: 2 }", "{ Two: 2, One: 1 }"))).Changed);
        // The canvas can save a secret before the other settings, and a file always writes it after them.
        var row = await InDatabaseAsync(db => db.ApplicationVersions.AsNoTracking().SingleAsync(row => row.OrganizationId == Acme.Id, Stop));
        var definition = PortalJson.Decode<ApplicationDefinition>(row.Document);
        await Portal.SaveAsync(new Nuplane.Portal.Persistence.ApplicationVersion
        {
            OrganizationId = Acme.Id, DefinitionId = row.DefinitionId, Version = 2, Name = row.Name, CreatedUtc = DateTime.UtcNow,
            Document = PortalJson.Encode(definition with { Services = [.. definition.Services.Reverse().Select(service => service with { Settings = [.. service.Settings.Reverse()] })] })
        });
        var file = (await http.GetFromJsonAsync<ApplicationContent>("/api/v1/applications/my-shop/versions/2", Stop))!.File;
        Assert.Equal(new("my-shop", "My shop", 2, false), await SaveAsync(http, file));
    }

    [Fact]
    public async Task A_registry_that_does_not_answer_is_not_a_mistake_in_the_file()
    {
        using var http = await EditorAsync();
        foreach (var (registry, status, code) in RegistryTrouble)
        {
            Portal.Images.Trouble["acme/broken"] = registry;
            await RefusedAsync(await PostAsync(http, new(Shop.Replace("acme/web", "acme/broken"))), status, code);
        }
    }

    [Fact]
    public async Task A_request_that_says_something_impossible_is_refused()
    {
        await EnvironmentAsync("Demo");
        using var http = await EditorAsync();
        await RefusedAsync(await PostAsync(http, new(Shop, BasedOn: -1)), HttpStatusCode.BadRequest, "invalid-version");
        await RefusedAsync(await http.PostAsJsonAsync("/api/v1/applications", new { file = Shop, basedon = 0, based = 1 }, Stop), HttpStatusCode.BadRequest, "invalid-request");
        await SaveAsync(http, Shop);
        await RefusedAsync(await http.PutAsJsonAsync("/api/v1/applications/my-shop/environments/demo/settings", new SaveEnvironmentSettings("", -1), Stop), HttpStatusCode.BadRequest, "invalid-version");
    }

    [Fact]
    public async Task Scripts_at_the_same_moment_make_one_application()
    {
        using var http = await EditorAsync();
        var saved = await Task.WhenAll(Enumerable.Range(0, 6).Select(number => SaveAsync(http, Shop.Replace("blue", "color" + number))));
        Assert.All(saved, row => Assert.Equal("my-shop", row.Name));
        Assert.Equal([1, 2, 3, 4, 5, 6], saved.Select(row => row.Version).Order());
        Assert.Single((await http.GetFromJsonAsync<Application[]>("/api/v1/applications", Stop))!);
    }

    [Theory]
    [InlineData("port: 80", "prot: 80", "invalid-file")]
    [InlineData("acme/web:1", "acme/web:missing", "invalid-file")]
    [InlineData("acme/web:1", "registry.example/web:1", "invalid-file")]
    [InlineData("web:\n", "web:\n    user: \"0:0:0\"\n", "invalid-file")]
    [InlineData(Shop, "", "invalid-file")]
    public async Task A_mistake_in_the_file_gets_a_code(string right, string wrong, string code)
    {
        using var http = await EditorAsync();
        await RefusedAsync(await PostAsync(http, new(Shop.Replace(right, wrong))), HttpStatusCode.BadRequest, code);
        Assert.Empty((await http.GetFromJsonAsync<Application[]>("/api/v1/applications", Stop))!);
    }

    [Fact]
    public async Task An_environment_fills_in_its_own_values()
    {
        await EnvironmentAsync("Demo place");
        using var http = await EditorAsync();
        await SaveAsync(http, Shop);
        const string address = "/api/v1/applications/my-shop/environments/demo-place/settings";
        var before = (await http.GetFromJsonAsync<EnvironmentSettings>(address, Stop))!;
        Assert.Equal(0, before.Version);
        Assert.Contains("environment: Demo place", before.File);

        const string file = """
            packboat: 1
            app: my-shop
            environment: demo-place
            services:
              web:
                copies: 2
                settings:
                  Region: north
            """;
        async Task<HttpResponseMessage> PutAsync(string text, int? basedOn = null) => await http.PutAsJsonAsync(address, new SaveEnvironmentSettings(text, basedOn), Stop);
        Assert.Equal(new(1, true), await (await PutAsync(file)).Content.ReadFromJsonAsync<SavedSettings>(Stop));
        Assert.Equal(new(1, false), await (await PutAsync(file)).Content.ReadFromJsonAsync<SavedSettings>(Stop));
        var after = (await http.GetFromJsonAsync<EnvironmentSettings>(address, Stop))!;
        Assert.Contains("Region: north", after.File);
        Assert.Equal(new(1, false), await (await PutAsync(after.File)).Content.ReadFromJsonAsync<SavedSettings>(Stop));

        await RefusedAsync(await PutAsync(file.Replace("north", "south"), basedOn: 0), HttpStatusCode.Conflict, "newer-version");
        await RefusedAsync(await PutAsync(file.Replace("demo-place", "production")), HttpStatusCode.BadRequest, "invalid-file");
        await RefusedAsync(await PutAsync(file.Replace("Region: north", "ApiKey: secret")), HttpStatusCode.BadRequest, "invalid-file");
        await RefusedAsync(await PutAsync(file.Replace("copies: 2", "copies: 99")), HttpStatusCode.BadRequest, "invalid-settings");
        // Leaving everything out goes back to the defaults.
        Assert.Equal(new(2, true), await (await PutAsync("{ packboat: 1, app: My shop, environment: Demo place }")).Content.ReadFromJsonAsync<SavedSettings>(Stop));
    }

    [Fact]
    public async Task A_limited_key_does_not_reach_the_settings_of_another_environment()
    {
        await EnvironmentAsync("Demo");
        await EnvironmentAsync("Production");
        using var editor = await EditorAsync();
        await SaveAsync(editor, Shop);
        using var http = await KeyAsync("pipeline", [Permission.SettingsEdit], environments: ["demo"]);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/api/v1/applications/my-shop/environments/demo/settings", Stop)).StatusCode);
        await RefusedAsync(await http.GetAsync("/api/v1/applications/my-shop/environments/production/settings", Stop), HttpStatusCode.NotFound, "unknown-environment");
        await RefusedAsync(await http.PutAsJsonAsync("/api/v1/applications/my-shop/environments/production/settings",
            new SaveEnvironmentSettings("{ packboat: 1, app: My shop, environment: Production }"), Stop), HttpStatusCode.NotFound, "unknown-environment");
    }

    private Task<HttpClient> EditorAsync() => KeyAsync("editor", [Permission.ApplicationsRead, Permission.ApplicationsEdit, Permission.SettingsEdit]);

    private static Task<HttpResponseMessage> PostAsync(HttpClient http, SaveApplication application) => http.PostAsJsonAsync("/api/v1/applications", application, Stop);

    private static async Task<SavedApplication> SaveAsync(HttpClient http, string file, string? name = null, int? basedOn = null)
    {
        var answer = await PostAsync(http, new(file, name, basedOn));
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Stop));
        return (await answer.Content.ReadFromJsonAsync<SavedApplication>(Stop))!;
    }
}
