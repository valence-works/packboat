using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Nuplane.Portal.Persistence;

// Values travel only in a protected review and the transient runner request.
// The launch journal and its public receipt contain names and storage identity.
public sealed record ContainerVariable(string Name, string Value, bool Secret = false)
{
    /// <summary>The name of a password of the application. The runner makes it and puts it in the value, which is empty until then.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Password { get; init; }
}

public sealed record ContainerVolume(string Name, string MountPath, Guid Id, string State)
{
    public static string DockerName(Guid org, string name, Guid? environment = null) => environment is { } id
        ? $"packboat-{org:N}-env-{id:N}-data-{name}" : $"packboat-{org:N}-data-{name}";
}

public sealed record ContainerService(string ServiceName, string Name, Guid LaunchId, string Image, string Status, bool Occupied,
    string? Volume, string? Dependency, string[]? Dependencies = null, bool ManagedResource = false);

// A bounded chain keeps the original single-provider receipt readable and preserves
// structural equality of reviewed launches when the journal is read back.
public sealed record ContainerDependency(string Name, Guid LaunchId, ContainerDependency? Next = null)
{
    public IEnumerable<ContainerDependency> All()
    {
        for (var item = this; item is not null; item = item.Next) yield return item;
    }
}

public sealed partial record ContainerSettings(string Restart, string? User, string Variables, string Secrets, ContainerVolume? Volume,
    string? ServiceName = null, ContainerDependency? Dependency = null)
{
    /// <summary>What <see cref="StartCommand.Encode"/> made of the start command. Text, because reviewed settings are compared by value.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Command { get; init; }

    public static bool ValidService(string? name) => name is not null && name != "localhost" && ServicePattern().IsMatch(name);
    [GeneratedRegex(@"\A[a-z](?:[a-z0-9-]{0,46}[a-z0-9])?\z")] private static partial Regex ServicePattern();

    public static bool ValidVolumeName(string? name) => name is not null && VolumePattern().IsMatch(name);
    public static bool ValidKey(string? name) => name is not null && KeyPattern().IsMatch(name);

    public static bool ValidMount(string? path) => path is { Length: > 1 and <= 200 } && PathPattern().IsMatch(path) &&
        path.Split('/')[1] is not ("dev" or "proc" or "sys");

    public static bool ValidUser(string? user) => user is null || UserPattern().IsMatch(user);

    public bool IsValid() => Restart is "no" or "unless-stopped" or "on-failure" &&
        (ServiceName is null || ValidService(ServiceName)) &&
        (Dependency is null || ServiceName is not null && Dependency.All().All(d => ValidService(d.Name) && d.Name != ServiceName && d.LaunchId != Guid.Empty)) &&
        ValidUser(User) && (Command is null || StartCommand.IsValid(Command)) &&
        (Volume is null || ValidVolumeName(Volume.Name) && ValidMount(Volume.MountPath) &&
            Volume.Id != Guid.Empty && Volume.State is "New" or "Retained");

    public bool Matches(ContainerVariable[]? values)
    {
        values ??= [];
        if (values.Length > 24 || values.Any(v => v is null || v.Name is null || !KeyPattern().IsMatch(v.Name) ||
            v.Value is null || v.Value.Length > 2048 || v.Secret && v.Password is null && string.IsNullOrWhiteSpace(v.Value) ||
            v.Value.Any(char.IsControl)) || values.Select(v => v.Name).Distinct(StringComparer.Ordinal).Count() != values.Length)
            return false;
        return Variables == Names(values, false) && Secrets == Names(values, true);
    }

    public static string Names(ContainerVariable[] values, bool secret) =>
        string.Join(", ", values.Where(v => v.Secret == secret).Select(v => v.Name));

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9-]{0,47}\z")] private static partial Regex VolumePattern();
    [GeneratedRegex(@"\A(?:/[a-zA-Z0-9_][a-zA-Z0-9_.-]*)+\z")] private static partial Regex PathPattern();
    [GeneratedRegex(@"\A[a-zA-Z0-9_][a-zA-Z0-9_-]{0,63}\z")] private static partial Regex UserPattern();
    // .NET programs join the parts of a setting with "__", so real names get long. Orchard Core has one of 72 characters.
    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]{0,127}\z")] private static partial Regex KeyPattern();
}
