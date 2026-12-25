using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Packboat.ThirdPartyNotices;

/// <summary>Finds the NuGet packages that a published .NET program contains, and their licenses.</summary>
internal static partial class NuGetPackages
{
    /// <summary>Packages with a license of their own instead of an SPDX identifier. Someone read each of them and found that Packboat may publish the package. A new version needs a new look.</summary>
    private static readonly Dictionary<string, string> Reviewed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Apache.Arrow/22.1.0"] = "Apache-2.0",
        ["SourceGear.sqlite3/3.50.4.5"] = "Public domain",
        // "Distributable Code": it may be published as part of an application. Only Windows uses it, so the Linux images don't contain it.
        ["Microsoft.Data.SqlClient.SNI.runtime/6.0.3"] = "Microsoft Software License Terms"
    };

    private static readonly Dictionary<string, string> LicenseAddresses = new()
    {
        ["https://github.com/mcintyre321/OneOf/blob/master/licence.md"] = "MIT",
        ["http://www.apache.org/licenses/LICENSE-2.0"] = "Apache-2.0"
    };

    internal static string DefaultFolder => Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } folder
        ? folder
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

    internal static IReadOnlyList<Component> Read(string depsFile, string packagesFolder)
    {
        using var deps = JsonDocument.Parse(File.ReadAllText(depsFile));
        var targets = deps.RootElement.GetProperty("targets").EnumerateObject().Select(target => target.Value).ToList();
        var components = new List<Component>();
        foreach (var library in deps.RootElement.GetProperty("libraries").EnumerateObject())
        {
            var type = library.Value.GetProperty("type").GetString();
            // A self-contained program also contains .NET itself.
            if (type is not ("package" or "runtimepack") || !targets.Any(target => ContainsFiles(target, library.Name))) continue;
            var separator = library.Name.IndexOf('/');
            var name = library.Name[..separator];
            if (type == "runtimepack") name = name["runtimepack.".Length..];
            components.Add(Describe(name, library.Name[(separator + 1)..], packagesFolder));
        }
        return components;
    }

    private static bool ContainsFiles(JsonElement target, string library) =>
        target.TryGetProperty(library, out var entry) &&
        new[] { "runtime", "runtimeTargets", "native", "resources" }.Any(kind => entry.TryGetProperty(kind, out var files) && files.EnumerateObject().Any());

    private static Component Describe(string name, string version, string packagesFolder)
    {
        var folder = Path.Combine(packagesFolder, name.ToLowerInvariant(), version.ToLowerInvariant());
        var manifest = Path.Combine(folder, $"{name.ToLowerInvariant()}.nuspec");
        if (!File.Exists(manifest)) throw new NoticeException($"{name} {version} is not in {packagesFolder}. Restore the packages first.");
        var metadata = XDocument.Load(manifest).Root!.Elements().First(element => element.Name.LocalName == "metadata");
        string? Value(string element) => metadata.Elements().FirstOrDefault(candidate => candidate.Name.LocalName == element)?.Value.Trim();

        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
            .Where(file => LicenseFile().IsMatch(Path.GetFileName(file))).Order(StringComparer.Ordinal).ToList();
        var license = metadata.Elements().FirstOrDefault(element => element.Name.LocalName == "license");
        var identifier = Reviewed.GetValueOrDefault($"{name}/{version}") ??
            (license?.Attribute("type")?.Value == "expression" ? license.Value.Trim() : LicenseAddresses.GetValueOrDefault(Value("licenseUrl") ?? ""));
        if (identifier is null || !Reviewed.ContainsKey($"{name}/{version}") && !Notices.Accepted.Contains(identifier))
            throw new NoticeException($"{name} {version} has a license that nobody checked: {identifier ?? license?.Value ?? Value("licenseUrl") ?? "none given"}. " +
                $"Read it first. If Packboat may publish the package, add it to {nameof(NuGetPackages)}.cs. Otherwise keep the package out of the published build.");
        return new(name, version, identifier, Value("copyright") is { Length: > 0 } copyright ? copyright : $"Copyright (c) {Value("authors")}",
            metadata.Elements().FirstOrDefault(element => element.Name.LocalName == "repository")?.Attribute("url")?.Value ?? Value("projectUrl"),
            files.Select(File.ReadAllText).ToList(), files.Any(file => !Path.GetFileName(file).Contains("notice", StringComparison.OrdinalIgnoreCase)));
    }

    [GeneratedRegex(@"^(licen[cs]e|copying|copyright|notice|third-?party-?notices?)([.-].*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex LicenseFile();
}
