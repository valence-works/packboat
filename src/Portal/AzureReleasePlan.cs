using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>A secret that this version needs. <paramref name="Saved"/> says whether this environment already has a value.</summary>
internal sealed record AzureSecretSlot(string Service, string Name, bool Saved);

/// <summary>Turns a saved version, with the values of one environment, into what runs on Container Apps.</summary>
internal static class AzureReleasePlan
{
    /// <summary>What Azure can't run yet, in words that say what to change.</summary>
    public static string? Problem(ApplicationDefinition definition)
    {
        if (definition.Resources.Length > 0) return "This version needs a database. Databases in Azure come in a later version of Packboat.";
        foreach (var service in definition.Services)
        {
            if (service.Mount is not null) return $"{service.Name} keeps files. File storage in Azure comes in a later version of Packboat.";
            if (service.Path is null && service.Port is 80 or 443 or 36985)
                return $"{service.Name} listens on port {service.Port}, which Azure only offers to HTTP services. Set it to HTTP or use another port.";
            if (service.User is not null) return $"{service.Name} sets a user. Container Apps always uses the user of the image, so clear it in a new version.";
        }
        return null;
    }

    /// <summary>HTTP services that no other service calls. With exactly one, Packboat proposes it as the public address.</summary>
    public static string? Site(ApplicationDefinition definition, AzureRelease? current) =>
        current is not null ? current.Services.FirstOrDefault(service => service.Public)?.Name is { } name && Sites(definition).Contains(name) ? name : null
            : definition.Services.Where(service => service.Path is not null && definition.Connections.All(link => link.Provider != service.Name)).ToArray()
                is [var only] ? only.Name : null;

    public static string[] Sites(ApplicationDefinition definition) => [.. definition.Services.Where(service => service.Path is not null).Select(service => service.Name)];

    /// <param name="known">The last release that Packboat tried in this environment. App names and secret values carry over from it.</param>
    /// <param name="images">The AMD64 image of each service.</param>
    /// <param name="scales">How many copies this environment runs, and how large.</param>
    /// <returns>The release, without the secrets that have no value yet.</returns>
    public static AzureRelease Build(SavedDefinition saved, int? settings, string? site, AzureRelease? known, Guid environment, string domain,
        IReadOnlyDictionary<string, string> images, ServiceScale[]? scales = null)
    {
        var definition = saved.Definition;
        var id = saved.Reference.Id;
        var services = new Dictionary<string, AzureService>();
        foreach (var spec in ProvidersFirst(definition))
        {
            var before = known?.Services.FirstOrDefault(service => service.Name == spec.Name);
            var links = definition.Connections.Where(link => link.Consumer == spec.Name)
                .Select(link => new AzureVariable(link.Variable, AzureApplication.Address(link, services[link.Provider], domain)));
            var scale = scales?.FirstOrDefault(scale => scale.Service == spec.Name);
            var size = scale?.Size ?? ServiceSize.Default;
            services.Add(spec.Name, new(spec.Name, before?.App ?? AzureApplication.AppName(environment, id, definition.Name, spec.Name), images[spec.Name],
                spec.Port, spec.Path is not null, spec.Readiness, spec.Name == site,
                [.. spec.Settings.Where(setting => !setting.Secret).Select(setting => new AzureVariable(setting.Name, setting.Value!)), .. links],
                [.. spec.Settings.Where(setting => setting.Secret).Select(setting => before?.Secrets.FirstOrDefault(secret => secret.Name == setting.Name)).OfType<AzureSecret>()],
                scale?.Copies ?? 1, size.Cpu, size.Memory));
        }
        return new(Guid.NewGuid(), saved.Reference, definition.Name, settings, [.. services.Values]);
    }

    public static AzureSecretSlot[] Secrets(ApplicationDefinition definition, AzureRelease release) =>
        [.. from service in definition.Services from setting in service.Settings where setting.Secret
            select new AzureSecretSlot(service.Name, setting.Name, release.Services.Single(planned => planned.Name == service.Name).Secrets.Any(secret => secret.Name == setting.Name))];

    /// <summary>The names of what differs, never a value: "image", "settings", "secrets", "public address", "copies", "size" or "port".</summary>
    public static string[] Differences(AzureService before, AzureService after)
    {
        var changes = new List<string>();
        if (before.Image != after.Image) changes.Add("image");
        if (!before.Variables.ToHashSet().SetEquals(after.Variables)) changes.Add("settings");
        if (!before.Secrets.ToHashSet().SetEquals(after.Secrets)) changes.Add("secrets");
        if (before.Port != after.Port || before.Http != after.Http || before.Readiness != after.Readiness) changes.Add("port or health check");
        if (before.Public != after.Public) changes.Add("public address");
        if (before.Copies != after.Copies) changes.Add("copies");
        if (before.Cpu != after.Cpu || before.Memory != after.Memory) changes.Add("size");
        return [.. changes];
    }

    // A validated definition has no cycles.
    private static IEnumerable<WorkloadSpec> ProvidersFirst(ApplicationDefinition definition)
    {
        var left = definition.Services.ToList();
        while (left.Count > 0)
        {
            var next = left.First(service => !definition.Connections.Any(link => link.Consumer == service.Name && left.Any(other => other.Name == link.Provider)));
            left.Remove(next);
            yield return next;
        }
    }
}
