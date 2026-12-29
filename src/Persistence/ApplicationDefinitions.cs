using System.Text.Json.Serialization;

namespace Nuplane.Portal.Persistence;

// The primary key also arbitrates concurrent appends to the same parent version.
public sealed class ApplicationVersion
{
    public Guid OrganizationId { get; init; }
    public Guid DefinitionId { get; init; }
    public int Version { get; init; }
    public required string Name { get; init; }
    public required string Document { get; init; }
    // Where the canvas shows each service. Moving a block never changes the version itself.
    public string? Layout { get; set; }
    // The template that the application was made from. Every later version keeps it.
    public string? Origin { get; init; }
    public DateTime CreatedUtc { get; init; }
}

public sealed record DefinitionReference(Guid Id, int Version);
public sealed record SavedDefinition(DefinitionReference Reference, ApplicationDefinition Definition,
    Dictionary<string, CanvasPosition>? Layout = null, TemplateOrigin? Origin = null);

public sealed record CanvasPosition(int X, int Y)
{
    public bool IsValid() => X is >= 0 and <= 20000 && Y is >= 0 and <= 20000;
}

// A version with the values of one destination filled in. SettingsVersion is null when only defaults apply.
public sealed record DeployableDefinition(SavedDefinition Saved, ResolvedSetting[] Values, int? SettingsVersion);

// Pin the source manifest (possibly multi-platform). Each target resolves its platform at review.
public sealed record ImageIdentity(string Registry, string Repository, string Digest);
// An ordinary setting without a value has no default. Each environment must supply one.
/// <param name="Password">The name of a password that Packboat makes for this secret. Settings with the same name here get the same password.</param>
/// <param name="Address">Whether an environment with public addresses puts the one of the service here, for as long as the value is empty.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SettingSpec(string Name, bool Secret, string? Value = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Password = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Address = false)
{
    /// <summary>Whether somebody has to give the value when they deploy.</summary>
    [JsonIgnore] public bool Asked => Secret && Password is null;
    public static bool Accepts(string? value) => value is { Length: <= 2048 } && !value.Any(char.IsControl);
}
/// <param name="Command">What the container starts with, if it isn't what the image says. See <see cref="StartCommand"/>.</param>
/// <param name="Tag">The tag that pointed at <paramref name="Image"/> when somebody chose it. Only the digest decides what runs.</param>
public sealed record WorkloadSpec(string Name, ImageIdentity Image, SettingSpec[] Settings, int? Port = null,
    string? Path = null, string? Readiness = null, string? Mount = null, string? User = null, string Restart = "never", string? Tag = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? Command = null);
public sealed record ResourceSpec(string Name, string Kind);
/// <param name="ConnectionString">A setting that gets the complete .NET connection string, for a program that can't put one together itself.</param>
/// <param name="Into">The settings that the program reads, if their names don't share a prefix. Then the prefix is empty.</param>
public sealed record DatabaseIntent(string Prefix, string Scope, string? ConnectionString = null, DatabaseNames? Into = null)
{
    [JsonIgnore] public DatabaseNames Names => Binding.Names;
    [JsonIgnore] public ResourceBinding Binding => new(Scope, Prefix) { ConnectionString = ConnectionString, Into = Into };
}
public sealed record LinkSpec(string Consumer, string Provider, string Variable, string Format, int? Port, DatabaseIntent? Binding = null);
/// <param name="Member">The service or the database it is about, if it is about one.</param>
/// <param name="Part">What of that service: a word of the application file, or a <see cref="Setting"/>.</param>
public sealed record DefinitionProblem(string Message, string? Member = null, string? Part = null)
{
    /// <summary>A setting can have the same name as a word of the file, such as path.</summary>
    public static string Setting(string name) => "$" + name;
}
public sealed record ApplicationDefinition(string Name, WorkloadSpec[] Services, ResourceSpec[] Resources, LinkSpec[] Connections)
{
    public string? Validate() => FindProblem()?.Message;

    /// <summary>The first thing that is wrong, and where. A file can then name the line.</summary>
    public DefinitionProblem? FindProblem()
    {
        if (Name is not { Length: > 0 and <= 80 } || Name != Name.Trim() || Name.Any(char.IsControl))
            return new("Enter an application name of up to 80 characters.");
        if (Services is not { Length: > 0 and <= ContainerApplication.MaxMembers } || Resources is null ||
            Services.Length + Resources.Length > ContainerApplication.MaxMembers || Connections is not { Length: <= 256 })
            return new("Use 1–32 services and resources and at most 256 connections.");

        var names = new HashSet<string>();
        var keys = new Dictionary<string, HashSet<string>>();
        foreach (var service in Services)
        {
            if (service is null || !ContainerSettings.ValidService(service.Name) || !names.Add(service.Name))
                return new("Use unique service names with lowercase letters, digits and hyphens.", service?.Name);
            DefinitionProblem Wrong(string message, string part) => new(message, service.Name, part);
            if (service.Image is not { Registry.Length: > 0 and <= 255, Repository: not null, Digest: not null } image ||
                !(OciSources.IsRegistryHost(image.Registry) || OciSources.Local(image.Registry)) ||
                !WorkspaceAddresses.IsRepository(image.Repository) || !ContainerRegistryReleases.IsDigest(image.Digest))
                return Wrong("Inspect each image to pin its manifest before saving.", "image");
            if (service.Tag is not null && !OciSources.IsTag(service.Tag)) return Wrong($"Check the image tag of {service.Name}.", "image");
            if (service.Port is < 1 or > 65535) return Wrong($"Use a port from 1 to 65535 for {service.Name}.", "port");
            if (service.Path is not null && (service.Port is null || !ValidPath(service.Path)))
                return Wrong($"The path of {service.Name} needs a port, and starts with one /.", "path");
            if (service.Readiness is { } check && (service.Path is null || !ValidPath(check) || check.Length > 240 || check.Contains('?') || check.Contains('#')))
                return Wrong($"The health path of {service.Name} starts with one / and has no ? or #. The service also needs a path.", "health");
            if (service.Mount is not null && !ContainerSettings.ValidMount(service.Mount))
                return Wrong($"Use a complete folder for {service.Name}, such as /app/data. The names in it start with a letter, a digit or _, so not with a dot.", "folder");
            if (service.Restart is not ("never" or "on-failure" or "always")) return Wrong($"Check the restart setting of {service.Name}.", "restart");
            if (!ContainerSettings.ValidUser(service.User)) return Wrong($"Use a name or a number for the user of {service.Name}.", "user");
            if (StartCommand.Problem(service.Command) is { } start) return Wrong($"Check the command of {service.Name}. {start}", "command");
            var variables = keys[service.Name] = [];
            if (service.Settings is not { Length: <= MaxSettings }) return Wrong($"Use at most {MaxSettings} settings for {service.Name}.", "settings");
            foreach (var setting in service.Settings)
                if (setting is null || !ContainerSettings.ValidKey(setting.Name) || !variables.Add(setting.Name) ||
                    setting.Value is not null && (setting.Secret || !SettingSpec.Accepts(setting.Value)))
                    return Wrong($"Check the settings for {service.Name}. Use each name once, and save only the names of secrets.", setting?.Name is { } key ? DefinitionProblem.Setting(key) : "settings");
                else if (setting.Password is { } password && (!setting.Secret || !ContainerSettings.ValidService(password)))
                    return Wrong($"Use lowercase letters, digits and hyphens for the name of the password that {setting.Name} gets.", DefinitionProblem.Setting(setting.Name));
                else if (setting.Address && (setting.Secret || setting.Value is null))
                    return Wrong($"{setting.Name} gets the public address, so it can’t be a secret and needs a default. Leave that empty to let Packboat fill it in.", DefinitionProblem.Setting(setting.Name));
            if (service.Settings.Count(setting => setting.Address) is var addressed && addressed > 0 && service.Path is null)
                return Wrong($"Only an HTTP service gets a public address. Give {service.Name} a path, or don’t name a setting for its address.", "address");
            if (addressed > 1) return Wrong($"Only one setting of {service.Name} can get its public address.", "address");
        }
        foreach (var resource in Resources)
            if (resource is null || !ContainerSettings.ValidService(resource.Name) || !names.Add(resource.Name) ||
                !ContainerSettings.ValidService(resource.Kind))
                return new("Give each required resource a unique name and a kind.", resource?.Name);

        var dependencies = Services.ToDictionary(s => s.Name, _ => new HashSet<string>());
        var bound = new HashSet<string>();
        foreach (var edge in Connections)
        {
            if (edge is null || !new ApplicationConnection(edge.Consumer, edge.Provider, edge.Variable, edge.Format, edge.Port).IsValid() ||
                !keys.TryGetValue(edge.Consumer, out var variables) || !names.Contains(edge.Provider))
                return new("Connect a service to a different service or required resource.", edge?.Consumer, edge?.Variable is { } name ? DefinitionProblem.Setting(name) : null);
            DefinitionProblem Wrong(string message) => new(message, edge.Consumer, edge.Binding is null ? DefinitionProblem.Setting(edge.Variable) : "database");
            dependencies[edge.Consumer].Add(edge.Provider);
            if (edge.Binding is { } binding)
            {
                if (keys.ContainsKey(edge.Provider) || !bound.Add(edge.Consumer) || edge.Format != "host" || edge.Port is not null ||
                    !(binding with { ConnectionString = null, Into = null }).Binding.ValidInput() || binding.Into is not null && binding.Prefix != "")
                    return Wrong("Use one scoped database per service with an unused variable prefix.");
                var postgres = Resources.First(r => r.Name == edge.Provider).Kind == DatabaseProviders.Postgres.Id;
                if (binding.Into is { } into)
                {
                    if (into.All.FirstOrDefault(name => !ContainerSettings.ValidKey(name)) is { } odd) return Wrong($"“{odd}” can’t be the name of a setting. Use letters, digits and underscores.");
                    if ((into.Password ?? into.Url ?? binding.ConnectionString) is null) return Wrong($"{edge.Consumer} can’t sign in without a password. Name the setting for the password or the url.");
                    if (into.Url is not null && !postgres) return Wrong("Only PostgreSQL offers a complete url.");
                }
                if (edge.Variable != binding.Names.First) return Wrong("Use one scoped database per service with an unused variable prefix.");
                if (binding.Names.All.FirstOrDefault(name => !variables.Add(name)) is { } taken)
                    return Wrong($"{edge.Consumer} already has a setting {taken}. Remove it, or use another one for the database.");
                if (binding.ConnectionString is { } whole)
                {
                    if (!postgres) return Wrong("Only PostgreSQL offers a complete connection string.");
                    if (!ContainerSettings.ValidKey(whole)) return Wrong("The setting for the connection string needs a name with only letters, digits and underscores, up to 128 characters.");
                    if (!variables.Add(whole)) return Wrong($"{edge.Consumer} already has a setting {whole}. Remove it, or use another one for the connection string.");
                }
            }
            else if (!keys.ContainsKey(edge.Provider) || !variables.Add(edge.Variable))
                return Wrong("Use a unique setting for each service connection. Database requirements need a scoped binding.");
            if (variables.Count > MaxSettings) return Wrong($"Use at most {MaxSettings} settings per service including connections.");
        }
        if (Resources.FirstOrDefault(r => !Connections.Any(e => e.Provider == r.Name)) is { } unused)
            return new("Connect every required resource to a service.", unused.Name);
        while (dependencies.Count > 0)
        {
            var next = dependencies.FirstOrDefault(d => !d.Value.Any(dependencies.ContainsKey)).Key;
            if (next is null) return new("The connections form a cycle.", InCycle(dependencies));
            dependencies.Remove(next);
        }
        return null;
    }

    // Everything that is left depends on a cycle, and not all of it is part of one. Following the connections always ends in one.
    private static string InCycle(Dictionary<string, HashSet<string>> dependencies)
    {
        var (name, seen) = (dependencies.Keys.First(), new HashSet<string>());
        while (seen.Add(name)) name = dependencies[name].First(dependencies.ContainsKey);
        return name;
    }

    private const int MaxSettings = 24;

    private static bool ValidPath(string path) => path.Length is > 0 and <= 300 && path.StartsWith('/') &&
        !path.StartsWith("//", StringComparison.Ordinal) && !path.Contains('\\') && !path.Any(char.IsControl);
}
