using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class TemplateFileTests
{
    private static readonly string Digest = "sha256:" + new string('4', 64);
    private static readonly string Blog = $$"""
        packboat: 1
        name: Blog
        template:
          summary: A blog
          category: Websites
          website: https://blog.example/start
          ask:
            web:
              Title: What the blog is called
              Password: At least 12 characters
        services:
          web:
            image: ghcr.io/acme/blog:2@{{Digest}}
            port: 8080
            settings:
              Color: blue
              Title:
            secrets: [Password]

        """.ReplaceLineEndings("\n");

    public static TheoryData<string> BuiltIn => [.. ApplicationTemplates.BuiltIn.Select(row => row.Name)];

    [Fact]
    public void A_template_says_what_it_is_and_what_to_ask()
    {
        var read = ApplicationFile.Read(Blog);
        Assert.Null(read.Problem());
        Assert.Equal(("A blog", "Websites", "https://blog.example/start"), (read.Template!.Summary, read.Template.Category, read.Template.Website));
        Assert.Equal("What the blog is called", read.Template.Ask.About("web", "Title"));
        Assert.Null(read.Template.Ask.About("web", "Color"));
        Assert.Equal(Blog, ApplicationFile.Write(read.Definition, read.Template));
        // An application that is made from it is an ordinary one.
        Assert.DoesNotContain("template", ApplicationFile.Write(read.Definition));
        Assert.Null(ApplicationFile.Read(ApplicationFile.Write(read.Definition)).Template);
    }

    [Theory]
    [InlineData("      Title: What", "      Titel: What", "Line 9: web has no setting or secret named Titel.")]
    [InlineData("      Title: What", "      Color: What", "Line 9: Color has a default")]
    [InlineData("    web:\n      Title", "    api:\n      Title", "Line 8: There is no service named api.")]
    [InlineData("https://blog", "javascript://blog", "Line 6: Write a complete address")]
    [InlineData("https://blog", "https://me@blog", "Line 6: Write a complete address")]
    [InlineData("summary: A blog", "summary: \"A\\nblog\"", "Line 4: Use up to 200 characters on one line.")]
    [InlineData("category: Websites", "categories: Websites", "Line 5: Packboat doesn’t know “categories” here.")]
    [InlineData("category: Websites", "category:", "Line 5: Fill in a value here.")]
    public void A_mistake_in_the_description_is_refused_with_its_line(string before, string after, string message)
    {
        Assert.Contains(before, Blog);
        Assert.StartsWith(message, Assert.Throws<ApplicationFileException>(() => ApplicationFile.Read(Blog.Replace(before, after))).Message);
    }

    [Theory]
    [InlineData("    port: 8080", "    port: 8080\n    folder: data", "Line 15: ")]
    [InlineData("    port: 8080", "    port: 8080\n    path: start", "Line 15: ")]
    [InlineData("    port: 8080", "    port: 8080\n    health: start", "Line 15: ")]
    [InlineData("    secrets: [Password]", "    secrets: [Password, Color]", "Line 18: ")]
    public void Everything_that_Packboat_checks_later_has_a_line_too(string before, string after, string message)
    {
        Assert.Contains(before, Blog);
        Assert.StartsWith(message, ApplicationFile.Read(Blog.Replace(before, after)).Problem()?.Message);
    }

    [Fact]
    public void A_secret_with_the_name_of_a_word_of_the_file_does_not_move_the_line()
    {
        var file = Blog.Replace("secrets: [Password]", "path: start\n    secrets: [Password, path, image]");
        Assert.StartsWith("Line 18: The path of web", ApplicationFile.Read(file).Problem()?.Message);
        Assert.Equal(13, ApplicationFile.Read(file).LineOf("web", "image"));
    }

    [Fact]
    public void A_cycle_names_a_service_that_is_part_of_it()
    {
        var file = $"packboat: 1\nname: App\nservices:\n" + Service("a", "b") + Service("b", "c") + Service("c", "b");
        Assert.Equal("Line 7: The connections form a cycle.", ApplicationFile.Read(file).Problem()?.Message);
        static string Service(string name, string next) => $"  {name}:\n    image: nginx\n    connections: {{Next: {{to: {next}, as: host}}}}\n";
    }

    [Theory, MemberData(nameof(BuiltIn))]
    public void What_comes_with_Packboat_is_complete(string name)
    {
        var template = ApplicationTemplates.BuiltIn.Single(row => row.Name == name);
        Assert.Null(template.Content!.Problem());
        Assert.Equal(name, ShortName.From(template.Title, "template"));
        Assert.NotNull(template.Details.Summary);
        Assert.NotNull(template.Details.Category);
        Assert.NotNull(template.Details.Website);
        // Elsa is the one that only works in local Docker.
        Assert.Equal(name == "elsa", AzureReleasePlan.Problem(template.Content.Definition) is not null);
        foreach (var service in template.Content!.Definition.Services)
        {
            // Without a digest, somebody could change what everybody gets.
            Assert.NotEqual("", service.Image.Digest);
            Assert.All(service.Settings.Where(setting => setting is { Value: null, Password: null }), setting => Assert.NotNull(template.Details.Ask.About(service.Name, setting.Name)));
        }
    }

    [Fact]
    public void The_example_that_an_AI_gets_works()
    {
        var instructions = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "instructions.md")).ReplaceLineEndings("\n");
        var template = ApplicationFile.Read(instructions.Split("```yaml\n")[1].Split("```")[0]);
        Assert.Null(template.Problem());
        Assert.NotNull(template.Template!.Ask.About("web", "Shop__AdminPassword"));
    }

    [Fact]
    public void An_application_becomes_a_template_without_the_values_that_it_asks_for()
    {
        var application = ApplicationFile.Read(Blog).Definition;
        application = application with { Services = [application.Services[0] with { Settings =
            [.. application.Services[0].Settings.Select(setting => setting.Name == "Title" ? setting with { Value = "Mine" } : setting)] }] };
        var file = ApplicationTemplates.Write(application, new("Our blog", " A blog ", " ", null,
            new() { ["web"] = new() { ["Title"] = "What the blog is called", ["Password"] = " " } }));
        var template = ApplicationFile.Read(file);
        Assert.Equal(("Our blog", "A blog", null, null), (template.Definition.Name, template.Template!.Summary, template.Template.Category, template.Template.Website));
        Assert.Equal([("Color", "blue"), ("Title", null), ("Password", null)], template.Definition.Services[0].Settings.Select(setting => (setting.Name, setting.Value)));
        Assert.Equal(("What the blog is called", null), (template.Template.Ask.About("web", "Title"), template.Template.Ask.About("web", "Password")));
        // Asking for a setting without saying anything about it is fine too.
        Assert.DoesNotContain("Mine", ApplicationTemplates.Write(application, new(Ask: new() { ["web"] = new() { ["Title"] = null } })));
    }

    [Fact]
    public void A_template_does_not_take_along_the_address_of_the_application()
    {
        var application = ApplicationFile.Read(Blog.Replace("Color: blue", "Color: https://mine.example").Replace("    port: 8080\n", "    port: 8080\n    path: /\n    address: Color\n")).Definition;
        Assert.Null(application.FindProblem() is { Part: not "image" } problem ? problem.Message : null);
        Assert.Equal(new("Color", false, "", Address: true), ApplicationFile.Read(ApplicationTemplates.Write(application, new())).Definition.Services[0].Settings[0]);
    }

    [Fact]
    public void A_mistake_in_the_form_is_explained_without_a_line()
    {
        var application = ApplicationFile.Read(Blog).Definition;
        var problem = Assert.Throws<ApplicationFileException>(() => ApplicationTemplates.Write(application, new(Website: "blog.example")));
        Assert.StartsWith("Write a complete address", problem.Reason);
    }

    private static readonly string Shop = $$"""
        packboat: 1
        name: Shop
        services:
          web:
            image: ghcr.io/acme/shop:2@{{Digest}}
            port: 8080
            secrets:
              CACHE: cache
            connections:
              CACHE_HOST: {to: cache, as: host}
            database: {server: data, name: shop, prefix: PG_}
          worker:
            image: ghcr.io/acme/worker:2@{{Digest}}
            database: {server: data, name: shop, prefix: PG_}
          audit:
            image: ghcr.io/acme/audit:2@{{Digest}}
            database: {server: archive, name: shop, prefix: PG_}
          cache:
            image: ghcr.io/acme/cache:2@{{Digest}}
            port: 6379
            secrets:
              CACHE: cache
        passwords: [cache]
        needs:
          data: postgresql
          archive: postgresql

        """.ReplaceLineEndings("\n");

    [Fact]
    public void What_is_added_to_an_empty_design_keeps_its_names()
    {
        var added = ApplicationFile.Read(Shop).Definition;
        Assert.Equal(Shop, ApplicationFile.Write(ApplicationTemplates.Fit(added, new Dictionary<string, string>(), new())));
    }

    [Fact]
    public void What_is_added_gets_names_that_are_free_and_can_share_a_server()
    {
        var added = ApplicationTemplates.Fit(ApplicationFile.Read(Shop).Definition, new Dictionary<string, string> { ["data"] = "store", ["archive"] = "store" },
            new(["cache", "cache-2", "store", "data"], ["cache"], new() { ["store"] = ["shop", "shop_2"], ["data"] = ["other"] }));
        Assert.Null(added.Validate());
        Assert.Equal(["web", "worker", "audit", "cache-3"], added.Services.Select(service => service.Name));
        Assert.Equal([new ResourceSpec("store", "postgresql")], added.Resources);
        Assert.Equal("cache-3", added.Connections.Single(link => link.Variable == "CACHE_HOST").Provider);
        Assert.Equal(["cache-2", "cache-2"], added.Services.SelectMany(service => service.Settings).Select(setting => setting.Password));
        // Two programs that had one database still do. The one that had its own server gets its own database.
        Assert.Equal([("web", "store", "shop_3"), ("worker", "store", "shop_3"), ("audit", "store", "shop_4")],
            added.Connections.Where(link => link.Binding is not null).Select(link => (link.Consumer, link.Provider, link.Binding!.Scope)));
    }

    [Fact]
    public void A_new_name_stays_within_the_limits()
    {
        var name = new string('a', 39) + "-bcdefgh";
        var definition = ApplicationFile.Read(Shop.Replace("archive", name).Replace("name: shop,", "name: " + new string('s', 24) + ",")).Definition;
        var added = ApplicationTemplates.Fit(definition, new Dictionary<string, string> { ["data"] = "store" }, new([name, "store"], [], new() { ["store"] = [new string('s', 24)] }));
        Assert.Null(added.Validate());
        Assert.Equal([new string('a', 39) + "-2", "store"], added.Resources.Select(resource => resource.Name).Order());
    }
}
