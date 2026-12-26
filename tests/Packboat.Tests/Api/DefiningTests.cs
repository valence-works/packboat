using System.Net;
using System.Net.Http.Json;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;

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
              "settings": { "Color": "blue", "Region": null }, "secrets": ["ApiKey"] } } }
            """)).Changed);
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
    public async Task Scripts_at_the_same_moment_make_one_application()
    {
        using var http = await EditorAsync();
        var saved = await Task.WhenAll(Enumerable.Range(0, 3).Select(number => SaveAsync(http, Shop.Replace("blue", "color" + number))));
        Assert.All(saved, row => Assert.Equal("my-shop", row.Name));
        Assert.Equal([1, 2, 3], saved.Select(row => row.Version).Order());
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
