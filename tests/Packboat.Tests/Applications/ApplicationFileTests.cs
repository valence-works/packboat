using Nuplane.Portal;
using Nuplane.Portal.Persistence;

namespace Packboat.Tests.Applications;

public sealed class ApplicationFileTests
{
    private static readonly string Digest = "sha256:" + new string('4', 64);
    private static readonly string Shop = $$"""
        packboat: 1
        name: Webshop
        services:
          web:
            image: ghcr.io/acme/webshop-web:2.3.0@{{Digest}}
            port: 8080
            health: /health
            settings:
              ASPNETCORE_ENVIRONMENT: Production
              Release: 1.10
              Debug: yes
              Note: ""
            connections:
              Services__Api: {to: api, as: http}
          api:
            image: ghcr.io/acme/webshop-api@{{Digest}}
            port: 5000
            path: /v1
            folder: /data
            restart: on-failure
            settings:
              Payments__MerchantId:
            secrets: [Payments__ApiKey]
            database: {server: orders-db, name: orders, prefix: ORDERS_}
        needs:
          orders-db: postgresql

        """.ReplaceLineEndings("\n");
    private const string Staging = """
        packboat: 1
        app: Webshop
        environment: Staging
        services:
          web:
            copies: 2
            settings:
              Note: ""
          api:
            size: {cpu: 1, memory: 2Gi}
            settings:
              Payments__MerchantId: 0042

        """;

    [Fact]
    public void The_file_says_everything_that_a_version_holds()
    {
        var definition = Read(Shop);
        Assert.Null(definition.Validate());
        var (web, api) = (definition.Services[0], definition.Services[1]);
        Assert.Equal(("ghcr.io", "acme/webshop-web", Digest, "2.3.0"), (web.Image.Registry, web.Image.Repository, web.Image.Digest, web.Tag));
        Assert.Equal((8080, "/", "/health", "always"), (web.Port, web.Path, web.Readiness, web.Restart));
        Assert.Equal(["Production", "1.10", "yes", ""], web.Settings.Select(setting => setting.Value));
        Assert.Equal(("/v1", null, "/data", "on-failure", null), (api.Path, api.Readiness, api.Mount, api.Restart, api.Tag));
        Assert.Equal([new("Payments__MerchantId", false), new("Payments__ApiKey", true)], api.Settings);
        Assert.Equal([new("web", "api", "Services__Api", "http", 5000), new("api", "orders-db", "ORDERS_HOST", "host", null, new("ORDERS_", "orders"))], definition.Connections);
        Assert.Equal([new("orders-db", "postgresql")], definition.Resources);
        Assert.Equal(Shop, ApplicationFile.Write(definition));
    }

    [Fact]
    public void Services_can_share_a_password_that_Packboat_makes()
    {
        var file = Shop.Replace("      Services__Api: {to: api, as: http}\n", "      Services__Api: {to: api, as: http}\n    secrets: {QUEUE_PASSWORD: queue}\n")
            .Replace("secrets: [Payments__ApiKey]", "secrets: {Payments__ApiKey: , QUEUE_PASS: queue, SIGNING_KEY: \"null\"}").Replace("needs:", "passwords: [\"null\", queue]\nneeds:");
        var definition = Read(file);
        Assert.Null(definition.Validate());
        Assert.Equal(new("QUEUE_PASSWORD", true, Password: "queue"), definition.Services[0].Settings[^1]);
        Assert.Equal([new("Payments__MerchantId", false), new("Payments__ApiKey", true), new("QUEUE_PASS", true, Password: "queue"), new("SIGNING_KEY", true, Password: "null")], definition.Services[1].Settings);
        Assert.Equal(["Payments__ApiKey"], definition.Services.SelectMany(service => service.Settings).Where(setting => setting.Asked).Select(setting => setting.Name));
        var written = ApplicationFile.Write(definition);
        Assert.Contains("passwords: [queue, \"null\"]", written);
        Assert.Equal(definition.Services[1].Settings, Read(written).Services[1].Settings);
        Assert.Equal(written, ApplicationFile.Write(Read(written)));
    }

    [Theory]
    [InlineData("[queue]", "{API: queue, KEY: other}", "Line 23: There is no password with this name.")]
    [InlineData("[queue]", "{API: Hunter2!}", "Line 23: There is no password with this name.")]
    [InlineData("[queue, spare]", "{API: queue}", "Line 25: No service uses this password.")]
    [InlineData("[Hunter2!]", "{API: queue}", "Line 25: This is no name for a password.")]
    [InlineData("[queue, queue]", "{API: queue}", "Line 25: This name appears twice.")]
    [InlineData("[Queue]", "{API: Queue}", "Line 25: This is no name for a password.")]
    [InlineData("queue", "{API: queue}", "Line 25: Write a list here")]
    public void A_password_that_does_not_work_is_explained(string passwords, string secrets, string message)
    {
        var error = Assert.Throws<ApplicationFileException>(() => ApplicationFile.Read(Shop.Replace("[Payments__ApiKey]", secrets).Replace("needs:", $"passwords: {passwords}\nneeds:")));
        Assert.StartsWith(message, error.Message);
        Assert.DoesNotContain("Hunter2", error.Message);
    }

    private static string Addressed(string address, string settings = "Note: \"\"") => Shop.Replace("    port: 8080", $"    address: {address}\n    port: 8080").Replace("Note: \"\"", settings);

    [Theory]
    [InlineData("Note")]
    [InlineData("\"null\"")]
    public void A_setting_can_get_the_public_address(string name)
    {
        var read = Read(Addressed(name, name + ": \"\""));
        Assert.Equal([name.Trim('"')], read.Services.SelectMany(service => service.Settings).Where(setting => setting.Address).Select(setting => setting.Name));
        Assert.Equal(PortalJson.Encode(read), PortalJson.Encode(Read(ApplicationFile.Write(read))));
        // Somebody's own address stays in the file.
        Assert.Equal("https://shop.example", Read(Addressed("Note", "Note: https://shop.example")).Services[0].Settings.Single(setting => setting.Address).Value);
    }

    [Theory]
    [InlineData("Missing", "Note: \"\"", "Line 6: Add Missing under “settings” of web too")]
    [InlineData("https://shop.example", "Note: \"\"", "Line 6: Write the name of a setting here")]
    [InlineData("KEY", "Note: \"\"\n    secrets: [KEY]", "Line 6: KEY is a secret.")]
    [InlineData("Note", "Note:", "Line 13: Note gets the public address, so it can’t be a secret and needs a default.")]
    [InlineData("[Note]", "Note: \"\"", "Line 6: Write one value here.")]
    public void A_setting_that_cannot_get_the_public_address_is_explained(string address, string settings, string message) =>
        Assert.StartsWith(message, Assert.Throws<ApplicationFileException>(() =>
        {
            if (ApplicationFile.Read(Addressed(address, settings)).Problem() is { } problem) throw problem;
        }).Message);

    [Fact]
    public void Only_one_setting_of_an_http_service_gets_the_public_address()
    {
        var shop = Read(Addressed("Note"));
        var web = shop.Services[0];
        DefinitionProblem? Problem(WorkloadSpec changed) => (shop with { Services = [changed, shop.Services[1]] }).FindProblem();
        Assert.Null(Problem(web));
        Assert.StartsWith("Only an HTTP service gets a public address.", Problem(web with { Path = null, Readiness = null })?.Message);
        Assert.StartsWith("Only one setting of web", Problem(web with { Settings = [.. web.Settings.Select(setting => setting with { Address = true })] })?.Message);
        Assert.Contains("can’t be a secret", Problem(web with { Settings = [new("Note", true, Address: true)] })?.Message);
    }

    [Fact]
    public void A_start_command_keeps_every_part()
    {
        string[] command = ["sh", "-c", "exec server --password \"$PASSWORD\" --name 'a, b'", "null", "", "8080", "--on"];
        var shop = Read(Shop);
        var written = ApplicationFile.Write(shop with { Services = [shop.Services[0] with { Command = command }, shop.Services[1]] });
        Assert.Equal(command, Read(written).Services[0].Command);
        Assert.Null(Read(written).Services[1].Command);
        Assert.Equal(["server", "--port", "80"], Read(Shop.Replace("    port: 8080", "    port: 8080\n    command:\n      - server\n      - --port\n      - 80")).Services[0].Command);
    }

    [Theory]
    [InlineData("server", "Line 6: Write a list here")]
    [InlineData("[]", "Line 6: Check the command of web. Use 1 to 32 parts.")]
    [InlineData("[\"\"]", "Line 6: Check the command of web. Start with")]
    [InlineData("[sh, \"a\\nb\"]", "Line 6: Check the command of web. Write each part on one line")]
    [InlineData("[sh, null]", "Line 6: Put this part of the command in quotes.")]
    [InlineData("[sh, {a: b}]", "Line 6: Write one value here.")]
    public void A_start_command_that_does_not_work_is_explained(string command, string message) =>
        Assert.StartsWith(message, Assert.Throws<ApplicationFileException>(() =>
        {
            if (ApplicationFile.Read(Shop.Replace("    port: 8080", "    command: " + command + "\n    port: 8080")).Problem() is { } problem) throw problem;
        }).Message);

    [Theory]
    [InlineData("plain")]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("~")]
    [InlineData(" padded ")]
    [InlineData("a: b # c")]
    [InlineData("- [x, {y}]")]
    [InlineData("it's \"quoted\" \\ and %d")]
    [InlineData("---")]
    [InlineData("...")]
    [InlineData("*x &y !z @ `")]
    [InlineData("Zoë 🚢 漢字")]
    [InlineData("ends with dots...")]
    [InlineData("0x1F")]
    public void A_value_comes_back_exactly_as_it_was(string value)
    {
        var definition = new ApplicationDefinition("App " + value.Trim() + "x", [new("web", new("docker.io", "library/nginx", Digest), [new("A", false, value)])], [], []);
        var again = Read(ApplicationFile.Write(definition));
        Assert.Equal(value, again.Services[0].Settings[0].Value);
        Assert.Equal(definition.Name, again.Name);
        var settings = new ApplicationSettings([new("web", "A", value)]);
        Assert.Equal(settings.Values, ApplicationFile.ReadSettings(ApplicationFile.WriteSettings(definition, "Production", settings), definition, "Production", ApplicationSettings.Empty).Values);
        var last = "A".PadRight(3, 'x') + value.Trim();
        Assert.Equal(last, Read(ApplicationFile.Write(definition with { Services = [definition.Services[0] with { Settings = [new("A", false, last)] }] })).Services[0].Settings[0].Value);
    }

    [Theory]
    [InlineData("x...")]
    [InlineData("...")]
    [InlineData("x:")]
    [InlineData("x: ")]
    [InlineData("")]
    public void The_last_line_of_the_file_is_kept(string value)
    {
        var definition = new ApplicationDefinition("App", [new("web", new("docker.io", "library/nginx", Digest), [new("A", false, value)], Restart: "always")], [], []);
        Assert.Equal(value, Read(ApplicationFile.Write(definition)).Services[0].Settings[0].Value);
    }

    [Fact]
    public void A_long_value_stays_on_one_line()
    {
        var value = string.Join(' ', Enumerable.Repeat("word", 400));
        var text = ApplicationFile.Write(new("App", [new("web", new("docker.io", "library/nginx", Digest), [new("A", false, value)])], [], []));
        Assert.Contains("A: " + value + "\n", text);
    }

    [Theory]
    [InlineData("into: {url: DATABASE_URL}", "DATABASE_URL")]
    [InlineData("into: {host: DB_ADDR, name: DB_DATABASE, user: DB_USER, password: DB_PASSWORD}", "DB_ADDR")]
    [InlineData("into: {user: DB_USER}, connection: ConnectionStrings__Orders", "DB_USER")]
    [InlineData("into: {user: DB_USER}, connection: \"null\"", "DB_USER")]
    public void A_program_can_name_its_own_database_settings(string names, string variable)
    {
        var text = Shop.Replace("prefix: ORDERS_", names);
        var definition = Read(text);
        Assert.Null(definition.Validate());
        Assert.Equal(variable, definition.Connections.Single(link => link.Binding is not null).Variable);
        Assert.Contains($"{{server: orders-db, name: orders, {names}}}", ApplicationFile.Write(definition));
    }

    [Theory]
    [InlineData("into: {host: DB_HOST, name: DB_NAME}", "can’t sign in without a password")]
    [InlineData("into: {host: DB, password: DB}", "already has a setting DB.")]
    [InlineData("into: {password: Payments__ApiKey}", "already has a setting Payments__ApiKey.")]
    public void Names_that_do_not_work_are_explained(string names, string message) =>
        Assert.Contains(message, Read(Shop.Replace("prefix: ORDERS_", names)).Validate());

    [Theory]
    [InlineData("nginx", "docker.io", "library/nginx", "latest", "")]
    [InlineData("nginx:1.29", "docker.io", "library/nginx", "1.29", "")]
    [InlineData("acme/shop:v2", "docker.io", "acme/shop", "v2", "")]
    [InlineData("127.0.0.1:5000/acme/shop:v2", "127.0.0.1:5000", "acme/shop", "v2", "")]
    [InlineData("ghcr.io/acme/shop@DIGEST", "ghcr.io", "acme/shop", null, "DIGEST")]
    public void An_image_can_be_written_the_short_way(string text, string registry, string repository, string? tag, string digest)
    {
        var service = Read($"packboat: 1\nname: App\nservices:\n  web:\n    image: {text.Replace("DIGEST", Digest)}\n").Services[0];
        Assert.Equal((new(registry, repository, digest.Replace("DIGEST", Digest)), tag), (service.Image, service.Tag));
    }

    [Theory]
    [InlineData("packboat: 1", "packboat: 2", "Line 1: This Packboat reads")]
    [InlineData("    port: 5000", "    prot: 5000", "Line 17: Packboat doesn’t know “prot” here.")]
    [InlineData("needs:", "public: web\nneeds:", "Line 25: Packboat doesn’t know “public” here.")]
    [InlineData("    port: 8080", "    port: 80800", "Line 6: Use a port from 1 to 65535.")]
    [InlineData("    port: 8080", "    port: 8_080", "Line 6: Use a whole number.")]
    [InlineData("      Release: 1.10", "      Release: 1.10\n      Release: 1.11", "Line 11: This name appears twice.")]
    [InlineData("      Release: 1.10", "      Release: null", "Line 10: Write nothing after Release")]
    [InlineData("      Release: 1.10", "      Release: [1]", "Line 10: Write one value here.")]
    [InlineData("      Release: 1.10", "      Release: &a 1.10", "Line 10: Packboat doesn’t support &")]
    [InlineData("      Release: 1.10", "      Release: !!int 1", "Line 10: Packboat doesn’t support !")]
    [InlineData("      Release: 1.10", "      Rel ease: 1.10", "Line 10: “Rel ease” can’t be the name of a setting.")]
    [InlineData("      Release: 1.10", "     Release: 1.10", "Line 10: This isn’t valid YAML.")]
    [InlineData("to: api, as: http", "to: mail, as: http", "Line 14: There is no other service named mail.")]
    [InlineData("to: api, as: http", "to: api, as: ftp", "Line 14: “ftp” isn’t possible here.")]
    [InlineData("to: api, as: http", "to: api", "Line 14: Add “as” here.")]
    [InlineData("server: orders-db", "server: orders", "Line 24: Add orders under “needs”")]
    [InlineData(", prefix: ORDERS_", "", "Line 24: Add “prefix” for settings such as DB_HOST, or “into”")]
    [InlineData("prefix: ORDERS_", "prefix: ORDERS_, into: {url: DATABASE_URL}", "Line 24: Use “prefix” or “into”, not both.")]
    [InlineData("prefix: ORDERS_", "into: {}", "Line 24: Name at least one setting")]
    [InlineData("prefix: ORDERS_", "into: {port: DB_PORT}", "Line 24: Packboat doesn’t know “port” here.")]
    [InlineData("prefix: ORDERS_", "into: {url: a b}", "Line 24: “a b” can’t be the name of a setting.")]
    [InlineData("orders-db: postgresql", "orders-db: oracle", "Line 26: Packboat doesn’t know “oracle”.")]
    [InlineData("restart: on-failure", "restart: sometimes", "Line 20: “sometimes” isn’t possible here.")]
    [InlineData("    port: 8080\n", "", "Line 6: Add the port of web")]
    [InlineData("  api:\n", "  API:\n", "Line 15: Use lowercase letters")]
    [InlineData("[Payments__ApiKey]", "[Payments__ApiKey", "Line 23: This isn’t valid YAML.")]
    [InlineData("prefix: ORDERS_}", "prefix: ORDERS_", "Line 24: This isn’t valid YAML.")]
    [InlineData("prefix: ORDERS_", "prefix: ", "Line 24: Fill in a value here.")]
    [InlineData("prefix: ORDERS_", "prefix: ORDERS_, connection: a b", "Line 24: “a b” can’t be the name of a setting.")]
    [InlineData("Release: 1.10", "Release: \"\\Uffffffff\"", "Line 10: This isn’t valid YAML.")]
    [InlineData("Release: 1.10", "Release: !<> 1", "Line 10: This isn’t valid YAML.")]
    [InlineData("health: /health", "health: ~", "Line 7: Fill in a value here.")]
    public void A_mistake_is_refused_with_its_line(string before, string after, string message)
    {
        Assert.Contains(before, Shop);
        Assert.StartsWith(message, Assert.Throws<ApplicationFileException>(() => ApplicationFile.Read(Shop.Replace(before, after))).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# only a comment")]
    [InlineData("just text")]
    [InlineData("- 1")]
    [InlineData("packboat: 1\n---\npackboat: 1")]
    [InlineData("packboat: 1\nname: App\nservices:")]
    [InlineData("\"")]
    public void Something_else_than_an_application_is_refused(string text) => Assert.Throws<ApplicationFileException>(() => ApplicationFile.Read(text));

    [Fact]
    public void Too_many_services_are_refused_before_any_registry_is_asked()
    {
        var services = string.Concat(Enumerable.Range(0, 9_000).Select(index => $"  s{index}: {{image: nginx}}\n"));
        Assert.Contains("up to 32", Assert.Throws<ApplicationFileException>(() => ApplicationFile.Read("packboat: 1\nname: App\nservices:\n" + services)).Message);
    }

    [Fact]
    public void Names_and_settings_that_look_like_nothing_come_back()
    {
        var definition = Read(Shop);
        var (web, api) = (definition.Services[0], definition.Services[1]);
        definition = definition with { Services = [web with { User = "null" }, api with { Settings = [new("null", true)] }],
            Connections = [definition.Connections[0], new("api", "orders-db", "HOST", "host", null, new("", "orders", "ConnectionStrings__Orders"))] };
        Assert.Null(definition.Validate());
        var again = Read(ApplicationFile.Write(definition));
        Assert.Equal(definition.Connections, again.Connections);
        Assert.Equal(("null", "null"), (again.Services[0].User, again.Services[1].Settings.Single().Name));
    }

    [Fact]
    public void The_examples_in_the_documentation_work()
    {
        var examples = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "application-file.md")).ReplaceLineEndings("\n").Split("```yaml\n")[1..].Select(part => part.Split("```")[0]).ToArray();
        var definition = Read(examples[0]);
        definition = definition with { Services = [.. definition.Services.Select(service => service with { Image = service.Image with { Digest = Digest } })] };
        Assert.Null(definition.Validate());
        Assert.All(examples[1..^1], example => Assert.Null(ApplicationFile.Read(example).Problem()));
        var template = ApplicationFile.Read(examples[^2]);
        Assert.NotNull(template.Template!.Ask.About("web", "AdminPassword"));
        Assert.Null(ApplicationFile.ReadSettings(examples[^1], definition, "Production", ApplicationSettings.Empty).Validate(definition, ApplicationSettings.Empty));
    }

    // Loading YAML is recursive. Without a limit this would end the whole portal.
    [Theory]
    [InlineData("[")]
    [InlineData("- ")]
    [InlineData("{a: ")]
    public void A_deeply_nested_file_is_refused(string part) =>
        Assert.Contains("nested too deeply", Assert.Throws<ApplicationFileException>(() => ApplicationFile.Read(string.Concat(Enumerable.Repeat(part, 60_000)))).Message);

    [Fact]
    public void An_environment_has_a_file_of_its_own()
    {
        var definition = Read(Shop);
        var settings = ReadSettings(Staging);
        Assert.Null(settings.Validate(definition, ApplicationSettings.Empty));
        Assert.Equal([new("web", "Note", ""), new("api", "Payments__MerchantId", "0042")], settings.Values);
        Assert.Equal([new("web", 2), new("api", null, new(1, 2))], settings.Scales);
        Assert.Equal(Staging, ApplicationFile.WriteSettings(definition, "Staging", settings));
        var nothing = ApplicationFile.WriteSettings(definition, "Staging", ApplicationSettings.Empty);
        Assert.Empty(ReadSettings(nothing).Values);
    }

    [Theory]
    [InlineData("environment: Staging", "environment: Production", "Line 3: This file is for Production, not for Staging.")]
    [InlineData("app: Webshop", "app: Other", "Line 2: This file is for Other")]
    [InlineData("  web:", "  www:", "Line 5: This application has no service named www.")]
    [InlineData("      Note:", "      Noot:", "Line 8: web has no setting named Noot.")]
    [InlineData("Payments__MerchantId: 0042", "Payments__ApiKey: leak", "Line 12: Payments__ApiKey is a secret.")]
    [InlineData("Payments__MerchantId: 0042", "Payments__MerchantId:", "Line 12: Give Payments__MerchantId a value")]
    [InlineData("copies: 2", "image: nginx", "Line 6: Packboat doesn’t know “image” here.")]
    [InlineData("copies: 2", "copies: two", "Line 6: Use a whole number.")]
    [InlineData("memory: 2Gi", "memory: 2", "Line 10: Write the size as")]
    public void An_environment_cannot_change_the_application(string before, string after, string message)
    {
        Assert.Contains(before, Staging);
        Assert.StartsWith(message, Assert.Throws<ApplicationFileException>(() => ReadSettings(Staging.Replace(before, after))).Message);
    }

    [Fact]
    public void An_environment_keeps_names_that_the_newest_version_dropped()
    {
        var definition = Read(Shop);
        var old = new ApplicationSettings([new("gone", "REGION", "eu"), new("web", "OLD", "x")], [new("gone", 2)]);
        var again = ApplicationFile.ReadSettings(ApplicationFile.WriteSettings(definition, "Staging", old), definition, "Staging", old);
        Assert.Equal(old.Values.OrderBy(value => value.Name), again.Values.OrderBy(value => value.Name));
        Assert.Null(again.Validate(definition, old));
    }

    [Fact]
    public void A_value_that_became_a_secret_is_not_in_the_file()
    {
        var old = new ApplicationSettings([new("api", "Payments__ApiKey", "hunter2")]);
        var text = ApplicationFile.WriteSettings(Read(Shop), "Staging", old);
        Assert.DoesNotContain("hunter2", text);
        Assert.Empty(ApplicationFile.ReadSettings(text, Read(Shop), "Staging", old).Values);
    }

    private static ApplicationDefinition Read(string text) => ApplicationFile.Read(text).Definition;
    private static ApplicationSettings ReadSettings(string text) => ApplicationFile.ReadSettings(text, Read(Shop), "Staging", ApplicationSettings.Empty);
}
