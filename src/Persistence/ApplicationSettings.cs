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
/// <summary>How much of one service runs in an environment. What it leaves out uses the default.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ServiceScale(string Service, int? Copies = null, ServiceSize? Size = null)
{
    // Every copy costs money all the time, so a typing mistake must not start hundreds.
    public const int MaxCopies = 30;
}
/// <param name="Cpu">Processor cores for each copy.</param>
/// <param name="Memory">Gigabytes for each copy.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ServiceSize(decimal Cpu, decimal Memory)
{
    public static readonly ServiceSize Default = new(0.5m, 1m);
    // The combinations that Container Apps offers without reserved machines.
    public bool IsOffered() => Cpu is >= 0.25m and <= 4 && Cpu % 0.25m == 0 && Memory == Cpu * 2;
}
public sealed record ApplicationSettings(SettingValue[] Values, ServiceScale[]? Scales = null)
{
    // Settings from before copies and sizes existed have none.
    public ServiceScale[] Scales { get; init; } = Scales ?? [];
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
            if (known?.Password is not null && !kept) return $"Packboat makes the password for {value.Name}. Leave it out.";
            if (known?.Secret == true && !kept) return $"{value.Name} is a secret. Supply it when you deploy.";
            if (!SettingSpec.Accepts(value.Value)) return $"Enter up to 2048 characters on one line for {value.Service} · {value.Name}.";
        }
        return ScaleError(definition, previous);
    }

    private string? ScaleError(ApplicationDefinition definition, ApplicationSettings previous)
    {
        if (Scales.Length > ContainerApplication.MaxMembers * 2 || Scales.Any(s => s is null)) return "Check the copies and sizes for this environment.";
        if (Scales.DistinctBy(s => s.Service).Count() != Scales.Length) return "Give each service one number of copies and one size.";
        foreach (var scale in Scales.Except(previous.Scales))
        {
            var kept = previous.Scales.FirstOrDefault(s => s.Service == scale.Service);
            if (definition.Services.All(s => s.Name != scale.Service) &&
                (kept is null || scale.Copies is not null && scale.Copies != kept.Copies || scale.Size is not null && scale.Size != kept.Size)) return $"This application has no service named {scale.Service}.";
            if (scale.Copies is < 1 or > ServiceScale.MaxCopies) return $"Choose 1 to {ServiceScale.MaxCopies} copies for {scale.Service}.";
            if (scale.Size?.IsOffered() == false) return $"Choose 0.25 to 4 cores for {scale.Service}, in steps of 0.25, with 2 GB of memory per core.";
            if (Crowded(definition, scale)) return KeepsFiles(scale.Service);
        }
        return null;
    }

    /// <summary>A version can start to keep files after somebody chose more copies, so a deployment checks this again.</summary>
    public string? CopiesProblem(ApplicationDefinition definition) =>
        Scales.FirstOrDefault(scale => Crowded(definition, scale)) is { } crowded ? KeepsFiles(crowded.Service) : null;

    private static bool Crowded(ApplicationDefinition definition, ServiceScale scale) =>
        scale.Copies > 1 && definition.Services.Any(s => s.Name == scale.Service && s.Mount is not null);
    private static string KeepsFiles(string service) => $"{service} keeps files, and copies would overwrite each other’s files. Give it one copy.";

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

/// <param name="PublicAddress">Whether Packboat filled in the public address of the service, because the value was empty.</param>
public sealed record ResolvedSetting(string Service, string Name, string Value, bool FromEnvironment,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PublicAddress = false);
public sealed record ResolvedSettings(ApplicationDefinition Definition, ResolvedSetting[] Values, string[] Missing);
