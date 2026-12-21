using System.Text.RegularExpressions;

namespace Nuplane.Portal.Persistence;

// Approved local providers are declared in code. Catalog data cannot supply a command or image.
public sealed record DatabaseProvider(string Id, string Name, string Repository, string Digest, int Port,
    string RunAs, string Mount, string AdminKey, string PasswordKey, string Prefix)
{
    public bool Matches(BerthLaunch launch) => launch.ContainerPort is null && launch.Source is { } source &&
        source.Registry == "docker.io" && source.SourceId == "docker-hub" && source.Repository == Repository &&
        source.Reference == Digest && source.SourceDigest == Digest && source.Container is { } settings &&
        settings.Volume?.MountPath == Mount && settings.User == RunAs && settings.Dependency is null &&
        settings.Secrets == PasswordKey && settings.Variables == AdminKey;
}

public static class DatabaseProviders
{
    public static readonly DatabaseProvider Mongo = new("mongodb", "MongoDB 8.0.40", "library/mongo",
        "sha256:409c6c0c62512e19f2b24460e17d5114ed147d555ef4b782d72c902cb816c81c",
        27017, "mongodb", "/data/db", "MONGO_INITDB_ROOT_USERNAME", "MONGO_INITDB_ROOT_PASSWORD", "MONGO_");
    public static readonly DatabaseProvider[] All = [Mongo];
    public static DatabaseProvider? Find(string? id) => Array.Find(All, p => p.Id == id);
}

public sealed record ResourceBinding(string Scope, string Prefix, Guid Id = default, Guid Credential = default,
    string? PreviousScope = null)
{
    public static bool ValidScope(string? value) => value is { Length: > 0 and <= 24 } &&
        Regex.IsMatch(value, @"\A[a-z][a-z0-9_]*\z");
    public bool ValidInput() => ValidScope(Scope) && Prefix is { Length: <= 40 } && ContainerSettings.ValidKey(Prefix + "HOST");

    // App-supplied names cannot select an existing database or account.
    public string Database => Scope + "_" + Id.ToString("N");
    public string Username => "pb_" + Credential.ToString("N");
    public ContainerVariable[] Variables(string host, string password) =>
    [
        new(Prefix + "HOST", host), new(Prefix + "DATABASE", Database),
        new(Prefix + "USER", Username), new(Prefix + "PASSWORD", password, true)
    ];
}

public sealed record BindingChange(Guid AppId, Guid Revision, string Consumer, string Scope,
    Guid NextRevision, Guid NextLaunch, Guid Credential, string Impact)
{
    public static string Fingerprint(IEnumerable<ContainerApplication> apps, Guid resource) =>
        string.Join("/", apps.Where(a => a.Members.Any(m => m.Launch.Id == resource))
            .OrderBy(a => a.Id).Select(a => $"{a.Id:N}.{a.Revision:N}"));
}
