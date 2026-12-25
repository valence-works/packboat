using Packboat.ThirdPartyNotices;

namespace Packboat.Tests.Licenses;

public sealed class ThirdPartyNoticesTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("packboat-notices-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    // This is what fails when a pull request adds a package whose license nobody checked.
    [Fact]
    public void Packboat_may_publish_every_package_it_uses()
    {
        var packages = NuGetPackages.Read(Path.Combine(AppContext.BaseDirectory, "Packboat.Tests.deps.json"), NuGetPackages.DefaultFolder);

        Assert.Contains(packages, package => package.Name == "Pulumi.Automation");
        Assert.Contains(packages, package => package.Name == "CShells.AspNetCore");
        Assert.Contains(packages, package => package.Name == "ValenceWorks.Rivetline");
    }

    [Fact]
    public void A_package_without_a_license_file_gets_the_standard_text_and_its_copyright_line()
    {
        Package("Plain", "<license type=\"expression\">MIT</license><copyright>Copyright Someone</copyright>");

        var notices = Notices.Write(Read("Plain"));

        Assert.Contains("Plain 1.0.0\n  Copyright Someone\n  License: MIT. See [1]", notices);
        Assert.Contains("Permission is hereby granted, free of charge", notices);
    }

    [Fact]
    public void A_package_keeps_its_own_license_and_notice()
    {
        Package("Own", "<license type=\"expression\">Apache-2.0</license>", ("LICENSE.txt", "its own license"), ("THIRD-PARTY-NOTICES.TXT", "what it contains"));

        var notices = Notices.Write(Read("Own"));

        Assert.Contains("See [1], [2]", notices);
        Assert.Contains("its own license", notices);
        Assert.Contains("what it contains", notices);
        Assert.DoesNotContain("Apache License", notices);
    }

    [Fact]
    public void A_notice_alone_does_not_replace_the_license()
    {
        Package("Noticed", "<license type=\"expression\">Apache-2.0</license>", ("NOTICE", "made by someone"));

        var notices = Notices.Write(Read("Noticed"));

        Assert.Contains("made by someone", notices);
        Assert.Contains("Apache License", notices);
    }

    [Fact]
    public void A_text_that_packages_share_is_printed_once()
    {
        Package("First", "<license type=\"expression\">MIT</license>", ("LICENSE", "shared text\r\n"));
        Package("Second", "<license type=\"expression\">MIT</license>", ("LICENSE", "shared text\n"));

        var notices = Notices.Write([.. Read("First"), .. Read("Second")]);

        Assert.Equal(2, notices.Split("shared text").Length);
        Assert.Equal(3, notices.Split("See [1]").Length);
    }

    [Theory]
    [InlineData("<license type=\"expression\">GPL-3.0-only</license>")]
    [InlineData("<license type=\"file\">LICENSE</license>")]
    [InlineData("<licenseUrl>https://example.com/license</licenseUrl>")]
    [InlineData("")]
    public void A_license_that_nobody_checked_stops_the_build(string license)
    {
        Package("Unknown", license, ("LICENSE", "You may not distribute this."));

        Assert.Contains("Unknown 1.0.0", Assert.Throws<NoticeException>(() => Read("Unknown")).Message);
    }

    [Fact]
    public void A_package_that_adds_no_files_is_left_out()
    {
        Package("Empty", "<license type=\"expression\">GPL-3.0-only</license>");

        Assert.Empty(Read("Empty", files: "{}"));
    }

    [Fact]
    public void The_web_app_lists_only_what_reaches_the_browser()
    {
        File.WriteAllText(Path.Combine(folder, "package-lock.json"), """
            { "packages": { "": { "name": "web" },
              "node_modules/shipped": { "version": "1.2.3", "license": "MIT" },
              "node_modules/builder": { "version": "1.0.0", "license": "GPL-3.0-only", "dev": true } } }
            """);
        Write(Path.Combine(folder, "node_modules", "shipped", "LICENSE"), "text of shipped");

        var package = Assert.Single(WebPackages.Read(folder));

        Assert.Equal(("shipped", "1.2.3", "text of shipped"), (package.Name, package.Version, Assert.Single(package.Texts)));
    }

    private IReadOnlyList<Component> Read(string name, string files = """{ "lib/a.dll": {} }""")
    {
        var deps = Path.Combine(folder, "app.deps.json");
        File.WriteAllText(deps, $$"""
            { "targets": { "net10.0": { "{{name}}/1.0.0": { "runtime": {{files}} } } }, "libraries": { "{{name}}/1.0.0": { "type": "package" } } }
            """);
        return NuGetPackages.Read(deps, folder);
    }

    private void Package(string name, string metadata, params (string Name, string Text)[] files)
    {
        var package = Path.Combine(folder, name.ToLowerInvariant(), "1.0.0");
        Write(Path.Combine(package, $"{name.ToLowerInvariant()}.nuspec"), $"<package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>{name}</id><authors>Someone</authors>{metadata}</metadata></package>");
        foreach (var file in files) Write(Path.Combine(package, file.Name), file.Text);
    }

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
