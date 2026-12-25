using System.Text.Json.Serialization;

namespace Nuplane.Portal.Persistence;

// What one environment fills in for one application. Rows are immutable; the key arbitrates concurrent saves.
public sealed class ApplicationSettingsVersion
{
    public Guid OrganizationId { get; init; }
    public Guid DefinitionId { get; init; }
    public Guid EnvironmentId { get; init; }
    public int Version { get; init; }
    public required string Document { get; init; }
    public DateTime CreatedUtc { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SettingValue(string Service, string Name, string Value);
public sealed record ApplicationSettings(SettingValue[] Values)
{
    public static readonly ApplicationSettings Empty = new([]);

    // The application decides which names exist. Names from the previous version stay valid,
    // so an environment can keep a value that only an older application version still reads.
    public string? Validate(ApplicationDefinition definition, ApplicationSettings previous)
    {
        if (Values is not { Length: <= ContainerApplication.MaxMembers * 24 * 2 } || Values.Any(v => v is null))
            return "Check the values for this environment.";
        if (Values.DistinctBy(v => (v.Service, v.Name)).Count() != Values.Length) return "Give each setting one value.";
        foreach (var value in Values)
        {
            var known = definition.Services.FirstOrDefault(s => s.Name == value.Service)?.Settings.FirstOrDefault(s => s.Name == value.Name);
            var kept = previous.Values.Contains(value);
            if (known is null && !kept) return $"{value.Service} has no setting named {value.Name}.";
            if (known?.Secret == true && !kept) return $"{value.Name} is a secret. Supply it when you deploy.";
            if (!SettingSpec.Accepts(value.Value)) return $"Enter up to 2048 characters on one line for {value.Service} · {value.Name}.";
        }
        return null;
    }

    public ResolvedSettings Resolve(ApplicationDefinition definition)
    {
        var own = Values.ToDictionary(v => (v.Service, v.Name), v => v.Value);
        var rows = new List<ResolvedSetting>();
        var missing = new List<string>();
        var services = definition.Services.Select(service => service with
        {
            Settings = service.Settings.Select(setting =>
            {
                if (setting.Secret) return setting;
                var overridden = own.TryGetValue((service.Name, setting.Name), out var value);
                value ??= setting.Value;
                if (value is null) missing.Add($"{service.Name} · {setting.Name}");
                else rows.Add(new(service.Name, setting.Name, value, overridden));
                return setting with { Value = value };
            }).ToArray()
        }).ToArray();
        return new(definition with { Services = services }, [..rows], [..missing]);
    }
}

public sealed record ResolvedSetting(string Service, string Name, string Value, bool FromEnvironment);
public sealed record ResolvedSettings(ApplicationDefinition Definition, ResolvedSetting[] Values, string[] Missing);
