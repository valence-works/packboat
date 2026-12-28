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
        foreach (var service in template.Content!.Definition.Services)
        {
            // Without a digest, somebody could change what everybody gets.
            Assert.NotEqual("", service.Image.Digest);
            Assert.All(service.Settings.Where(setting => setting.Value is null), setting => Assert.NotNull(template.Details.Ask.About(service.Name, setting.Name)));
        }
    }
}
