using System.Text.Json;
using System.Text.Json.Nodes;

namespace Packboat.Client;

/// <summary>An application in C#. It is the same as an application file, and the canvas shows it too.</summary>
/// <param name="title">The name as people read it, such as Webshop.</param>
public sealed class ApplicationDefinition(string title)
{
    /// <summary>The name as people read it.</summary>
    public string Title { get; } = title;

    /// <summary>The containers, by a name such as web. It has lowercase letters, digits and hyphens.</summary>
    public IDictionary<string, Service> Services { get; } = new Dictionary<string, Service>();

    /// <summary>The databases that the application needs, by a name of your choice.</summary>
    public IDictionary<string, Database> Needs { get; } = new Dictionary<string, Database>();

    /// <summary>The application file, in JSON.</summary>
    public string ToFile() => JsonSerializer.Serialize(new(1, Title, Services.ToDictionary(row => row.Key, row => row.Value.ToFile()),
        Services.Values.SelectMany(service => service.Passwords.Values).Select(password => password.Name).Distinct().ToArray() is { Length: > 0 } passwords ? passwords : null,
        Needs.Count == 0 ? null : Needs.ToDictionary(row => row.Key, row => row.Value.ToString().ToLowerInvariant())), FileTypes.Default.FileOfApplication);
}

/// <summary>A container of an application.</summary>
/// <param name="image">Registry, name and tag, such as ghcr.io/acme/webshop-web:2.3.0. Packboat looks the tag up and remembers the exact image.</param>
public sealed class Service(string image)
{
    /// <summary>Registry, name and tag.</summary>
    public string Image { get; } = image;

    /// <summary>The port that the container listens on. Leave it out for a worker.</summary>
    public int? Port { get; init; }

    /// <summary>The first page of an HTTP service.</summary>
    public string? Path { get; init; }

    /// <summary>The path that answers when the service is ready. It makes the service HTTP.</summary>
    public string? Health { get; init; }

    /// <summary>The setting under <see cref="Settings"/> that gets the public address of this service in Azure, such as https://shop.example, for as long as its value is empty.</summary>
    public string? Address { get; init; }

    /// <summary>A folder in the container whose files are kept.</summary>
    public string? Folder { get; init; }

    /// <summary>The user in the container, if it isn't the one of the image.</summary>
    public string? User { get; init; }

    /// <summary>What the container starts with instead of what its image says, in parts, such as <c>["n8n", "worker"]</c>. The entrypoint of the image stays.</summary>
    /// <remarks>Everybody who may see the application can read it. Name a secret here, but never write its value.</remarks>
    public ICollection<string>? Command { get; init; }

    /// <summary>When the container starts again after it stopped.</summary>
    public Restart Restart { get; init; }

    /// <summary>Settings with their default value. Null means that there is no default, so every environment must fill it in.</summary>
    public IDictionary<string, string?> Settings { get; } = new Dictionary<string, string?>();

    /// <summary>The names of secrets. You give their values when you deploy.</summary>
    public ICollection<string> Secrets { get; } = [];

    /// <summary>Settings that get a password that Packboat makes. Give two services the same one to let them sign in to each other.</summary>
    public IDictionary<string, MadePassword> Passwords { get; } = new Dictionary<string, MadePassword>();

    /// <summary>Other services that this one calls, by the setting that gets the address.</summary>
    public IDictionary<string, Connect> Connections { get; } = new Dictionary<string, Connect>();

    /// <summary>The database that this service uses.</summary>
    public ServiceDatabase? Database { get; init; }

    private JsonNode? SecretsInFile() => Passwords.Keys.FirstOrDefault(Secrets.Contains) is { } twice
        ? throw new InvalidOperationException($"{twice} is under Secrets and under Passwords. Name it once.") : Passwords.Count == 0 ? Secrets.Count == 0 ? null : new JsonArray([.. Secrets.Select(name => JsonValue.Create(name))])
        : new JsonObject(Secrets.Select(name => KeyValuePair.Create(name, (JsonNode?)null)).Concat(Passwords.Select(row => KeyValuePair.Create(row.Key, (JsonNode?)JsonValue.Create(row.Value.Name)))));

    internal FileOfService ToFile() => new(Image, Port, Path, Health, Address, Folder, User, Command,
        Restart switch { Restart.OnFailure => "on-failure", Restart.Never => "never", _ => null },
        Settings.Count == 0 ? null : Settings,
        SecretsInFile(),
        Connections.Count == 0 ? null : Connections.ToDictionary(row => row.Key, row => new FileOfConnection(row.Value.To, row.Value.As, row.Value.Port)),
        Database is null ? null : new(Database.Server, Database.Name, Database.Into is null ? Database.Prefix : null, Database.Into, Database.Connection));
}

/// <summary>A password that Packboat makes in every environment. Nobody types or sees it, so use it between programs and not for people who sign in.</summary>
/// <param name="name">What you call it, such as cache. This is not the password: everybody who may see the application can read the name.</param>
public sealed class MadePassword(string name)
{
    /// <summary>What you call it.</summary>
    public string Name { get; } = name;
}

/// <summary>The address of another service, in the form in which a setting should get it.</summary>
public sealed class Connect
{
    private Connect(string to, string form, int? port) => (To, As, Port) = (to, form, port);

    internal string To { get; }
    internal string As { get; }
    internal int? Port { get; }

    /// <summary>Such as http://api:8080.</summary>
    /// <param name="service">The service to call.</param>
    /// <param name="port">Only when it isn't the port of that service.</param>
    public static Connect Http(string service, int? port = null) => new(service, "http", port);

    /// <summary>Such as https://api:8443.</summary>
    /// <inheritdoc cref="Http"/>
    public static Connect Https(string service, int? port = null) => new(service, "https", port);

    /// <summary>Such as tcp://queue:5672.</summary>
    /// <inheritdoc cref="Http"/>
    public static Connect Tcp(string service, int? port = null) => new(service, "tcp", port);

    /// <summary>Only the name of the host, such as queue.</summary>
    /// <param name="service">The service to call.</param>
    public static Connect Host(string service) => new(service, "host", null);

    /// <summary>Only the port, such as 5672.</summary>
    /// <inheritdoc cref="Http"/>
    public static Connect PortOf(string service, int? port = null) => new(service, "port", port);

    /// <summary>The host and the port, such as queue:5672.</summary>
    /// <inheritdoc cref="Http"/>
    public static Connect HostAndPort(string service, int? port = null) => new(service, "host-port", port);
}

/// <summary>How a service uses a database.</summary>
/// <param name="server">The name under <see cref="ApplicationDefinition.Needs"/>.</param>
/// <param name="name">The name of the database, with up to 24 lowercase letters, digits and underscores.</param>
/// <param name="prefix">Goes before the four settings that the service gets: HOST, DATABASE, USER and PASSWORD.</param>
/// <param name="connection">A setting that gets the complete .NET connection string. PostgreSQL only.</param>
public sealed class ServiceDatabase(string server, string name, string prefix = "", string? connection = null)
{
    internal string Server { get; } = server;
    internal string Name { get; } = name;
    internal string Prefix { get; } = prefix;
    internal string? Connection { get; } = connection;

    /// <summary>The names of the settings, for a program whose names don't share a prefix. They take the place of the prefix.</summary>
    public DatabaseSettings? Into { get; init; }
}

/// <summary>The settings that a program reads to find its database. Leave out the ones that it doesn't have, but it needs the password or the url.</summary>
public sealed class DatabaseSettings
{
    /// <summary>Gets the host name of the server.</summary>
    public string? Host { get; init; }

    /// <summary>Gets the name of the database.</summary>
    public string? Name { get; init; }

    /// <summary>Gets the name of the login.</summary>
    public string? User { get; init; }

    /// <summary>Gets the password.</summary>
    public string? Password { get; init; }

    /// <summary>Gets all of it in one address, as postgresql://user:password@host:5432/name. PostgreSQL only.</summary>
    public string? Url { get; init; }
}

/// <summary>A kind of database server.</summary>
public enum Database
{
    /// <summary>PostgreSQL.</summary>
    PostgreSql,
    /// <summary>MongoDB.</summary>
    MongoDb
}

/// <summary>When a container starts again after it stopped.</summary>
public enum Restart
{
    /// <summary>Every time.</summary>
    Always,
    /// <summary>Only when it stopped with an error.</summary>
    OnFailure,
    /// <summary>Never.</summary>
    Never
}
