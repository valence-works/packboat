using System.Text;

namespace Packboat.ThirdPartyNotices;

/// <summary>Something that a published build contains and Valence Works did not write for Packboat.</summary>
/// <param name="License">An SPDX identifier, or a short description when the license has none.</param>
/// <param name="Texts">The license and notice files that came with it, unchanged.</param>
/// <param name="HasLicenseText">Whether <paramref name="Texts"/> holds the license. If not, the standard text is added.</param>
internal sealed record Component(string Name, string Version, string License, string? Copyright, string? Source, IReadOnlyList<string> Texts, bool HasLicenseText);

/// <summary>A component can't be published as it is. The message says what to do.</summary>
internal sealed class NoticeException(string message) : Exception(message);

internal static class Notices
{
    /// <summary>Licenses that allow Packboat to publish the component, with the standard text in this project.</summary>
    internal static readonly IReadOnlySet<string> Accepted = new HashSet<string> { "MIT", "Apache-2.0", "BSD-3-Clause" };

    internal static string Write(IEnumerable<Component> components)
    {
        var texts = new List<string>();
        var list = new StringBuilder();
        foreach (var component in components.OrderBy(component => component.Name, StringComparer.OrdinalIgnoreCase).ThenBy(component => component.Version, StringComparer.Ordinal))
        {
            var own = component.Texts.Select(Normalize).ToList();
            if (!component.HasLicenseText) own.Insert(0, Normalize(Text(component.License)));
            var numbers = own.Select(text =>
            {
                // Many packages carry the same file, so each text is printed once.
                var index = texts.IndexOf(text);
                if (index < 0) { index = texts.Count; texts.Add(text); }
                return index + 1;
            }).Distinct().Order();
            list.Append($"{component.Name} {component.Version}".TrimEnd()).Append('\n');
            if (component.Copyright is { Length: > 0 } copyright) list.Append($"  {copyright}\n");
            if (component.Source is { Length: > 0 } source) list.Append($"  {source}\n");
            list.Append($"  License: {component.License}. See {string.Join(", ", numbers.Select(number => $"[{number}]"))}\n\n");
        }

        var result = new StringBuilder($"""
            THIRD-PARTY NOTICES

            Packboat is available under the MIT license. It contains the components below, which have their own licenses.
            The numbers refer to the texts after the list.
            In an image, the licenses of .NET are in /usr/share/dotnet, and those of its other programs in /usr/share/doc.


            """.ReplaceLineEndings("\n")).Append(list);
        for (var i = 0; i < texts.Count; i++)
            result.Append($"{new string('=', 80)}\n[{i + 1}]\n\n{texts[i]}\n\n");
        return result.ToString();
    }

    internal static string Text(string name)
    {
        using var stream = typeof(Notices).Assembly.GetManifestResourceStream(name) ?? throw new NoticeException($"tools/ThirdPartyNotices/texts has no {name}.txt.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string Normalize(string text) => text.ReplaceLineEndings("\n").Trim('\n', ' ', '\t', '\uFEFF');
}
