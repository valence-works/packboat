using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;

namespace Packboat.Tests.Api;

public sealed class TemplateTests(PortalHost portal) : ApiTests(portal)
{
    private const string Address = "/api/v1/templates";
    private const string Blog = """
        packboat: 1
        name: Our blog
        template:
          summary: A blog
          ask:
            web:
              Title: What the blog is called
              Password: At least 12 characters
        services:
          web:
            image: acme/blog:1
            port: 80
            settings:
              Color: blue
              Title:
              Region:
            secrets: [Password, Token]
        """;

    private static readonly (string Method, string Address)[] Editing = [("GET", "/our-blog"), ("GET", "/our-blog/images"), ("POST", "/our-blog/applications"), ("DELETE", "/our-blog")];

    [Fact]
    public async Task A_template_moves_from_one_organization_to_another_as_a_file()
    {
        using var http = await EditorAsync();
        Assert.Equal(new("our-blog", "Our blog", 1, true), await SaveAsync(http, Blog));
        var content = (await http.GetFromJsonAsync<TemplateContent>($"{Address}/our-blog", Stop))!;
        Assert.Equal(("Our blog", TemplateSource.Organization, 1), (content.Title, content.Source, content.Version));
        Assert.Equal([new("web", "Title", "What the blog is called"), new("web", "Region", null)], content.Questions);
        Assert.Equal([new("web", "Password", "At least 12 characters"), new("web", "Token", null)], content.Secrets);

        using var other = await KeyAsync("other", [Permission.ApplicationsRead, Permission.ApplicationsEdit], organization: Contoso);
        Assert.DoesNotContain(await ListAsync(other), row => row.Name == "our-blog");
        foreach (var (method, address) in Editing) await RefusedAsync(await SendAsync(other, method, Address + address), HttpStatusCode.NotFound, "unknown-template");
        Assert.Equal(new("our-blog", "Our blog", 1, true), await SaveAsync(other, content.File));
        Assert.Equal(content.File, (await other.GetFromJsonAsync<TemplateContent>($"{Address}/our-blog", Stop))!.File);
    }

    [Fact]
    public async Task The_answers_become_the_settings_of_a_new_application()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Blog);
        var made = await UseAsync(http, "our-blog", new("Blog of Ada", Answers: new() { ["web"] = new() { ["Title"] = "Ada writes" } }));
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        Assert.Equal(new("blog-of-ada", "Blog of Ada", 1, true), await made.Content.ReadFromJsonAsync<SavedApplication>(Stop));

        var file = (await http.GetFromJsonAsync<ApplicationContent>("/api/v1/applications/blog-of-ada/versions/1", Stop))!.File;
        Assert.Contains("Title: Ada writes", file);
        Assert.Contains("Color: blue", file);
        // Nobody answered this one, so each environment has to.
        Assert.Contains("Region:\n", file);
        Assert.Contains(Portal.Images.Digest("acme/blog", "1"), file);
        Assert.DoesNotContain("template", file);
        Assert.Equal("our-blog", (await http.GetFromJsonAsync<Application>("/api/v1/applications/blog-of-ada", Stop))!.Template);

        // The help stays with the application, also when it changes and when the template is gone.
        await http.PostAsJsonAsync("/api/v1/applications", new SaveApplication(file.Replace("blue", "red")), Stop);
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync($"{Address}/our-blog", Stop)).StatusCode);
        var origins = await InDatabaseAsync(db => db.ApplicationVersions.Where(row => row.OrganizationId == Acme.Id).OrderBy(row => row.Version).Select(row => row.Origin).ToArrayAsync(Stop));
        Assert.Equal(2, origins.Length);
        Assert.All(origins, origin => Assert.Contains("At least 12 characters", origin));
        Assert.Equal(["Title", "Region"], PortalJson.Decode<TemplateOrigin>(origins[0]!).Questions!["web"]);
        Assert.Equal(origins[0], origins[1]);
    }

    [Fact]
    public async Task Using_a_template_twice_never_changes_the_first_application()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Blog);
        Assert.Equal(HttpStatusCode.Created, (await UseAsync(http, "our-blog", new())).StatusCode);
        await RefusedAsync(await UseAsync(http, "our-blog", new()), HttpStatusCode.Conflict, "name-taken");
        await RefusedAsync(await UseAsync(http, "our-blog", new("Another", "our-blog")), HttpStatusCode.Conflict, "name-taken");
        Assert.Equal(HttpStatusCode.Created, (await UseAsync(http, "our-blog", new(Name: "second"))).StatusCode);
        Assert.Equal(1, (await http.GetFromJsonAsync<Application>("/api/v1/applications/our-blog", Stop))!.Version);

        var answers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => UseAsync(http, "our-blog", new("At once"))));
        Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.Created);
        foreach (var answer in answers.Where(answer => answer.StatusCode != HttpStatusCode.Created)) await RefusedAsync(answer, HttpStatusCode.Conflict, "name-taken");
    }

    [Fact]
    public async Task Answers_that_do_not_fit_are_refused()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Blog);
        foreach (var (service, name, value) in new[] { ("api", "Title", "x"), ("web", "Titel", "x"), ("web", "Password", "x"), ("web", "Color", "x"), ("web", "Title", "a\nb"), ("web", "Title", null!) })
            await RefusedAsync(await UseAsync(http, "our-blog", new(Answers: new() { [service] = new() { [name] = value } })), HttpStatusCode.BadRequest, "invalid-answer");
        await SaveAsync(http, Blog.Replace("Our blog", "Made").Replace("[Password, Token]", "{Password: , Token: signing}\npasswords: [signing]"));
        var made = await UseAsync(http, "made", new(Answers: new() { ["web"] = new() { ["Token"] = "x" } }));
        Assert.Contains("Packboat makes the password for Token", await made.Content.ReadAsStringAsync(Stop));
        Assert.Equal(["Password"], (await http.GetFromJsonAsync<TemplateContent>($"{Address}/made", Stop))!.Secrets.Select(secret => secret.Name));
        await RefusedAsync(await UseAsync(http, "our-blog", new(Images: new() { ["api"] = "acme/blog:1" })), HttpStatusCode.BadRequest, "invalid-answer");
        await RefusedAsync(await UseAsync(http, "our-blog", new(Images: new() { ["web"] = "acme/blog@" })), HttpStatusCode.BadRequest, "invalid-image");
        await RefusedAsync(await UseAsync(http, "our-blog", new(" ")), HttpStatusCode.BadRequest, "invalid-application");
        await RefusedAsync(await UseAsync(http, "our-blog", new(Name: "Not good")), HttpStatusCode.BadRequest, "invalid-name");
        await RefusedAsync(await UseAsync(http, "nothing", new()), HttpStatusCode.NotFound, "unknown-template");
        Assert.Empty((await http.GetFromJsonAsync<Application[]>("/api/v1/applications", Stop))!);
    }

    [Fact]
    public async Task What_goes_into_an_open_design_saves_nothing_and_has_free_names()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Blog + "\n    database: {server: data, name: blog, prefix: PG_}\nneeds:\n  data: postgresql");
        await Portal.SaveAsync(new ApplicationTemplate { OrganizationId = Acme.Id, Name = "newer", File = Blog.Replace("packboat: 1", "packboat: 2"), Version = 1, SavedUtc = Noon });
        Assert.Equal([new("data", "postgresql")], (await http.GetFromJsonAsync<TemplateContent>($"{Address}/our-blog", Stop))!.Databases);
        using var person = await PersonAsync((await MemberAsync("Ada", "developer")).Subject);
        Task<HttpResponseMessage> AddAsync(object input) => person.PostAsJsonAsync($"/api/orgs/{Acme.Id}/runtime/applications/definitions/template", input, Stop);
        var design = new { names = new[] { "web", "store" }, databases = new Dictionary<string, string[]> { ["store"] = ["blog"] } };

        var answer = await AddAsync(new { template = "our-blog", answers = new { web = new Dictionary<string, string> { ["Title"] = "Ada writes" } }, servers = new { data = "store" }, design });
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Stop));
        var definition = PortalJson.Decode<JsonElement>(await answer.Content.ReadAsStringAsync(Stop)).GetProperty("definition").Deserialize<Nuplane.Portal.Persistence.ApplicationDefinition>(JsonSerializerOptions.Web)!;
        Assert.Null(definition.Validate());
        Assert.Equal(("web-2", "Ada writes"), (definition.Services.Single().Name, definition.Services[0].Settings.Single(setting => setting.Name == "Title").Value));
        Assert.Equal(("store", "blog_2"), (definition.Resources.Single().Name, definition.Connections.Single().Binding!.Scope));

        foreach (var servers in new[] { new Dictionary<string, string?> { ["data"] = null }, new() { ["data"] = "other" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await AddAsync(new { template = "our-blog", servers, design })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AddAsync(new { template = "newer" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AddAsync(new { template = "our-blog", answers = new { web = new Dictionary<string, string> { ["Color"] = "x" } } })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AddAsync(new { template = "nothing" })).StatusCode);
        Assert.Empty((await http.GetFromJsonAsync<Application[]>("/api/v1/applications", Stop))!);
    }

    [Fact]
    public async Task An_image_that_somebody_else_cannot_use_can_be_replaced()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Blog.Replace("acme/blog:1", "registry.example/acme/blog:1") + "\n  jobs:\n    image: acme/jobs:1");
        var images = (await http.GetFromJsonAsync<TemplateImage[]>($"{Address}/our-blog/images", Stop))!;
        Assert.Equal(["web", "jobs"], images.Select(row => row.Service));
        Assert.Equal("registry.example/acme/blog:1", images[0].Image);
        Assert.Contains("registry.example", images[0].Problem);
        Assert.DoesNotContain("Line", images[0].Problem);
        Assert.Null(images[1].Problem);

        Assert.Equal(HttpStatusCode.BadRequest, (await UseAsync(http, "our-blog", new())).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await UseAsync(http, "our-blog", new(Images: new() { ["web"] = "acme/blog:1" }))).StatusCode);
    }

    [Fact]
    public async Task An_old_template_still_gives_the_image_that_it_was_made_with()
    {
        using var http = await EditorAsync();
        var before = Portal.Images.Digest("acme/moving", "1");
        await SaveAsync(http, Blog.Replace("acme/blog:1", $"acme/moving:1@{before}"));
        Portal.Images.Push("acme/moving", "1");
        Assert.NotEqual(before, Portal.Images.Digest("acme/moving", "1"));
        Assert.Null((await http.GetFromJsonAsync<TemplateImage[]>($"{Address}/our-blog/images", Stop))!.Single().Problem);
        Assert.Equal(HttpStatusCode.Created, (await UseAsync(http, "our-blog", new())).StatusCode);
        var file = (await http.GetFromJsonAsync<ApplicationContent>("/api/v1/applications/our-blog/versions/1", Stop))!.File;
        Assert.Contains(before, file);
        Assert.False((await (await http.PostAsJsonAsync("/api/v1/applications", new SaveApplication(file), Stop)).Content.ReadFromJsonAsync<SavedApplication>(Stop))!.Changed);
    }

    [Fact]
    public async Task Nobody_replaces_a_template_by_accident()
    {
        using var http = await EditorAsync();
        Assert.Equal(1, (await SaveAsync(http, Blog, basedOn: 0)).Version);
        Assert.Equal(new("our-blog", "Our blog", 1, false), await SaveAsync(http, Blog.ReplaceLineEndings("\r\n")));
        await RefusedAsync(await PostAsync(http, new(Blog.Replace("blue", "red"), BasedOn: 0)), HttpStatusCode.Conflict, "newer-version");
        Assert.Equal(new("our-blog", "Our blog", 2, true), await SaveAsync(http, Blog.Replace("blue", "red"), basedOn: 1));
        await RefusedAsync(await PostAsync(http, new(Blog, BasedOn: 1)), HttpStatusCode.Conflict, "newer-version");
        // Somebody removed it, and somebody else made a new one in the meantime.
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync($"{Address}/our-blog", Stop)).StatusCode);
        await RefusedAsync(await PostAsync(http, new(Blog, BasedOn: 2)), HttpStatusCode.Conflict, "newer-version");
        Assert.Equal(new("our-blog", "Our blog", 4, true), await SaveAsync(http, Blog, basedOn: 0));
        await RefusedAsync(await PostAsync(http, new(Blog.Replace("blue", "red"), BasedOn: 2)), HttpStatusCode.Conflict, "newer-version");
        // Another title with the same short form.
        await RefusedAsync(await PostAsync(http, new(Blog.Replace("Our blog", "Our-blog"))), HttpStatusCode.Conflict, "name-taken");
        Assert.Equal(new("our-blog", "Our-blog", 5, true), await SaveAsync(http, Blog.Replace("Our blog", "Our-blog"), "our-blog"));
        await RefusedAsync(await PostAsync(http, new(Blog, "Not good")), HttpStatusCode.BadRequest, "invalid-name");
        await RefusedAsync(await PostAsync(http, new(Blog, BasedOn: -1)), HttpStatusCode.BadRequest, "invalid-version");

        var saved = await Task.WhenAll(Enumerable.Range(0, 5).Select(number => SaveAsync(http, Blog.Replace("blue", "color" + number), "at-once")));
        Assert.Equal([1, 2, 3, 4, 5], saved.Select(row => row.Version).Order());
    }

    [Fact]
    public async Task A_file_without_a_name_goes_to_the_template_with_that_title()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Blog, "news");
        Assert.Equal(new("news", "our BLOG", 2, true), await SaveAsync(http, Blog.Replace("Our blog", "our BLOG")));
        await SaveAsync(http, Blog, "more-news");
        await RefusedAsync(await PostAsync(http, new(Blog.Replace("blue", "red"))), HttpStatusCode.Conflict, "name-needed");
    }

    [Fact]
    public async Task Two_titles_with_the_same_short_form_at_once_stay_two_templates()
    {
        using var http = await EditorAsync();
        // Who comes first is chance, so try it a few times.
        for (var round = 0; round < 10; round++)
        {
            var answers = await Task.WhenAll(new[] { "-", "_", ".", "+" }.Select(mark => PostAsync(http, new(Blog.Replace("Our blog", $"Blog{mark}{round}")))));
            Assert.Single(answers, answer => answer.StatusCode == HttpStatusCode.Created);
            foreach (var answer in answers.Where(answer => answer.StatusCode != HttpStatusCode.Created)) await RefusedAsync(answer, HttpStatusCode.Conflict, "name-taken");
        }
    }

    [Fact]
    public async Task What_Packboat_saves_is_what_it_checked()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, "\uFEFF# One\fline\r\n" + Blog);
        var content = (await http.GetFromJsonAsync<TemplateContent>($"{Address}/our-blog", Stop))!;
        Assert.Null(content.Problem);
        Assert.StartsWith("# One\fline\npackboat: 1", content.File);
    }

    [Fact]
    public async Task A_template_that_this_Packboat_cannot_read_only_hides_itself()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Blog);
        await Portal.SaveAsync(new ApplicationTemplate { OrganizationId = Acme.Id, Name = "newer", File = Blog.Replace("packboat: 1", "packboat: 2"), Version = 3, SavedUtc = Noon });
        var list = await ListAsync(http);
        Assert.Contains(list, row => row is { Name: "our-blog", Problem: null });
        Assert.NotNull(list.Single(row => row.Name == "newer").Problem);
        var content = (await http.GetFromJsonAsync<TemplateContent>($"{Address}/newer", Stop))!;
        Assert.Contains("packboat: 2", content.File);
        Assert.StartsWith("Line 1", content.Problem);
        Assert.Empty(content.Questions);
        await RefusedAsync(await http.GetAsync($"{Address}/newer/images", Stop), HttpStatusCode.Conflict, "unreadable-template");
        await RefusedAsync(await UseAsync(http, "newer", new()), HttpStatusCode.Conflict, "unreadable-template");
        Assert.Equal(2, (await SaveAsync(http, Blog.Replace("blue", "red"))).Version);
        Assert.Equal(4, (await SaveAsync(http, Blog, "newer", 3)).Version);
    }

    [Fact]
    public async Task A_registry_that_does_not_work_is_a_problem_of_one_image()
    {
        using var http = await EditorAsync();
        await SaveAsync(http, Blog.Replace("acme/blog:1", "acme/trouble:1") + "\n  jobs:\n    image: acme/jobs:1");
        try
        {
            foreach (var (status, _, _) in RegistryTrouble)
            {
                Portal.Images.Trouble["acme/trouble"] = status;
                var images = (await http.GetFromJsonAsync<TemplateImage[]>($"{Address}/our-blog/images", Stop))!;
                Assert.False(string.IsNullOrWhiteSpace(images[0].Problem));
                Assert.Null(images[1].Problem);
            }
        }
        finally { Portal.Images.Trouble.TryRemove("acme/trouble", out _); }
    }

    [Fact]
    public async Task A_mistake_says_its_line_before_anything_is_saved()
    {
        using var http = await EditorAsync();
        foreach (var (file, line) in new[] { (Blog.Replace("port: 80", "prot: 80"), "Line 12"), (Blog.Replace("port: 80", "port: 80\n    folder: data"), "Line 13"), (Blog.Replace("Title: What", "Titel: What"), "Line 7") })
        {
            var answer = await PostAsync(http, new(file));
            Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
            Assert.StartsWith(line, (await answer.Content.ReadFromJsonAsync<Problem>(Stop))!.Detail);
        }
        Assert.DoesNotContain(await ListAsync(http), row => row.Source == TemplateSource.Organization);
    }

    [Fact]
    public async Task A_template_of_the_organization_replaces_one_of_Packboat()
    {
        using var http = await EditorAsync();
        var offered = (await ListAsync(http)).Single(row => row.Name == "orchard-core");
        Assert.Equal((TemplateSource.Packboat, null), (offered.Source, offered.SavedAt));
        await RefusedAsync(await http.DeleteAsync($"{Address}/orchard-core", Stop), HttpStatusCode.Conflict, "built-in");
        await RefusedAsync(await http.DeleteAsync($"{Address}/nothing", Stop), HttpStatusCode.NotFound, "unknown-template");

        var file = (await http.GetFromJsonAsync<TemplateContent>($"{Address}/orchard-core", Stop))!.File;
        await SaveAsync(http, file.Replace("RecipeName: Blog", "RecipeName: Agency"), basedOn: 0);
        Assert.Equal(TemplateSource.Organization, (await ListAsync(http)).Single(row => row.Name == "orchard-core").Source);
        Assert.Equal(HttpStatusCode.NoContent, (await http.DeleteAsync($"{Address}/orchard-core", Stop)).StatusCode);
        Assert.Equal(TemplateSource.Packboat, (await ListAsync(http)).Single(row => row.Name == "orchard-core").Source);
    }

    [Fact]
    public async Task Somebody_who_may_only_look_sees_the_list_and_not_the_settings()
    {
        using var editor = await EditorAsync();
        await SaveAsync(editor, Blog);
        using var http = await KeyAsync("reader", [Permission.ApplicationsRead]);
        Assert.Contains(await ListAsync(http), row => row is { Name: "our-blog", Summary: "A blog", SavedAt: not null });
        foreach (var (method, address) in Editing) Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(http, method, Address + address)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(http, new(Blog))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await editor.GetAsync($"{Address}/our-blog", Stop)).StatusCode);
    }

    private Task<HttpClient> EditorAsync() => KeyAsync("editor", [Permission.ApplicationsRead, Permission.ApplicationsEdit]);
    private static async Task<Template[]> ListAsync(HttpClient http) => (await http.GetFromJsonAsync<Template[]>(Address, Stop))!;
    private static Task<HttpResponseMessage> UseAsync(HttpClient http, string template, UseTemplate choices) => http.PostAsJsonAsync($"{Address}/{template}/applications", choices, Stop);
    private static Task<HttpResponseMessage> PostAsync(HttpClient http, SaveTemplate template) => http.PostAsJsonAsync(Address, template, Stop);

    private static async Task<SavedTemplate> SaveAsync(HttpClient http, string file, string? name = null, int? basedOn = null)
    {
        var answer = await PostAsync(http, new(file, name, basedOn));
        Assert.True(answer.IsSuccessStatusCode, await answer.Content.ReadAsStringAsync(Stop));
        return (await answer.Content.ReadFromJsonAsync<SavedTemplate>(Stop))!;
    }
}
