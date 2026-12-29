using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;

namespace Nuplane.Portal;

/// <summary>A template as an organization sees it.</summary>
/// <param name="Version">The version of the organization, or 0 for one that comes with Packboat.</param>
/// <param name="Content">What the file says. Null when this Packboat can't read it, for example because a newer one saved it.</param>
/// <param name="Problem">Why Packboat can't read it.</param>
internal sealed record OfferedTemplate(string Name, TemplateSource Source, string File, int Version, DateTime? SavedUtc, ReadApplication? Content, string? Problem = null)
{
    public string Title => Content?.Definition.Name ?? Name;
    public TemplateDetails Details => Content?.Template ?? new(null, null, null, []);

    /// <summary>What an application that is made from it remembers.</summary>
    public TemplateOrigin Origin => new(Name, Title, Source == TemplateSource.Organization ? "organization" : "packboat", Details.Ask,
        (Content?.Definition.Services ?? []).Select(service => (service.Name, Open: service.Settings.Where(setting => !setting.Secret && setting.Value is null).Select(setting => setting.Name).ToArray()))
            .Where(service => service.Open.Length > 0).ToDictionary(service => service.Name, service => service.Open));
}

/// <summary>Finds templates: those of an organization, and those that come with Packboat. The first replace the second when they have the same name.</summary>
internal static class ApplicationTemplates
{
    private const string Folder = "Templates.";

    /// <summary>What comes with this Packboat. The name of the file is the short name.</summary>
    public static readonly IReadOnlyList<OfferedTemplate> BuiltIn = [.. typeof(ApplicationTemplates).Assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(Folder, StringComparison.Ordinal)).Order(StringComparer.Ordinal).Select(name =>
        {
            using var reader = new StreamReader(typeof(ApplicationTemplates).Assembly.GetManifestResourceStream(name)!);
            var file = reader.ReadToEnd();
            return new OfferedTemplate(Path.GetFileNameWithoutExtension(name[Folder.Length..]), TemplateSource.Packboat, file, 0, null, ApplicationFile.Read(file));
        })];

    public static async Task<List<OfferedTemplate>> ReadAsync(PortalDb db, Guid organization, CancellationToken ct)
    {
        var own = (await db.ApplicationTemplates.AsNoTracking().Where(row => row.OrganizationId == organization && row.File != null).ToListAsync(ct)).ConvertAll(Offer);
        return [.. own.Concat(BuiltIn.Where(row => own.TrueForAll(other => other.Name != row.Name))).OrderBy(row => row.Title, StringComparer.OrdinalIgnoreCase).ThenBy(row => row.Name, StringComparer.Ordinal)];
    }

    public static async Task<OfferedTemplate?> FindAsync(PortalDb db, Guid organization, string name, CancellationToken ct) =>
        await db.ApplicationTemplates.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Name == name && row.File != null, ct) is { } own
            ? Offer(own) : BuiltIn.FirstOrDefault(row => row.Name == name);

    // One file that can't be read must not hide the others.
    public static OfferedTemplate Offer(ApplicationTemplate row)
    {
        var saved = new OfferedTemplate(row.Name, TemplateSource.Organization, row.File!, row.Version, row.SavedUtc, null);
        try { return saved with { Content = ApplicationFile.Read(row.File) }; }
        catch (ApplicationFileException problem) { return saved with { Problem = problem.Message }; }
    }

    /// <summary>Makes the file of a template from an application that exists. What it asks for loses its value.</summary>
    public static string Write(Persistence.ApplicationDefinition definition, WriteTemplate input)
    {
        static string? Filled(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        var ask = input.Ask ?? [];
        var services = definition.Services.Select(service => service with
        {
            Settings = [.. service.Settings.Select(setting => ask.GetValueOrDefault(service.Name)?.ContainsKey(setting.Name) == true ? setting with { Value = null } : setting)]
        });
        var words = ask.ToDictionary(service => service.Key, service => (service.Value ?? []).Where(setting => Filled(setting.Value) is not null).ToDictionary(setting => setting.Key, setting => Filled(setting.Value)!));
        var file = ApplicationFile.Write(definition with { Name = Filled(input.Name) ?? definition.Name, Services = [.. services] },
            new(Filled(input.Summary), Filled(input.Category), Filled(input.Website), words));
        return ApplicationFile.Read(file).Problem() is { } problem ? throw problem : file;
    }

    /// <summary>The application that somebody gets: with their answers, and without questions that they left open.</summary>
    public static (ReadApplication? Application, Refusal? Refusal) Fill(ReadApplication template, UseTemplate choices)
    {
        static (ReadApplication?, Refusal?) Wrong(string message) => (null, Refusal.Invalid("invalid-answer", message));
        var definition = template.Definition;
        foreach (var name in (choices.Answers?.Keys ?? Enumerable.Empty<string>()).Concat(choices.Images?.Keys ?? Enumerable.Empty<string>()))
            if (!definition.Services.Any(service => service.Name == name)) return Wrong($"The template has no service {name}. It has {string.Join(", ", definition.Services.Select(service => service.Name))}.");
        var services = new List<WorkloadSpec>();
        foreach (var service in definition.Services)
        {
            var answers = choices.Answers?.GetValueOrDefault(service.Name) ?? [];
            foreach (var (name, value) in answers)
                switch (Array.Find(service.Settings, setting => setting.Name == name))
                {
                    case null: return Wrong($"{service.Name} has no setting {name}.");
                    case { Password: not null }: return Wrong($"Packboat makes the password for {name}. Leave it out.");
                    case { Secret: true }: return Wrong($"{name} is a secret. Leave it out and send it when you deploy.");
                    case { Value: not null }: return Wrong($"{name} has a value in the template. Change it in the application afterwards.");
                    case var _ when !SettingSpec.Accepts(value): return Wrong($"Use up to 2048 characters on one line for {name}.");
                }
            var filled = service with { Settings = [.. service.Settings.Select(setting => answers.TryGetValue(setting.Name, out var value) ? setting with { Value = value } : setting)] };
            if (choices.Images?.TryGetValue(service.Name, out var image) == true)
                try { (var identity, var tag) = ApplicationFile.Image(image ?? ""); filled = filled with { Image = identity, Tag = tag }; }
                catch (ApplicationFileException problem) { return (null, Refusal.Invalid("invalid-image", problem.Message)); }
            services.Add(filled);
        }
        // The lines are those of the template, and somebody who uses it doesn't see that file.
        return (new(definition with { Name = choices.Title?.Trim() ?? definition.Name, Services = [.. services] }, new Dictionary<string, long>()), null);
    }
}
