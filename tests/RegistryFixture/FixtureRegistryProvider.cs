using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;

// This test executable links the real job worker but contains no Pulumi or Azure provisioning implementation.
internal sealed class FixtureRegistryProvider(IConfiguration configuration, FixtureHostedTarget hosted) : ICloudProvider
{
    private readonly string calls = configuration["Fixture:Calls"] ?? throw new InvalidOperationException("Set the fixture call journal.");
    public string Name => "azure";

    public async Task<(string Plan, CloudPreview Summary)> PreviewRegistryAsync(CloudConnection connection, RegistryProvisionInput input, CancellationToken ct)
    {
        await RecordAsync("preview", input.RegistryName, ct);
        if (input.RegistryName == "pbpreviewfailure") throw new CloudOperationException("Fixture rejected the registry preview.");
        return (Plan(connection, input), new(new Dictionary<string, int> { ["Create"] = 2 }));
    }

    public async Task<RegistryProvisionResult> ProvisionRegistryAsync(CloudConnection connection, RegistryProvisionInput input,
        Guid operation, string plan, CancellationToken ct)
    {
        await RecordAsync("apply", input.RegistryName, ct);
        if (plan != Plan(connection, input)) throw new CloudOperationException("The saved fixture plan does not match the reviewed registry.");
        if (input.RegistryName == "pbapplyfailure") throw new CloudOperationException("Fixture rejected registry creation.");
        var target = connection.Scope.RegistryTarget(input.RegistryName) ?? throw new InvalidOperationException("Invalid fixture target.");
        var host = input.RegistryName == "pbhostedregistry" ? configuration["Workspace:DevelopmentRegistry"] : target.Host;
        return new(host ?? throw new InvalidOperationException("Set the fixture development registry."), target.Id);
    }

    public async Task<(string Plan, CloudPreview Summary)> PreviewEnvironmentAsync(CloudConnection connection, EnvironmentProvisionInput input, CancellationToken ct)
    {
        await RecordAsync("preview environment", input.Name, ct);
        if (input.Name == "Refused") throw new CloudOperationException("Fixture rejected the environment preview.");
        var names = AzureEnvironmentNames.For(input.Name, input.EnvironmentId);
        return (Plan(connection, input), new(new Dictionary<string, int> { ["Create"] = 3 },
            [new("Private network", names.Network), new("Container Apps environment", names.Environment), new("Key Vault for secrets", names.Vault), .. input.Postgres ? new CloudPreviewResource[] { new("PostgreSQL server", names.Databases) } : []]));
    }

    public async Task<AzureEnvironment> ProvisionEnvironmentAsync(CloudConnection connection, EnvironmentProvisionInput input,
        Guid operation, string plan, CancellationToken ct)
    {
        await RecordAsync("apply environment", input.Name, ct);
        if (plan != Plan(connection, input)) throw new CloudOperationException("The saved fixture plan does not match the reviewed environment.");
        if (input.Name == "Interrupted" && !File.Exists(calls + ".repaired"))
        {
            await File.WriteAllTextAsync(calls + ".repaired", "", ct);
            throw new CloudOperationException("Fixture stopped halfway through creating the environment.");
        }
        if (input is { Name: "Oversized", Postgres: true }) throw new CloudOperationException("Fixture has no PostgreSQL server of this size.");
        var id = connection.Scope.EnvironmentTarget(input.Name, input.EnvironmentId).Id;
        return new(id, "fixture.westus.azurecontainerapps.io", id + "/network", id + "/logs", "https://fixture.vault.azure.net/", id + "/apps", Guid.NewGuid(),
            // One environment stands for those from before file storage.
            input.Name.Equals("Staging", StringComparison.OrdinalIgnoreCase) ? null : AzureEnvironmentNames.For(input.Name, input.EnvironmentId).Files,
            input.Postgres ? new("fixture.postgres.database.azure.com", id + "/setup", Guid.NewGuid(), "setup") : null);
    }

    public Task<DeploymentResult> DeployAsync(CloudConnection connection, DeploymentInput input, Guid operation, CancellationToken ct) =>
        hosted.DeployAsync(connection, input, operation, ct);

    /// <summary>Follows the real order without Azure. A setting FIXTURE=fail makes its service unhealthy.</summary>
    public async Task<AzureApplicationProgress> RollOutAsync(CloudConnection connection, AzureEnvironment environment, AzureApplicationInput input,
        Func<AzureApplicationProgress, Task> report, RolloutOutput output, CancellationToken ct)
    {
        await RecordAsync($"{input.Action.ToString().ToLowerInvariant()} application", PortalJson.Encode(input), ct);
        if (input.Release is null) return new([.. input.Current!.Services.Select(service => new AzureServiceProgress(service.Name, AzureServiceState.Stopped))]);
        AzureApplicationProgress All(AzureServiceState state) => new([.. input.Release.Services.Select(service => new AzureServiceProgress(service.Name, state, SinceUtc: DateTime.UtcNow))]);
        if (!input.Replace && input.Release.Services.Any(service => service.Variables.Contains(new("FIXTURE", "edited"))))
        {
            await report(All(AzureServiceState.Waiting) with { Changed = [input.Release.Services[0].Name] });
            throw new CloudOperationException("Somebody changed the application in Azure outside Packboat. Nothing was changed.");
        }
        await report(All(AzureServiceState.Starting));
        void Say(AzureService service, OutputSource source, string text, bool problem = false) => output.Add(service.Name, new(DateTime.UtcNow, source, text, problem));
        foreach (var service in input.Release.Services)
        {
            Say(service, OutputSource.Azure, "Pulling image " + service.Image.Split('@')[0]);
            Say(service, OutputSource.Program, service.Name + " listens on port " + service.Port);
        }
        await Task.Delay(TimeSpan.FromSeconds(3), ct);
        // A test looks at a deployment that goes on, for as long as it needs. It can also write how the first service does.
        for (var last = ""; File.Exists(calls + ".hold"); await Task.Delay(100, ct))
        {
            if (await File.ReadAllTextAsync(calls + ".hold", ct) is not { Length: > 0 } detail || detail == last) continue;
            last = detail;
            var all = All(AzureServiceState.Starting);
            await report(all with { Services = [.. all.Services.Select(service => service.Service == "web" ? service with { Detail = detail } : service)] });
        }
        if (input.Release.Services.FirstOrDefault(service => service.Variables.Contains(new("FIXTURE", "fail"))) is { } broken)
        {
            await report(new([.. input.Release.Services.Select(service => service == broken
                ? new AzureServiceProgress(service.Name, AzureServiceState.Failed, "Exit code 134.") : new(service.Name, AzureServiceState.Healthy))]));
            Say(broken, OutputSource.Program, "No value for QUEUE");
            Say(broken, OutputSource.Packboat, "Exit code 134.", problem: true);
            throw new CloudOperationException($"{broken.Name} did not become healthy. Exit code 134. The previous version keeps serving.");
        }
        var site = input.Release.Services.FirstOrDefault(service => service.Public);
        return All(AzureServiceState.Serving) with { Address = site is null ? null : $"https://{site.App}.{environment.Domain}/" };
    }

    /// <summary>Everything is ready, unless the file next to the call journal says otherwise about a service.</summary>
    public async Task<ServiceObservation[]> ObserveAsync(CloudConnection connection, AzureEnvironment environment, AzureRelease release, CancellationToken ct)
    {
        var broken = File.Exists(calls + ".health") ? PortalJson.Decode<ServiceObservation[]>(await File.ReadAllTextAsync(calls + ".health", ct)) : [];
        var seen = release.Services.Select(service => new ServiceObservation(service.Name, service.Copies, []));
        if (release.Services.Any(service => service.Database is not null)) seen = seen.Append(new(ServiceObservation.DatabaseServer, 1, []));
        return [.. seen.Select(service => broken.FirstOrDefault(row => row.Service == service.Service) ?? service)];
    }

    public async Task<bool?> MailAsync(CloudConnection connection, AzureEnvironment environment, Guid environmentId, string name, MailRule? rule, CancellationToken ct)
    {
        if (rule?.Email.StartsWith("refused@", StringComparison.Ordinal) == true) throw new CloudOperationException("Fixture refused this address.");
        await RecordAsync(rule is null ? "mail off" : "mail on", rule is null ? name : PortalJson.Encode(rule), ct);
        // Somebody must enter the code that Azure sent there.
        return rule is null ? null : !rule.Email.StartsWith("new@", StringComparison.Ordinal) || File.Exists(calls + ".confirmed");
    }

    private static string Plan<T>(CloudConnection connection, T input) => PortalJson.Encode(new { connection.Id, connection.ScopeHash, input });
    private Task RecordAsync(string action, string registry, CancellationToken ct) =>
        File.AppendAllTextAsync(calls, $"{action} {registry}\n", ct);
}
