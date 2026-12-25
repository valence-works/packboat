using System.Text.Json;

namespace Packboat.ThirdPartyNotices;

/// <summary>Finds the npm packages whose code ends up in the web app. Those are the ones that aren't development dependencies.</summary>
internal static class WebPackages
{
    internal static IReadOnlyList<Component> Read(string folder)
    {
        using var locked = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "package-lock.json")));
        var components = new List<Component>();
        foreach (var package in locked.RootElement.GetProperty("packages").EnumerateObject())
        {
            // The entry without a name is the web app itself.
            if (package.Name == "" || package.Value.TryGetProperty("dev", out var development) && development.GetBoolean()) continue;
            var name = package.Name[(package.Name.LastIndexOf("node_modules/", StringComparison.Ordinal) + "node_modules/".Length)..];
            var license = package.Value.TryGetProperty("license", out var value) ? value.GetString() : null;
            if (license is null || !Notices.Accepted.Contains(license))
                throw new NoticeException($"The npm package {name} has a license that nobody checked: {license ?? "none given"}. Read it before publishing the package.");
            var texts = Directory.EnumerateFiles(Path.Combine(folder, package.Name))
                .Where(file => Path.GetFileName(file).StartsWith("LICEN", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(file).StartsWith("NOTICE", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal).Select(File.ReadAllText).ToList();
            // Without its own file, nobody would see the copyright line that these licenses require.
            if (texts.Count == 0) throw new NoticeException($"The npm package {name} has no license file.");
            components.Add(new(name, package.Value.GetProperty("version").GetString()!, license, null, $"https://www.npmjs.com/package/{name}", texts, true));
        }
        return components;
    }
}
