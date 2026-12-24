using System.ComponentModel;
using System.Text;
using System.Text.Json;
using CShells.Configuration;
using CShells.Features;

namespace Nuplane.Portal;

internal static class ProfileSettingValidation
{
    internal static string? Check(JsonElement document, IEnumerable<PackageFeatures.Feature> features, CancellationToken ct)
    {
        var catalog = PackageFeatures.Combine(features);
        var byId = catalog.ToDictionary(f => f.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var feature in catalog)
            if (feature.ManifestId is { } id) byId.TryAdd(id, feature);
        // Archives describe only part of the target host. Normalize manifest IDs before CShells walks the graph.
        var descriptors = catalog.Select(feature => new ShellFeatureDescriptor(feature.Id)
        {
            Dependencies = feature.Dependencies.Where(d => !d.Optional)
                .Select(d => byId.GetValueOrDefault(d.FeatureId)?.Id ?? d.FeatureId).ToArray()
        }).ToArray();
        using var json = new MemoryStream(Encoding.UTF8.GetBytes(document.GetRawText()));
        try
        {
            using var configuration = (ConfigurationRoot)new ConfigurationBuilder().AddJsonStream(json).Build();
            var authored = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            IndexValues(document, "", authored);

            foreach (var feature in catalog)
                foreach (var setting in feature.Settings.Where(s => s.Secret))
                    if (authored.ContainsKey($"{feature.Id}:{setting.Name}"))
                        return RuntimeInput(feature, setting, "Root configuration");

            foreach (var shell in configuration.GetSection("CShells:Shells").GetChildren())
            {
                ct.ThrowIfCancellationRequested();
                var builder = new ShellBuilder(shell.Key).FromConfiguration(shell);
                // Only the submitted document may supply fallback sections. Never inspect the portal's own configuration.
                var inspection = ShellConfigurationInspector.Inspect(builder, descriptors, hostConfiguration: configuration);
                foreach (var problem in inspection.Diagnostics.Where(d => !d.IsConditional))
                {
                    if (problem.Code == "MissingValue")
                        return $"Shell '{shell.Key}' · {problem.Path} refers to a missing named value.";
                    if (problem.Code == "DependencyCycle")
                        return $"Shell '{shell.Key}' · {problem.Path} has a circular feature dependency.";
                }
                var resets = builder.Build().FeatureSettingResets;
                var entries = FeatureEntries(shell);
                var active = inspection.EnabledFeatures.ToHashSet(StringComparer.OrdinalIgnoreCase);

                foreach (var feature in catalog)
                {
                    entries.TryGetValue(feature.Id, out var entry);
                    var prefix = $"{feature.Id}:";
                    var shellOwnsFeatureSection = inspection.Settings.Keys.Any(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
                    var reset = resets.Contains(feature.Id, StringComparer.OrdinalIgnoreCase) ||
                        inspection.DisabledFeatures.Contains(feature.Id, StringComparer.OrdinalIgnoreCase);
                    foreach (var setting in feature.Settings)
                    {
                        var path = prefix + setting.Name;
                        var inline = entry is null ? default : authored.GetValueOrDefault($"{entry}:{setting.Name}");
                        var shellValue = authored.GetValueOrDefault($"{shell.Path}:Configuration:{path}");
                        if (setting.Secret)
                        {
                            if (Present(inline) || Present(shellValue)) return RuntimeInput(feature, setting, $"Shell '{shell.Key}'");
                            continue;
                        }
                        if (!active.Contains(feature.Id)) continue;
                        // CShells selects the winning scalar. Its text alone cannot distinguish e.g. 42 from "42".
                        var binding = inspection.BindingPreview.GetValueOrDefault(path);
                        var value = binding?.Source switch
                        {
                            ShellSettingSource.Feature => inline,
                            _ when Present(inline) => inline, // Authored nulls and empty containers can disappear in IConfiguration.
                            ShellSettingSource.Configuration => shellValue,
                            _ when !reset && Present(shellValue) => shellValue,
                            ShellSettingSource.Host => authored.GetValueOrDefault(path),
                            _ => shellOwnsFeatureSection ? default : authored.GetValueOrDefault(path)
                        };
                        if (value.ValueKind == JsonValueKind.String && binding is not null)
                        {
                            if (binding.Reference is { } alias)
                            {
                                if (binding.IsConditional && binding.GetValue() is null) continue;
                                value = authored.GetValueOrDefault($"{shell.Path}:Values:{alias}");
                            }
                            else if (binding.GetValue() is { } literal && literal != value.GetString())
                                value = JsonSerializer.SerializeToElement(literal);
                        }
                        var label = $"Shell '{shell.Key}' · {feature.DisplayName ?? feature.Id} · {setting.DisplayName ?? setting.Name}";
                        if (!Present(value) && setting.Required)
                            return $"{label} requires an authored value.";
                        if (setting.NonEmpty && (value.ValueKind == JsonValueKind.Null ||
                            value.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(value.GetString())))
                            return $"{label} requires a non-empty value.";
                        if (Present(value) && !Accepts(setting, value))
                            return $"{label} requires {Expected(setting)}.";
                    }
                }
            }
        }
        catch (Exception error) when (error is FormatException or InvalidOperationException)
        {
            return "Check shell settings JSON for duplicate keys, invalid Features syntax or invalid Values. Named values must be scalars.";
        }
        return null;
    }

    private static Dictionary<string, string> FeatureEntries(IConfigurationSection shell)
    {
        var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in shell.GetSection("Features").GetChildren())
        {
            if (!int.TryParse(entry.Key, out _))
                entries.Add(entry.Key.Trim(), entry.Path);
            else if (entry["Name"] is { } name)
                entries.Add(name.Trim(), entry.GetChildren().Any(child => child.Key.Equals("Settings", StringComparison.OrdinalIgnoreCase))
                    ? entry.GetSection("Settings").Path : entry.Path);
        }
        return entries;
    }

    private static void IndexValues(JsonElement element, string path, Dictionary<string, JsonElement> index)
    {
        if (path.Length > 0) index[path] = element;
        if (element.ValueKind == JsonValueKind.Object)
            foreach (var property in element.EnumerateObject())
                IndexValues(property.Value, path.Length == 0 ? property.Name : $"{path}:{property.Name}", index);
        else if (element.ValueKind == JsonValueKind.Array)
        {
            var i = 0;
            foreach (var item in element.EnumerateArray()) IndexValues(item, $"{path}:{i++}", index);
        }
    }

    private static string RuntimeInput(PackageFeatures.Feature feature, PackageFeatures.Setting setting, string source) =>
        $"{source} · {feature.DisplayName ?? feature.Id} · {setting.DisplayName ?? setting.Name} is supplied at runtime. Remove it from the build settings.";

    private static bool Present(JsonElement value) => value.ValueKind != JsonValueKind.Undefined;

    private static string Expected(PackageFeatures.Setting setting) => setting.JsonType switch
    {
        "integer" => "an integer in the supported range",
        "number" => "a finite number in the supported range",
        "array" => "a JSON array",
        "object" => "a JSON object",
        "boolean" => "a boolean",
        "string" => "valid text for this setting",
        _ => "a valid value"
    };

    private static bool Accepts(PackageFeatures.Setting setting, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null) return setting.Nullable != false;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText();
        return setting.JsonType switch
        {
            "integer" or "number" => value.ValueKind is JsonValueKind.String or JsonValueKind.Number &&
                Convertible(text!, ScalarType(setting.ClrType) ?? (setting.JsonType == "integer" ? typeof(long) : typeof(double))),
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False ||
                value.ValueKind == JsonValueKind.String && bool.TryParse(text, out _),
            "array" => value.ValueKind == JsonValueKind.Array,
            "object" => value.ValueKind == JsonValueKind.Object,
            "string" => value.ValueKind == JsonValueKind.String &&
                (ScalarType(setting.ClrType) is not { } type || Convertible(text!, type)),
            _ => true
        };
    }

    private static bool Convertible(string value, Type type)
    {
        try
        {
            return TypeDescriptor.GetConverter(type).ConvertFromInvariantString(value) switch
            {
                double number => double.IsFinite(number),
                float number => float.IsFinite(number),
                null => false,
                _ => true
            };
        }
        catch (Exception error) when (error is ArgumentException or FormatException or OverflowException or NotSupportedException)
        {
            return false;
        }
    }

    private static Type? ScalarType(string? type)
    {
        const string nullablePrefix = "System.Nullable`1[[";
        if (type?.StartsWith(nullablePrefix, StringComparison.Ordinal) == true)
            type = type[nullablePrefix.Length..].Split(',')[0];
        return type switch
        {
            "System.Byte" => typeof(byte),
            "System.SByte" => typeof(sbyte),
            "System.Int16" => typeof(short),
            "System.UInt16" => typeof(ushort),
            "System.Int32" => typeof(int),
            "System.UInt32" => typeof(uint),
            "System.Int64" => typeof(long),
            "System.UInt64" => typeof(ulong),
            "System.Single" => typeof(float),
            "System.Double" => typeof(double),
            "System.Decimal" => typeof(decimal),
            "System.Guid" => typeof(Guid),
            "System.TimeSpan" => typeof(TimeSpan),
            "System.DateTime" => typeof(DateTime),
            "System.DateTimeOffset" => typeof(DateTimeOffset),
            "System.Uri" => typeof(Uri),
            _ => null
        };
    }
}
