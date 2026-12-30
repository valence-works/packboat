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
        if (definition.Resources.FirstOrDefault(resource => resource.Kind != DatabaseProviders.Postgres.Id) is { } other)
            return $"This version needs {DatabaseProviders.Find(other.Kind)?.Name ?? other.Kind}. Packboat only offers PostgreSQL in Azure.";
        foreach (var service in definition.Services)
        {
            if (service.Path is null && service.Port is 80 or 443 or 36985)
                return $"{service.Name} listens on port {service.Port}, which Azure only offers to HTTP services. Set it to HTTP or use another port.";
            if (service.User is not null) return $"{service.Name} sets a user. Container Apps always uses the user of the image, so clear it in a new version.";
            if (KnownImages.KeepsDatabaseFile(service))
                return $"{service.Name} keeps its data in a SQLite file, and its image has no other database. In Azure an update runs two versions on that file at the same time, which can damage it. Use local Docker.";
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
    /// <param name="current">What serves now. A failed attempt after it may have left out a service or its database.</param>
    /// <returns>The release, without the secrets that have no value yet.</returns>
    public static AzureRelease Build(SavedDefinition saved, int? settings, string? site, AzureRelease? known, Guid environment, string domain,
        IReadOnlyDictionary<string, string> images, string? databaseHost = null, AzureRelease? current = null, ServiceScale[]? scales = null)
    {
        var definition = saved.Definition;
        var id = saved.Reference.Id;
        var services = new Dictionary<string, AzureService>();
        var passwords = Passwords(known, current) ?? [];
        foreach (var spec in ProvidersFirst(definition))
        {
            var serving = current?.Services.FirstOrDefault(service => service.Name == spec.Name);
            var before = known?.Services.FirstOrDefault(service => service.Name == spec.Name) ?? serving;
            // The version that serves signs in with this password, so a new version must never replace it.
            var stored = before?.Database is null ? serving : before;
            var links = definition.Connections.Where(link => link.Consumer == spec.Name && link.Binding is null)
                .Select(link => new AzureVariable(link.Variable, AzureApplication.Address(link, services[link.Provider], domain)));
            var scale = scales?.FirstOrDefault(scale => scale.Service == spec.Name);
            var size = scale?.Size ?? ServiceSize.Default;
            var app = before?.App ?? AzureApplication.AppName(environment, id, definition.Name, spec.Name);
            // A person's own secret must not get the value that Packboat made for a database under the same name.
            var typed = before?.Secrets.Where(secret => secret.Id != before.Database?.Password && secret.Id != before.Database?.Connection && secret.Id != before.Database?.Url && passwords.All(password => password.Id != secret.Id));
            var secrets = spec.Settings.Where(setting => setting.Asked).Select(setting => setting.Name);
            AzurePassword[] made = [.. spec.Settings.Where(setting => setting.Password is not null).Select(setting => new AzurePassword(setting.Name, setting.Password!))];
            AzureDatabase? database = null;
            if (definition.Connections.FirstOrDefault(link => link.Consumer == spec.Name && link.Binding is not null)?.Binding is { Names: var names } binding)
            {
                // PostgreSQL reads a name with a hyphen only in quotes.
                database = new(stored?.Database?.Name ?? app.Replace('-', '_'), names.Password, binding.ConnectionString, UrlSetting: names.Url);
                links = links.Concat(from setting in new (string? Name, string Value)[] { (names.Host, databaseHost!), (names.Name, database.Name), (names.User, database.Name) }
                    where setting.Name is not null select new AzureVariable(setting.Name, setting.Value));
            }
            var service = new AzureService(spec.Name, app, images[spec.Name],
                spec.Port, spec.Path is not null, spec.Readiness, spec.Name == site,
                [.. spec.Settings.Where(setting => !setting.Secret).Select(setting => new AzureVariable(setting.Name,
                    setting is { Address: true, Value: "" } && spec.Name == site ? AzureApplication.PublicAddress(app, domain) : setting.Value!)), .. links],
                [.. secrets.Select(name => typed?.FirstOrDefault(secret => secret.Name == name)).OfType<AzureSecret>(),
                    .. made.SelectMany(use => passwords.Where(password => password.Name == use.Password).Select(password => new AzureSecret(use.Setting, password.Id)))],
                spec.Mount is { } path ? new(path, before?.Folder?.Share ?? app) : null, database,
                scale?.Copies ?? 1, size.Cpu, size.Memory, spec.Command, made.Length > 0 ? made : null, spec.Path);
            services.Add(spec.Name, database is not null && stored?.Database is { Password: { } password, Connection: { } connection, Url: var url }
                ? service.SignsInWith(password, connection, url) : service);
        }
        return new(Guid.NewGuid(), saved.Reference, definition.Name, settings, [.. services.Values], passwords.Length > 0 ? passwords : null);
    }

    /// <summary>Every password that Packboat made for one application, whichever version needed it first.</summary>
    public static AzureSecret[]? Passwords(params AzureRelease?[] releases) =>
        releases.SelectMany(release => release?.Passwords ?? []).DistinctBy(password => password.Name).ToArray() is { Length: > 0 } made ? made : null;

    public static AzureSecretSlot[] Secrets(ApplicationDefinition definition, AzureRelease release) =>
        [.. from service in definition.Services from setting in service.Settings where setting.Asked
            select new AzureSecretSlot(service.Name, setting.Name, release.Services.Single(planned => planned.Name == service.Name).Secrets.Any(secret => secret.Name == setting.Name))];

    /// <summary>The names of what differs, never a value: "image", "settings", "secrets", "public address", "database", "kept folder", "start command", "copies", "size", "port or health check" or "first page".</summary>
    public static string[] Differences(AzureService before, AzureService after)
    {
        var changes = new List<string>();
        if (before.Image != after.Image) changes.Add("image");
        if (!before.Variables.ToHashSet().SetEquals(after.Variables)) changes.Add("settings");
        if (!before.Secrets.ToHashSet().SetEquals(after.Secrets) || !(before.Passwords ?? []).ToHashSet().SetEquals(after.Passwords ?? [])) changes.Add("secrets");
        if (before.Port != after.Port || before.Http != after.Http || before.Readiness != after.Readiness) changes.Add("port or health check");
        if ((before.Path ?? "/") != (after.Path ?? "/")) changes.Add("first page");
        if (before.Public != after.Public) changes.Add("public address");
        if (before.Database != after.Database) changes.Add("database");
        if (before.Folder != after.Folder) changes.Add("kept folder");
        if (!(before.Command ?? []).SequenceEqual(after.Command ?? [])) changes.Add("start command");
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
