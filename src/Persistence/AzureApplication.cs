using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Nuplane.Portal.Persistence;

/// <summary>One saved version with everything filled in for one environment. It is immutable, so a rollback starts exactly this again.</summary>
/// <param name="Id">Azure's revision names contain it, so a repeated run finds what it already started.</param>
/// <param name="Passwords">What Packboat made for this application here, also for an earlier version. A program can have stored such a
/// password in its files, so it never gets another one.</param>
public sealed record AzureRelease(Guid Id, DefinitionReference Version, string Name, int? SettingsVersion, AzureService[] Services,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AzureSecret[]? Passwords = null)
{
    public string Suffix => SuffixOf(Id);
    public static string SuffixOf(Guid release) => Prefix + release.ToString("N")[..12];
    public string Revision(AzureService service) => $"{service.App}--{Suffix}";
    /// <summary>Azure names a revision itself when somebody edits an app in the portal.</summary>
    public static bool IsRevision(string? name) => name is not null && Regex.IsMatch(name, @"--pb-[0-9a-f]{12}\z");
    private const string Prefix = "pb-";
}

/// <param name="App">The name of the Container App. Other services in the environment use it as host name.</param>
/// <param name="Cpu">Processor cores for each copy. Releases from before sizes existed ran half a core and 1 GB.</param>
/// <param name="Memory">Gigabytes for each copy.</param>
/// <param name="Folder">The files that every version of this service shares.</param>
/// <param name="Readiness">The path that must answer before this service gets traffic. Without one, an open port is enough.</param>
/// <param name="Path">The first page of an HTTP service. Releases from before it was kept here have none.</param>
public sealed record AzureService(string Name, string App, string Image, int? Port, bool Http, string? Readiness, bool Public,
    AzureVariable[] Variables, AzureSecret[] Secrets, AzureFolder? Folder = null, AzureDatabase? Database = null,
    int Copies = 1, decimal Cpu = 0.5m, decimal Memory = 1m,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Command = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AzurePassword[]? Passwords = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Path = null)
{
    /// <summary>Lets the program sign in to its database, through the settings that it reads.</summary>
    public AzureService SignsInWith(string password, string connection, string? url) => this with
    {
        Database = Database! with { Password = password, Connection = connection, Url = url },
        Secrets = [.. Secrets, .. from secret in new (string? Name, string? Id)[] { (Database.PasswordSetting, password), (Database.ConnectionSetting, connection), (Database.UrlSetting, url) }
            where secret.Name is not null && secret.Id is not null select new AzureSecret(secret.Name, secret.Id)]
    };
}
/// <summary>The PostgreSQL database that one service has for itself, like on a local server.</summary>
/// <param name="Name">The name of the database, and of the only login that can use it.</param>
/// <param name="Password">The Key Vault address of the password. Like <paramref name="Connection"/> it stays when the settings get other
/// names, because the version that still serves signs in with it.</param>
/// <param name="Connection">The Key Vault address of the complete connection string. It always exists, because nobody can read the
/// password back when a later version asks for one.</param>
/// <param name="Url">The Key Vault address of the same as a url. A database from before Packboat knew those has none.</param>
public sealed record AzureDatabase(string Name, string? PasswordSetting, string? ConnectionSetting = null, string? Password = null, string? Connection = null,
    string? UrlSetting = null, string? Url = null)
{
    /// <summary>Nobody can read the password back, so a url that was never made can't be made later.</summary>
    public bool LacksUrl => UrlSetting is not null && Password is not null && Url is null;
}
/// <summary>A folder whose files outlive the containers. The share belongs to the environment and stays when the application goes.</summary>
public sealed record AzureFolder(string Path, string Share);
/// <summary>A setting that gets a password of the application.</summary>
public sealed record AzurePassword(string Setting, string Password);
public sealed record AzureVariable(string Name, string Value);
/// <param name="Id">The Key Vault address of one exact version, never the value.</param>
public sealed record AzureSecret(string Name, string Id)
{
    /// <summary>A Container App shares its secrets between revisions, so each version of a value needs a name of its own.</summary>
    public string Key => Prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Id)))[..20];
    public static bool IsKey(string? name) => name?.StartsWith(Prefix, StringComparison.Ordinal) == true;
    private const string Prefix = "s-";
}

public enum AzureApplicationAction { Deploy, Rollback, Remove }

/// <param name="Release">What must run afterwards. A removal has none.</param>
/// <param name="Current">What runs now, as far as Packboat knows.</param>
/// <param name="Replace">The owner saw that somebody changed the apps in Azure, and chose to replace those changes.</param>
/// <param name="Failed">Releases that Packboat tried after <paramref name="Current"/>, newest first. One of them can still have visitors.</param>
public sealed record AzureApplicationInput(Guid DefinitionId, Guid EnvironmentId, string Name, AzureApplicationAction Action,
    AzureRelease? Release, AzureRelease? Current, bool Replace = false, Guid[]? Failed = null)
{
    /// <summary>What the next operation must know when this one failed.</summary>
    public Guid[] FailedWithThis() => [.. (Release is null ? [] : new[] { Release.Id }).Concat(Failed ?? []).Distinct().Take(20)];
}

public enum AzureServiceState { Waiting, Starting, Healthy, Serving, Stopped, Failed }
/// <param name="SinceUtc">When this step began. Progress from before this was kept has none.</param>
public sealed record AzureServiceProgress(string Service, AzureServiceState State, string? Detail = null, DateTime? SinceUtc = null);
/// <param name="Changed">Services that somebody changed in Azure outside Packboat. The rollout then stopped before it changed anything.</param>
public sealed record AzureApplicationProgress(AzureServiceProgress[] Services, string? Address = null, string[]? Changed = null)
{
    /// <summary>A worker that takes over goes on with the same step, so that step didn't begin again.</summary>
    public AzureApplicationProgress After(AzureApplicationProgress? earlier) => earlier is null ? this : this with
    {
        Services = [.. Services.Select(service => earlier.Services.FirstOrDefault(known => known with { SinceUtc = service.SinceUtc } == service) ?? service)]
    };
}

public static class AzureApplication
{
    /// <summary>Which application in which environment an operation is about. One operation at a time can be active on it.</summary>
    public static string Target(Guid organization, Guid environment, Guid definition) => $"{organization:N}/azure/{environment:D}/{definition:D}";

    /// <summary>Azure allows 32 characters and one app of a name per resource group, which environments share. The key keeps them apart.</summary>
    public static string AppName(Guid environment, Guid definition, string application, string service)
    {
        var key = Hash($"{environment:N}/{definition:N}/{service}")[..6];
        var name = Regex.Replace(application.ToLowerInvariant() + "-" + service, "[^a-z0-9]+", "-").Trim('-');
        if (!char.IsAsciiLetter(name[0])) name = "a-" + name;
        return name[..Math.Min(name.Length, 25)].Trim('-') + "-" + key;
    }

    /// <summary>The Key Vault name of a secret. It stays the same for every version of the application.</summary>
    public static string SecretName(Guid definition, string service, string name) =>
        $"pb-{definition.ToString("N")[..8]}-{Short(service)}-{Short(name.Replace('_', '-'))}-{Hash($"{definition:N}/{service}/{name}")[..6]}";

    /// <summary>The Key Vault name of a password that services share. A service can't be called this, because its name has no capitals.</summary>
    public static string PasswordName(Guid definition, string password) => SecretName(definition, "Password", password);

    /// <summary>Where visitors find a service, without a slash at the end.</summary>
    public static string PublicAddress(string app, string domain) => $"https://{app}.{domain}";

    /// <summary>
    /// The address that a consumer gets for another service. Azure publishes HTTP services on its own ports, whatever port the
    /// container listens on. Other services keep their port.
    /// </summary>
    public static string Address(LinkSpec link, AzureService provider, string domain)
    {
        var port = link.Port ?? provider.Port;
        // Azure redirects plain HTTP on a public address, which breaks most clients.
        var (host, published) = provider switch
        {
            { Http: true, Public: true } => ($"{provider.App}.{domain}", 443),
            { Http: true } => (provider.App, 80),
            _ => (provider.App, port ?? 0)
        };
        var number = published.ToString(CultureInfo.InvariantCulture);
        return link.Format switch
        {
            "host" => host,
            "port" => number,
            "host-port" => $"{host}:{number}",
            "http" or "https" when provider is { Http: true, Public: true } => $"https://{host}",
            // Only the full internal name has a certificate.
            "https" when provider.Http => $"https://{provider.App}.internal.{domain}",
            "http" when provider.Http => $"http://{host}",
            _ => $"{link.Format}://{host}:{number}"
        };
    }

    private static string Short(string value) => value[..Math.Min(value.Length, 50)];
    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
