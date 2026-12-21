using Nuplane.Portal.Persistence;
using static Nuplane.Portal.OciRuntimeEndpoints;

namespace Nuplane.Portal;

internal sealed partial class LocalDockerTarget
{
    public async Task<IResult> ReviewDefinitionAsync(Guid org, SavedDefinition saved, DeploymentInputs input, HttpContext http, CancellationToken ct)
    {
        var sources = await SourcesAsync(org, runner, db, config, ct);
        var draft = Bind(saved.Definition, input, sources, out var error);
        return draft is null ? Invalid(error!) : await ReviewCoreAsync(org, draft, http, ct, saved.Reference);
    }

    // Only the stored version can choose images, settings and connections. Deployment inputs fill named slots.
    internal static ApplicationDraft? Bind(ApplicationDefinition definition, DeploymentInputs input, OciSource[] sources, out string? error)
    {
        error = definition.Validate();
        if (error is not null) return null;
        error = "Provide exactly the requested secrets, volumes and resources.";
        if (input.Secrets is null || input.Storage is null || input.Resources is null ||
            input.Secrets.Length != definition.Services.Sum(s => s.Settings.Count(v => v.Secret)) ||
            input.Storage.Length != definition.Services.Count(s => s.Mount is not null) ||
            input.Resources.Length != definition.Resources.Length ||
            input.Secrets.Any(s => s is null) || input.Resources.Any(r => r is null) || input.Storage.Any(s => s is null))
            return null;
        var members = new List<ServiceDraft>();
        foreach (var service in definition.Services)
        {
            var image = service.Image;
            var source = sources.FirstOrDefault(s => s.Registry == image.Registry && s.Contains(image.Repository));
            if (source is null)
            {
                error = $"No authorized registry supplies the image for {service.Name}.";
                return null;
            }
            var settings = new List<ContainerVariable>();
            foreach (var variable in service.Settings)
            {
                var value = variable.Secret
                    ? input.Secrets.FirstOrDefault(v => v.Service == service.Name && v.Name == variable.Name)?.Value
                    : variable.Value;
                if (value is null || variable.Secret && string.IsNullOrWhiteSpace(value))
                {
                    error = $"Enter {variable.Name} for {service.Name}.";
                    return null;
                }
                settings.Add(new(variable.Name, value, variable.Secret));
            }
            string? volume = null;
            if (service.Mount is not null)
            {
                volume = input.Storage.FirstOrDefault(v => v.Service == service.Name)?.Name;
                if (!ContainerSettings.ValidVolumeName(volume)) return null;
            }
            var restart = service.Restart switch { "always" => "unless-stopped", "on-failure" => "on-failure", _ => "no" };
            members.Add(new(service.Name, new(source.Id, image.Repository, image.Digest, Guid.NewGuid(), service.Name,
                service.Port, service.Path, new(restart, service.User, volume, service.Mount, settings.ToArray())),
                ReadinessPath:service.Readiness));
        }
        var resources = new Dictionary<string, (string Service, int Port)>();
        foreach (var slot in definition.Resources)
        {
            var choice = input.Resources.FirstOrDefault(r => r.Requirement == slot.Name);
            var provider = DatabaseProviders.Find(slot.Kind);
            if (choice is null || provider is null || !ContainerSettings.ValidService(choice.Service) ||
                members.Any(s => s.Service == choice.Service) || choice.ExistingId == Guid.Empty ||
                (choice.ExistingId is null) == (choice.Password is null))
            {
                error = $"Choose a compatible resource for {slot.Name}.";
                return null;
            }
            resources.Add(slot.Name, (choice.Service, provider.Port));
            members.Add(new(choice.Service, null, choice.ExistingId, Resource:choice.Password is { } password ?
                new(slot.Kind, password) : null, RequiredKind:slot.Kind));
        }
        var links = definition.Connections.Select(e => e.Binding is { } b
            ? new ApplicationConnection(e.Consumer, resources[e.Provider].Service, e.Variable, e.Format,
                resources[e.Provider].Port, new(b.Scope, b.Prefix))
            : new ApplicationConnection(e.Consumer, e.Provider, e.Variable, e.Format, e.Port)).ToArray();
        error = null;
        return new(definition.Name, members.ToArray(), links);
    }
}
