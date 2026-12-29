using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using System.Text;

namespace Nuplane.Portal.Persistence;

// Approved local providers are declared in code. Catalog data cannot supply a command or image.
public sealed record DatabaseProvider(string Id, string Name, string Repository, string Digest, int Port,
    string RunAs, string Mount, string AdminKey, string PasswordKey, string Prefix)
{
    public bool Matches(BerthLaunch launch) => launch.ContainerPort is null && launch.Source is { } source &&
        source.Registry == "docker.io" && source.SourceId == "docker-hub" && source.Repository == Repository &&
        source.Reference == Digest && source.SourceDigest == Digest && source.Container is { } settings &&
        settings.Volume?.MountPath == Mount && settings.User == RunAs && settings.Dependency is null && settings.Command is null &&
        settings.Secrets == PasswordKey && settings.Variables == AdminKey;
}

public static class DatabaseProviders
{
    public static readonly DatabaseProvider Mongo = new("mongodb", "MongoDB 8.0.40", "library/mongo",
        "sha256:409c6c0c62512e19f2b24460e17d5114ed147d555ef4b782d72c902cb816c81c",
        27017, "mongodb", "/data/db", "MONGO_INITDB_ROOT_USERNAME", "MONGO_INITDB_ROOT_PASSWORD", "MONGO_");
    public static readonly DatabaseProvider Postgres = new("postgresql", "PostgreSQL 17.12", "library/postgres",
        "sha256:84962f84a57fd2e6333de040999ad81cb6497e10bbf428579955fec06c5db325",
        5432, "postgres", "/var/lib/postgresql/data", "POSTGRES_USER", "POSTGRES_PASSWORD", "PG_");
    public static readonly DatabaseProvider[] All = [Mongo, Postgres];
    public static DatabaseProvider? Find(string? id) => Array.Find(All, p => p.Id == id);
}

// A name alone never establishes identity. Old journals have an exact launch, volume and physical name.
public sealed record DatabaseAllocation(Guid Id, Guid ServerLaunch, Guid Volume, string PhysicalName)
{
    public static DatabaseAllocation Identify(Guid serverLaunch, Guid volume, string database)
    {
        var key = Encoding.UTF8.GetBytes($"packboat.database.v1/{serverLaunch:N}/{volume:N}/{database}");
        return new(new Guid(SHA256.HashData(key).AsSpan(0, 16)), serverLaunch, volume, database);
    }

    public bool Matches(ApplicationMember server) =>
        server.Launch.Id == ServerLaunch && ServerLaunch != Guid.Empty && Volume != Guid.Empty &&
        server.Launch.Source?.Container?.Volume?.Id == Volume &&
        DatabaseProviders.Find(server.ResourceKind)?.Matches(server.Launch) == true &&
        this == Identify(ServerLaunch, Volume, PhysicalName);
}

/// <summary>The settings in which a program finds its database. It can do without most of them, but not without the password.</summary>
/// <param name="Name">Gets the name of the database.</param>
/// <param name="Url">Gets everything in one address. PostgreSQL only.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DatabaseNames(string? Host = null, string? Name = null, string? User = null, string? Password = null, string? Url = null)
{
    public static DatabaseNames WithPrefix(string prefix) => new(prefix + "HOST", prefix + "DATABASE", prefix + "USER", prefix + "PASSWORD");
    [JsonIgnore] public string[] All => [.. new[] { Host, Url, Name, User, Password }.OfType<string>()];
    /// <summary>The setting that stands for the whole connection.</summary>
    [JsonIgnore] public string First => All.FirstOrDefault() ?? "";
}

public sealed record ResourceBinding(string Scope, string Prefix, Guid Id = default, Guid Credential = default,
    string? PreviousScope = null)
{
    public static bool ValidScope(string? value) => value is { Length: > 0 and <= 24 } &&
        Regex.IsMatch(value, @"\A[a-z][a-z0-9_]*\z");
    public bool ValidInput() => ValidScope(Scope) && Prefix is { Length: <= 40 } && (Into is null || Prefix.Length == 0) && Names.All.All(ContainerSettings.ValidKey) &&
        (ConnectionString is null || ContainerSettings.ValidKey(ConnectionString)) && (Names.Password ?? Names.Url ?? ConnectionString) is not null;

    /// <summary>The names that the program chose itself. Then there is no prefix.</summary>
    public DatabaseNames? Into { get; init; }
    [JsonIgnore] public DatabaseNames Names => Into ?? DatabaseNames.WithPrefix(Prefix);

    /// <summary>The setting that also gets the complete connection string, if the program wants one.</summary>
    public string? ConnectionString { get; init; }
    /// <summary>What Npgsql reads. The names and passwords that Packboat makes need no quotes.</summary>
    public static string PostgresConnection(string host, string database, string user, string password) =>
        $"Host={host};Database={database};Username={user};Password={password}";
    /// <summary>What most other programs read, such as those in Go, Node.js and Python.</summary>
    /// <param name="encrypted">Azure only accepts an encrypted connection. The server in local Docker can't offer one.</param>
    public static string PostgresUrl(string host, string database, string user, string password, bool encrypted = false) =>
        $"postgresql://{user}:{password}@{host}:{DatabaseProviders.Postgres.Port}/{database}{(encrypted ? "?sslmode=require" : "")}";

    // Keep the historical name for a receipt written before explicit allocations.
    public string Database { get; init; } = Scope + "_" + Id.ToString("N");
    public DatabaseAllocation? Allocation { get; init; }
    public Guid? GrantId { get; init; }
    public string? Requirement { get; init; }

    public static ResourceBinding CreatePrivate(string scope, string prefix, ApplicationMember server)
    {
        var name = scope + "_" + Guid.NewGuid().ToString("N");
        return new(scope, prefix, Guid.NewGuid(), Guid.NewGuid())
        {
            Database = name, Allocation = DatabaseAllocation.Identify(server.Launch.Id, server.Launch.Source!.Container!.Volume!.Id, name)
        };
    }

    public ResourceBinding? Resolve(ApplicationMember server)
    {
        if (Id == Guid.Empty || Credential == Guid.Empty || !ValidInput() ||
            server.Launch.Source?.Container?.Volume is not { } volume ||
            Database is null || !Database.StartsWith(Scope + "_", StringComparison.Ordinal) ||
            !Guid.TryParseExact(Database[(Scope.Length + 1)..], "N", out var suffix) || suffix == Guid.Empty ||
            GrantId == Guid.Empty || (GrantId is null) != (Requirement is null) ||
            GrantId is not null && (Allocation is null || !ContainerSettings.ValidService(Requirement!)) ||
            Allocation is null && suffix != Id) return null;
        var known = Allocation ?? DatabaseAllocation.Identify(server.Launch.Id, volume.Id, Database);
        return known.PhysicalName == Database && known.Matches(server) ? this with { Allocation = known } : null;
    }

    public ResourceBinding Rebind(string scope, Guid credential)
    {
        if (Allocation is null || GrantId is not null || !ValidScope(scope)) throw new InvalidOperationException("Check the original database allocation.");
        if (scope == Scope) return this with { Credential = credential };
        var name = scope + Database[Scope.Length..];
        return this with { Scope = scope, PreviousScope = Scope, Credential = credential, Database = name,
            Allocation = DatabaseAllocation.Identify(Allocation.ServerLaunch, Allocation.Volume, name) };
    }
    public string Username => "pb_" + Credential.ToString("N");
    public ContainerVariable[] Variables(string host, string password) =>
    [
        .. from setting in new (string? Name, string Value, bool Secret)[]
           {
               (Names.Host, host, false), (Names.Name, Database, false), (Names.User, Username, false), (Names.Password, password, true),
               (Names.Url, PostgresUrl(host, Database, Username, password), true),
               (ConnectionString, PostgresConnection(host, Database, Username, password), true)
           }
           where setting.Name is not null select new ContainerVariable(setting.Name, setting.Value, setting.Secret)
    ];

    /// <summary>Finds the password that <see cref="Variables"/> wrote. A program can get it only as a part of something longer.</summary>
    public string PasswordIn(ContainerVariable[] variables)
    {
        string Value(string name) => variables.Single(variable => variable.Name == name).Value;
        return Names.Password is { } password ? Value(password) : Names.Url is { } url ? new Uri(Value(url)).UserInfo.Split(':')[1] : Value(ConnectionString!).Split("Password=")[1];
    }
}

public sealed record BindingChange(Guid AppId, Guid Revision, string Consumer, string Scope,
    Guid NextRevision, Guid NextLaunch, Guid Credential, string Impact)
{
    public static string Fingerprint(IEnumerable<ContainerApplication> apps, Guid resource) =>
        string.Join("/", apps.Where(a => a.Members.Any(m => m.Launch.Id == resource))
            .OrderBy(a => a.Id).Select(a => $"{a.Id:N}.{a.Revision:N}"));
}
