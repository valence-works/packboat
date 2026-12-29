using System.Globalization;
using Nuplane.Portal.Persistence;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace Nuplane.Portal;

/// <summary>Something in the file is wrong. The message says what to change and starts with the line, if there is one.</summary>
internal sealed class ApplicationFileException(string message, long? line = null) : Exception(line is null ? message : $"Line {line}: {message}")
{
    /// <summary>The message without its line, for somebody who doesn't see the file.</summary>
    public string Reason => message;
    /// <summary>What the API answers. The file itself can be fine while a registry isn't.</summary>
    public Refusal Refusal => new(Status, Code, Message);
    public int Status { get; init; } = StatusCodes.Status400BadRequest;
    public string Code { get; init; } = "invalid-file";
}

/// <param name="Definition">An image without a digest has an empty one. Packboat still has to look it up.</param>
/// <param name="Lines">Where each service and each part of it is, for an error that only shows up later. Empty when there is no file.</param>
/// <param name="Template">What the file says about itself as a template, if it does.</param>
internal sealed record ReadApplication(ApplicationDefinition Definition, IReadOnlyDictionary<string, long> Lines, TemplateDetails? Template = null)
{
    private static readonly string AnyDigest = "sha256:" + new string('0', 64);

    /// <summary>Everything that is wrong without asking a registry, so before that costs time.</summary>
    public ApplicationFileException? Problem() => Explain((Definition with
    {
        Services = [.. Definition.Services.Select(service => service.Image.Digest.Length > 0 ? service : service with { Image = service.Image with { Digest = AnyDigest } })]
    }).FindProblem());

    /// <summary>A database that a known image can't use. An application from before this check can still have one, so it isn't a mistake in the file.</summary>
    public ApplicationFileException? UnusableDatabase() => Explain(KnownImages.FindProblem(Definition));

    private ApplicationFileException? Explain(DefinitionProblem? problem) => problem is null ? null : new(problem.Message, LineOf(problem.Member, problem.Part));

    public long? LineOf(string? member, string? part = null) => member is null ? null
        : part is not null && Lines.TryGetValue(Key(member, part), out var exact) ? exact : Lines.TryGetValue(member, out var line) ? line : null;
    internal static string Key(string member, string part) => $"{member}/{part}";
}

/// <summary>What makes an application file a template: a few words for people, and what to ask them.</summary>
/// <param name="Ask">What to ask for a setting without a default, or what to tell about a secret, by service and then by name.</param>
internal sealed record TemplateDetails(string? Summary, string? Category, string? Website, Dictionary<string, Dictionary<string, string>> Ask);

/// <summary>
/// The YAML of an application, and the smaller one of its values in an environment. Both are another way to write what Packboat
/// already stores, so reading what was written gives the same back. Nothing is ignored: an unknown name is an error.
/// </summary>
internal static class ApplicationFile
{
    public const int MaxLength = 256_000;
    private const string Format = "1", Always = "always";
    private static readonly string[] Formats = ["host", "port", "host-port", "http", "https", "tcp"], Restarts = [Always, "on-failure", "never"];

    public static string Write(ApplicationDefinition definition, TemplateDetails? template = null)
    {
        var file = new YamlMappingNode { { "packboat", Format }, { "name", Text(definition.Name) } };
        if (template is not null) Describe(Add(file, "template"), template);
        var services = Add(file, "services");
        foreach (var service in definition.Services)
        {
            var node = Add(services, service.Name);
            node.Add("image", Image(service));
            if (service.Port is { } port) node.Add("port", Number(port));
            // A health check already says that a service speaks HTTP.
            if (service.Path is { } path && (path != "/" || service.Readiness is null)) node.Add("path", Text(path));
            if (service.Readiness is { } health) node.Add("health", Text(health));
            if (service.Settings.FirstOrDefault(setting => setting.Address) is { } address) node.Add("address", Text(address.Name));
            if (service.Mount is { } folder) node.Add("folder", Text(folder));
            if (service.User is { } user) node.Add("user", Text(user));
            if (service.Command is { } command) node.Add("command", new YamlSequenceNode(command.Select(Text)) { Style = SequenceStyle.Flow });
            if (service.Restart != Always) node.Add("restart", service.Restart);
            if (service.Settings.Any(setting => !setting.Secret))
            {
                var settings = Add(node, "settings");
                foreach (var setting in service.Settings.Where(setting => !setting.Secret))
                    settings.Add(setting.Name, setting.Value is { } value ? Text(value) : new YamlScalarNode((string?)null));
            }
            var secrets = service.Settings.Where(setting => setting.Secret).ToArray();
            if (secrets.Any(setting => setting.Password is not null))
            {
                var rows = Add(node, "secrets");
                foreach (var secret in secrets) rows.Add(secret.Name, secret.Password is { } password ? Text(password) : new YamlScalarNode((string?)null));
            }
            else if (secrets.Length > 0) node.Add("secrets", new YamlSequenceNode(secrets.Select(setting => Text(setting.Name))) { Style = SequenceStyle.Flow });
            var links = definition.Connections.Where(link => link.Consumer == service.Name).ToArray();
            if (links.Any(link => link.Binding is null))
            {
                var connections = Add(node, "connections");
                foreach (var link in links.Where(link => link.Binding is null))
                {
                    var to = Flow(("to", link.Provider), ("as", link.Format));
                    if (link.Port is { } target && (link.Format == "host" || target != PortOf(definition, link.Provider))) to.Add("port", Number(target));
                    connections.Add(link.Variable, to);
                }
            }
            if (links.FirstOrDefault(link => link.Binding is not null) is { Binding: { } binding } database)
            {
                var stored = Flow(("server", database.Provider), ("name", binding.Scope));
                if (binding.Into is { } into) stored.Add("into", Flow([.. Names(into)]));
                else stored.Add("prefix", Text(binding.Prefix));
                if (binding.ConnectionString is { } whole) stored.Add("connection", Text(whole));
                node.Add("database", stored);
            }
        }
        var passwords = definition.Services.SelectMany(service => service.Settings).Select(setting => setting.Password).OfType<string>().Distinct().ToArray();
        if (passwords.Length > 0) file.Add("passwords", new YamlSequenceNode(passwords.Select(Text)) { Style = SequenceStyle.Flow });
        if (definition.Resources.Length > 0)
        {
            var needs = Add(file, "needs");
            foreach (var resource in definition.Resources) needs.Add(resource.Name, resource.Kind);
        }
        return Save(file);
    }

    private static void Describe(YamlMappingNode node, TemplateDetails template)
    {
        if (template.Summary is { } summary) node.Add("summary", Text(summary));
        if (template.Category is { } category) node.Add("category", Text(category));
        if (template.Website is { } website) node.Add("website", Text(website));
        if (template.Ask.All(service => service.Value.Count == 0)) return;
        var ask = Add(node, "ask");
        foreach (var (service, settings) in template.Ask.Where(service => service.Value.Count > 0))
        {
            var rows = Add(ask, service);
            foreach (var (name, about) in settings) rows.Add(name, Text(about));
        }
    }

    /// <summary>Checks the shape. <see cref="ReadApplication.Problem"/> has the last word.</summary>
    public static ReadApplication Read(string? text)
    {
        var file = Open(text, "name", "template", "services", "passwords", "needs");
        var name = file.Required("name").Value();
        var needs = file.Optional("needs")?.Map().All().Select(need => (need.Key, Kind: need.Value.Value(), need.Line)).ToArray() ?? [];
        var lines = new Dictionary<string, long>();
        foreach (var need in needs)
        {
            lines[need.Key] = need.Line;
            if (DatabaseProviders.Find(need.Kind) is null)
                throw new ApplicationFileException($"Packboat doesn’t know “{need.Kind}”. Use {string.Join(" or ", DatabaseProviders.All.Select(kind => kind.Id))}.", need.Line);
        }
        var passwords = file.Optional("passwords")?.List().Select(password => (Name: password.Value(), password.Line)).ToArray() ?? [];
        foreach (var (password, index) in passwords.Select((password, index) => (password, index)))
        {
            if (!ContainerSettings.ValidService(password.Name)) throw new ApplicationFileException("This is no name for a password. Use up to 48 lowercase letters, digits and hyphens, and start with a letter. Never write a password in this file.", password.Line);
            if (passwords.Take(index).Any(other => other.Name == password.Name)) throw new ApplicationFileException("This name appears twice.", password.Line);
        }
        var rows = file.Required("services").Map().All().ToArray();
        // Everything after this costs time for each service, and later a call to its registry.
        if (rows.Length + needs.Length > ContainerApplication.MaxMembers)
            throw new ApplicationFileException($"An application can have up to {ContainerApplication.MaxMembers} services and databases.");
        var services = new List<WorkloadSpec>();
        var connections = new List<(Section Service, string Consumer)>();
        foreach (var row in rows)
        {
            if (!ContainerSettings.ValidService(row.Key)) throw new ApplicationFileException($"Use lowercase letters, digits and hyphens in the name “{row.Key}”.", row.Line);
            var node = row.Value.Map("image", "port", "path", "health", "address", "folder", "user", "command", "restart", "settings", "secrets", "connections", "database");
            var image = node.Required("image");
            lines[row.Key] = row.Line;
            foreach (var part in node.All()) lines[ReadApplication.Key(row.Key, part.Key)] = part.Line;
            // A name that appears twice is the mistake where it appears last.
            foreach (var part in (node.Optional("settings")?.Rows() ?? []).Concat(node.Optional("connections")?.Rows() ?? []))
                lines[ReadApplication.Key(row.Key, DefinitionProblem.Setting(part.Key))] = part.Line;
            var (identity, tag) = Image(image);
            var port = node.Optional("port") is { } number ? Port(number) : (int?)null;
            var (path, health) = (node.Optional("path"), node.Optional("health"));
            if (port is null && (path ?? health) is { } http) throw new ApplicationFileException($"Add the port of {row.Key}, so Packboat can reach this path.", http.Line);
            var settings = node.Optional("settings")?.Map().All().Select(setting => Setting(setting)).ToArray() ?? [];
            var secrets = node.Optional("secrets") is { } hidden ? Secrets(hidden, passwords.Select(password => password.Name)).ToArray() : [];
            if (node.Optional("address") is { } address)
            {
                var index = Array.FindIndex(settings, setting => setting.Name == address.Value());
                if (!ContainerSettings.ValidKey(address.Value())) throw new ApplicationFileException("Write the name of a setting here, not the address itself.", address.Line);
                if (secrets.Any(secret => secret.Setting.Name == address.Value())) throw new ApplicationFileException($"{address.Value()} is a secret. Put it under “settings” to let it get the public address.", address.Line);
                if (index < 0) throw new ApplicationFileException($"Add {address.Value()} under “settings” of {row.Key} too, with \"\" as its value.", address.Line);
                settings[index] = settings[index] with { Address = true };
            }
            foreach (var (secret, line) in secrets) lines[ReadApplication.Key(row.Key, DefinitionProblem.Setting(secret.Name))] = line;
            services.Add(new(row.Key, identity, [.. settings, .. secrets.Select(secret => secret.Setting)], port, path?.Value() ?? (health is null ? null : "/"), health?.Value(),
                node.Optional("folder")?.Value(), node.Optional("user")?.Value(), node.Optional("restart")?.OneOf(Restarts) ?? Always, tag,
                node.Optional("command")?.List().Select(Part).ToArray()));
            connections.Add((node, row.Key));
        }
        if (passwords.FirstOrDefault(password => services.All(service => service.Settings.All(setting => setting.Password != password.Name))) is { Name: not null } spare)
            throw new ApplicationFileException("No service uses this password. Give it to a setting under “secrets”, or remove it here.", spare.Line);
        var servers = needs.Select(need => need.Key).ToHashSet();
        var links = connections.SelectMany(row => Links(row.Service, row.Consumer, services, servers)).ToArray();
        return new(new(name, [.. services], [.. needs.Select(need => new ResourceSpec(need.Key, need.Kind))], links), lines, file.Optional("template") is { } template ? Details(template, services) : null);
    }

    /// <summary>A list of names, or names with the password of Packboat that each gets. Without one, somebody supplies the value.</summary>
    private static IEnumerable<(SettingSpec Setting, long Line)> Secrets(Field field, IEnumerable<string> passwords)
    {
        if (field.IsList) return field.List().Select(secret => (new SettingSpec(Key(secret.Value(), secret.Line), true), secret.Line));
        return field.Rows().Select(row => row.Value.Scalar(out var plain) is { Length: 0 } && plain ? (new SettingSpec(Key(row.Key, row.Line), true), row.Line)
            : passwords.Contains(row.Value.Value()) ? (new SettingSpec(Key(row.Key, row.Line), true, Password: row.Value.Value()), row.Line)
            : throw new ApplicationFileException("There is no password with this name. List it under “passwords” to let Packboat make it. Never write a password in this file.", row.Line));
    }

    public const int MaxAbout = 300;
    private static TemplateDetails Details(Field field, List<WorkloadSpec> services)
    {
        var node = field.Map("summary", "category", "website", "ask");
        var ask = new Dictionary<string, Dictionary<string, string>>();
        foreach (var row in node.Optional("ask")?.Rows() ?? [])
        {
            var service = services.Find(service => service.Name == row.Key) ?? throw new ApplicationFileException($"There is no service named {row.Key}.", row.Line);
            var about = ask[row.Key] = [];
            var settings = service.Settings.ToLookup(setting => setting.Name);
            foreach (var setting in row.Value.Rows())
            {
                var known = settings[setting.Key].FirstOrDefault() ??
                    throw new ApplicationFileException($"{row.Key} has no setting or secret named {setting.Key}.", setting.Line);
                if (known.Password is not null) throw new ApplicationFileException($"Packboat makes the password for {setting.Key}, so it doesn’t ask for it. Remove this line.", setting.Line);
                if (known.Value is not null) throw new ApplicationFileException($"{setting.Key} has a default, so Packboat doesn’t ask for it. Remove the default or this line.", setting.Line);
                about[setting.Key] = Sentence(setting.Value, MaxAbout);
            }
        }
        var website = node.Optional("website");
        if (website is { } link && !IsWebsite(link.Value())) throw new ApplicationFileException("Write a complete address that starts with https://.", link.Line);
        return new(node.Optional("summary") is { } summary ? Sentence(summary, 200) : null, node.Optional("category") is { } category ? Sentence(category, 40) : null, website?.Value(), ask);
    }

    // People click on it, so it can't be anything else than a website.
    private static bool IsWebsite(string text) => text.Length <= 300 && Uri.TryCreate(text, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps && address.UserInfo.Length == 0;

    private static string Sentence(Field field, int length) => field.Value() is var text && text.Length <= length && !text.Any(char.IsControl) ? text :
        throw new ApplicationFileException($"Use up to {length} characters on one line.", field.Line);

    public static string WriteSettings(ApplicationDefinition definition, string environment, ApplicationSettings settings)
    {
        var file = new YamlMappingNode { { "packboat", Format }, { "app", Text(definition.Name) }, { "environment", Text(environment) } };
        var names = settings.Scales.Select(scale => scale.Service).Concat(settings.Values.Where(value => !IsSecret(definition, value)).Select(value => value.Service)).ToHashSet();
        if (names.Count == 0) return Save(file);
        var services = Add(file, "services");
        // The order of the application, and then services that only an earlier version has.
        foreach (var service in definition.Services.Select(service => service.Name).Where(names.Contains).Concat(names.Where(name => definition.Services.All(service => service.Name != name))))
        {
            var node = Add(services, service);
            if (settings.Scales.FirstOrDefault(scale => scale.Service == service) is { } scale)
            {
                if (scale.Copies is { } copies) node.Add("copies", Number(copies));
                if (scale.Size is { } size) node.Add("size", Flow(("cpu", Number(size.Cpu)), ("memory", Number(size.Memory) + Gigabytes)));
            }
            // An earlier version may have had this as an ordinary setting. Its value is a secret now.
            var values = settings.Values.Where(value => value.Service == service && !IsSecret(definition, value)).ToArray();
            if (values.Length == 0) continue;
            var rows = Add(node, "settings");
            foreach (var value in values) rows.Add(value.Name, Text(value.Value));
        }
        return Save(file);
    }

    private static bool IsSecret(ApplicationDefinition definition, SettingValue value) => definition.Services.Any(service =>
        service.Name == value.Service && service.Settings.Any(setting => setting.Secret && setting.Name == value.Name));

    /// <param name="previous">What this environment has now. It may keep names that the newest version dropped.</param>
    /// <param name="names">The short names of the application and the environment, which a program may write instead of the titles.</param>
    public static ApplicationSettings ReadSettings(string? text, ApplicationDefinition definition, string environment, ApplicationSettings previous,
        (string Application, string Environment)? names = null)
    {
        var file = Open(text, "app", "environment", "services");
        // Values of Staging in Production would be an expensive mistake, so the file has to say where it belongs.
        Expect(file.Required("app"), definition.Name, names?.Application);
        Expect(file.Required("environment"), environment, names?.Environment);
        var services = file.Optional("services")?.Map().All().ToArray() ?? [];
        var values = new List<SettingValue>();
        var scales = new List<ServiceScale>();
        foreach (var row in services)
        {
            var service = definition.Services.FirstOrDefault(service => service.Name == row.Key);
            if (service is null && previous.Values.All(value => value.Service != row.Key) && previous.Scales.All(scale => scale.Service != row.Key))
                throw new ApplicationFileException($"This application has no service named {row.Key}.", row.Line);
            var node = row.Value.Map("copies", "size", "settings");
            var copies = node.Optional("copies") is { } count ? Whole(count) : (int?)null;
            var size = node.Optional("size") is { } chosen ? Size(chosen) : null;
            if (copies is not null || size is not null) scales.Add(new(row.Key, copies, size));
            foreach (var setting in node.Optional("settings")?.Map().All() ?? [])
            {
                var known = service?.Settings.FirstOrDefault(known => known.Name == setting.Key);
                if (known?.Password is not null) throw new ApplicationFileException($"Packboat makes the password for {setting.Key}. Leave it out.", setting.Line);
                if (known?.Secret == true) throw new ApplicationFileException($"{setting.Key} is a secret. Leave it out and supply it when you deploy.", setting.Line);
                if (known is null && previous.Values.All(value => (value.Service, value.Name) != (row.Key, setting.Key)))
                    throw new ApplicationFileException($"{row.Key} has no setting named {setting.Key}. Add it to the application first.", setting.Line);
                values.Add(new(row.Key, setting.Key, Setting(setting).Value ??
                    throw new ApplicationFileException($"Give {setting.Key} a value, or remove the line to use the default. Write \"\" for empty text.", setting.Line)));
            }
        }
        return new([.. values], [.. scales]);
    }

    private static IEnumerable<LinkSpec> Links(Section service, string consumer, List<WorkloadSpec> services, HashSet<string> needs)
    {
        var links = new List<LinkSpec>();
        foreach (var row in service.Optional("connections")?.Map().All() ?? [])
        {
            var node = row.Value.Map("to", "as", "port");
            var to = node.Required("to");
            var provider = services.Find(other => other.Name == to.Value() && other.Name != consumer) ??
                throw new ApplicationFileException($"There is no other service named {to.Value()}.", to.Line);
            var format = node.Required("as").OneOf(Formats);
            var port = node.Optional("port") is { } number ? Port(number) : format == "host" ? (int?)null : provider.Port ??
                throw new ApplicationFileException($"Add a port, because {provider.Name} doesn’t name one.", row.Line);
            links.Add(new(consumer, provider.Name, Key(row.Key, row.Line), format, port));
        }
        if (service.Optional("database") is { } database)
        {
            var node = database.Map("server", "name", "prefix", "into", "connection");
            var server = node.Required("server");
            if (!needs.Contains(server.Value())) throw new ApplicationFileException($"Add {server.Value()} under “needs” with its kind, such as {DatabaseProviders.Postgres.Id}.", server.Line);
            var name = node.Required("name");
            if (!ResourceBinding.ValidScope(name.Value())) throw new ApplicationFileException("Use up to 24 lowercase letters, digits and underscores for the database name.", name.Line);
            var into = node.Optional("into") is { } own ? Into(own) : null;
            if (into is not null && node.Optional("prefix") is { } both) throw new ApplicationFileException("Use “prefix” or “into”, not both.", both.Line);
            if (into is null && node.Optional("prefix") is null) throw new ApplicationFileException("Add “prefix” for settings such as DB_HOST, or “into” with the names that the program reads.", database.Line);
            // Without a prefix the settings are called HOST, DATABASE, USER and PASSWORD. The file has to say so with "".
            var prefix = node.Optional("prefix") is not { } before || before.Scalar(out var plain) is { Length: 0 } && !plain ? "" : before.Value();
            var binding = new DatabaseIntent(prefix, name.Value(), node.Optional("connection") is { } whole ? Key(whole.Value(), whole.Line) : null, into);
            links.Add(new(consumer, server.Value(), binding.Names.First, "host", null, binding));
        }
        return links;
    }

    private static DatabaseNames Into(Field field)
    {
        var node = field.Map("host", "name", "user", "password", "url");
        string? Name(string part) => node.Optional(part) is { } setting ? Key(setting.Value(), setting.Line) : null;
        var into = new DatabaseNames(Name("host"), Name("name"), Name("user"), Name("password"), Name("url"));
        return into.All.Length > 0 ? into : throw new ApplicationFileException("Name at least one setting: host, name, user, password or url.", field.Line);
    }

    private static IEnumerable<(string, string)> Names(DatabaseNames into)
    {
        (string, string?)[] parts = [("host", into.Host), ("name", into.Name), ("user", into.User), ("password", into.Password), ("url", into.Url)];
        foreach (var (part, setting) in parts) if (setting is not null) yield return (part, setting);
    }

    /// <summary>Writes an image as people do. In a template it can be without a digest.</summary>
    public static string Image(WorkloadSpec service) => $"{service.Image.Registry}/{service.Image.Repository}{(service.Tag is null ? "" : ":" + service.Tag)}{(service.Image.Digest.Length > 0 ? "@" + service.Image.Digest : "")}";

    private static (ImageIdentity Image, string? Tag) Image(Field field) => Image(field.Value(), field.Line);

    /// <summary>Reads an image as people write it, such as nginx:1 or ghcr.io/acme/web@sha256:….</summary>
    public static (ImageIdentity Image, string? Tag) Image(string text, long? line = null)
    {
        var (rest, digest) = text.Split('@') is [var before, var after] ? (before, after) : (text, "");
        var slash = rest.IndexOf('/');
        var host = slash < 0 ? "" : rest[..slash];
        var registry = host.Contains('.') || host.Contains(':') || host == "localhost" ? host : "docker.io";
        var repository = registry == host ? rest[(slash + 1)..] : rest;
        var (path, tag) = repository.IndexOf(':') is var colon and >= 0 ? (repository[..colon], repository[(colon + 1)..]) : (repository, null);
        if (registry == "docker.io" && !path.Contains('/')) path = "library/" + path;
        if (!WorkspaceAddresses.IsRepository(path) || tag is not null && !OciSources.IsTag(tag) || digest.Length > 0 && !ContainerRegistryReleases.IsDigest(digest) || text.EndsWith('@'))
            throw new ApplicationFileException("Write an image as registry/name:tag, with or without @sha256:….", line);
        return (new(registry, path, digest), tag ?? (digest.Length > 0 ? null : "latest"));
    }

    private static SettingSpec Setting(Row row)
    {
        var value = row.Value.Scalar(out var plain);
        // Other tools read these as "nothing", so writing one is probably a mistake. Quotes make it text.
        if (plain && IsNothing(value))
            throw new ApplicationFileException($"Write nothing after {row.Key} if it has no default, or \"{value}\" in quotes for that text.", row.Line);
        if (!SettingSpec.Accepts(value)) throw new ApplicationFileException($"Use up to 2048 characters on one line for {row.Key}.", row.Line);
        return new(Key(row.Key, row.Line), false, plain && value.Length == 0 ? null : value);
    }

    private static string Part(Field field) => field.Scalar(out var plain) is var part && plain && (part.Length == 0 || IsNothing(part))
        ? throw new ApplicationFileException("Put this part of the command in quotes.", field.Line) : part;

    private static bool IsNothing(string value) => value is "~" or "null" or "Null" or "NULL";
    private static string Key(string name, long line) => ContainerSettings.ValidKey(name) ? name :
        throw new ApplicationFileException($"“{name}” can’t be the name of a setting. Use letters, digits and underscores.", line);
    private static int Whole(Field field) => int.TryParse(field.Value(), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number :
        throw new ApplicationFileException("Use a whole number.", field.Line);
    private static int Port(Field field) => Whole(field) is >= 1 and <= 65535 and var port ? port : throw new ApplicationFileException("Use a port from 1 to 65535.", field.Line);

    private const string Gigabytes = "Gi";
    private static ServiceSize Size(Field field)
    {
        var node = field.Map("cpu", "memory");
        var (cpu, memory) = (node.Required("cpu"), node.Required("memory"));
        static decimal Read(Field field, string text) => decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number :
            throw new ApplicationFileException("Write the size as { cpu: 1, memory: 2Gi }.", field.Line);
        return new(Read(cpu, cpu.Value()), Read(memory, memory.Value() is var text && text.EndsWith(Gigabytes, StringComparison.Ordinal) ? text[..^2] : ""));
    }

    private static void Expect(Field field, string expected, string? shortName)
    {
        if (field.Value() is var value && value != expected && value != shortName) throw new ApplicationFileException($"This file is for {value}, not for {expected}.", field.Line);
    }

    private static int? PortOf(ApplicationDefinition definition, string service) => definition.Services.FirstOrDefault(other => other.Name == service)?.Port;

    private static YamlMappingNode Add(YamlMappingNode parent, string name)
    {
        var node = new YamlMappingNode();
        parent.Add(name, node);
        return node;
    }
    private static YamlMappingNode Flow(params (string Name, string Value)[] fields)
    {
        var node = new YamlMappingNode { Style = MappingStyle.Flow };
        foreach (var (name, value) in fields) node.Add(name, Text(value));
        return node;
    }
    private static YamlScalarNode Text(string value) =>
        new(value) { Style = value.Length == 0 || IsNothing(value) ? ScalarStyle.DoubleQuoted : ScalarStyle.Any };
    private static string Number(IFormattable value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Save(YamlMappingNode file)
    {
        using var writer = new StringWriter { NewLine = "\n" };
        var emitter = new Emitter(writer, new EmitterSettings().WithBestWidth(int.MaxValue).WithNewLine("\n"));
        new YamlStream(new YamlDocument(file)).Save(emitter, assignAnchors: false);
        // The end marker is only needed between documents.
        var text = writer.ToString();
        // Only a setting without a default ends in a colon, and the space after it helps nobody.
        return text[..(text.EndsWith("\n...\n", StringComparison.Ordinal) ? ^4 : ^0)].Replace(": \n", ":\n", StringComparison.Ordinal);
    }

    private static readonly YamlScalarNode Nothing = new("") { Style = ScalarStyle.Plain };

    private static Section Open(string? text, params string[] names)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new ApplicationFileException("The file is empty.");
        // Some tools on Windows start a file with this mark, and it says nothing.
        text = text.TrimStart('\uFEFF');
        if (text.Length > MaxLength) throw new ApplicationFileException("The file is too large.");
        var line = 1L;
        try
        {
            CheckShape(text, ref line);
            var stream = new YamlStream();
            stream.Load(new StringReader(text));
            var root = stream.Documents[0].RootNode;
            // JSON is YAML too, and there null is the only way to write nothing.
            if (root is YamlMappingNode { Style: MappingStyle.Flow })
                foreach (var map in root.AllNodes.OfType<YamlMappingNode>().ToArray())
                    foreach (var name in map.Children.Where(child => child.Value is YamlScalarNode { Style: ScalarStyle.Plain, Value: "null" }).Select(child => child.Key).ToArray())
                        map.Children[name] = Nothing;
            var file = new Field(root, 1).Map(["packboat", .. names]);
            if (file.Required("packboat") is var version && version.Value() != Format) throw new ApplicationFileException($"This Packboat reads “packboat: {Format}”.", version.Line);
            return file;
        }
        catch (YamlException error)
        {
            throw new ApplicationFileException(error.Message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase) ? "This name appears twice."
                : "This isn’t valid YAML. Check the indentation, colons and quotes here.", error.Start.Line);
        }
        // An impossible character such as \Uffffffff, or an empty tag.
        catch (ArgumentException) { throw new ApplicationFileException("This isn’t valid YAML. Check the indentation, colons and quotes here.", line); }
        // The parser gives up this way on a list or a map without its end.
        catch (InvalidOperationException) { throw new ApplicationFileException("This isn’t valid YAML. Check for a missing ] or } here.", line); }
    }

    /// <summary>Loading is recursive, so a file that nests too deeply must stop here. The events themselves are read one by one.</summary>
    private static void CheckShape(string text, ref long line)
    {
        var parser = new Parser(new StringReader(text));
        var (depth, documents) = (0, 0);
        while (parser.MoveNext())
        {
            depth += parser.Current!.NestingIncrease;
            line = parser.Current.Start.Line;
            if (depth > 12) throw new ApplicationFileException("This is nested too deeply.", line);
            if (parser.Current is DocumentStart && ++documents > 1) throw new ApplicationFileException("Put one application in a file.", line);
            if (parser.Current is AnchorAlias or NodeEvent { Anchor.IsEmpty: false }) throw new ApplicationFileException("Packboat doesn’t support & and * references. Write the value out.", line);
            if (parser.Current is NodeEvent { Tag.IsEmpty: false }) throw new ApplicationFileException("Packboat doesn’t support ! tags.", line);
        }
        if (documents == 0) throw new ApplicationFileException("The file is empty.");
    }

    private readonly record struct Row(string Key, Field Value, long Line);

    private readonly record struct Field(YamlNode Node, long Line)
    {
        public string Scalar(out bool plain)
        {
            if (Node is not YamlScalarNode scalar) throw new ApplicationFileException("Write one value here.", Line);
            plain = scalar.Style == ScalarStyle.Plain;
            return scalar.Value ?? "";
        }
        public string Value() => Scalar(out var plain) is { Length: > 0 } text && !(plain && IsNothing(text)) ? text : throw new ApplicationFileException("Fill in a value here.", Line);
        public string OneOf(string[] allowed)
        {
            var value = Value();
            return allowed.Contains(value) ? value : throw new ApplicationFileException($"“{value}” isn’t possible here. Use {string.Join(", ", allowed[..^1])} or {allowed[^1]}.", Line);
        }
        /// <param name="names">The names that Packboat knows here. Without any, every name is fine.</param>
        public Section Map(params string[] names)
        {
            var section = Node is YamlMappingNode map ? new Section(map, Line) : throw new ApplicationFileException("Write names with values here, one per line.", Line);
            foreach (var row in section.All())
                if (names.Length > 0 && !names.Contains(row.Key))
                    throw new ApplicationFileException($"Packboat doesn’t know “{row.Key}” here. Use {string.Join(", ", names)}.", row.Line);
            return section;
        }
        public IEnumerable<Row> Rows() => Map().All();
        public bool IsList => Node is YamlSequenceNode;
        public IEnumerable<Field> List() => Node is YamlSequenceNode list ? list.Children.Select(item => new Field(item, item.Start.Line)) :
            throw new ApplicationFileException("Write a list here, such as [First, Second].", Line);
    }

    private sealed class Section(YamlMappingNode node, long line)
    {
        public IEnumerable<Row> All() => node.Children.Select(child => child.Key is YamlScalarNode { Value.Length: > 0 } key
            ? new Row(key.Value, new(child.Value, key.Start.Line), key.Start.Line) : throw new ApplicationFileException("Write a simple name here.", child.Key.Start.Line));
        public Field? Optional(string name) => All().Where(row => row.Key == name && !ReferenceEquals(row.Value.Node, Nothing)).Select(row => (Field?)row.Value).FirstOrDefault();
        public Field Required(string name) => Optional(name) ?? throw new ApplicationFileException($"Add “{name}” here.", line);
    }
}
