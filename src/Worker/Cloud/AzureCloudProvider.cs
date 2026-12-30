using System.Collections.Concurrent;

using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;
using Pulumi;
using Pulumi.Automation;
using AzureProvider = Pulumi.Azure;

namespace Nuplane.Portal.Worker;

internal sealed class AzureCloudProvider(HttpClient http, AzureCloudAuthentication authentication, PulumiStacks stacks, ILogger<AzureCloudProvider> logger) : ICloudProvider
{
    public string Name => "azure";
    private const string WriterRole = "2a1e307c-b015-4ebd-883e-5b7698a07328";
    private const string ReaderRole = "b93aa761-3e63-49ed-ac28-beffa264f7ac";
    private readonly AzureContainerApp app = new(http);
    // A check runs every minute, so it can't sign in each time.
    private readonly ConcurrentDictionary<string, CachedCredential> observers = new();
    private readonly AzureEnvironmentState environments = new(http, TimeSpan.FromSeconds(10));

    public async Task<(string Plan, CloudPreview Summary)> PreviewRegistryAsync(CloudConnection connection, RegistryProvisionInput input, CancellationToken ct)
    {
        if (connection.AzureScope().ContainerApp is { } target)
            await app.TargetAsync(connection.AzureScope(), target, authentication.Credential(connection), ct);

        return await stacks.PreviewAsync(RegistryStack(connection, input), ct);
    }

    public async Task<RegistryProvisionResult> ProvisionRegistryAsync(CloudConnection connection, RegistryProvisionInput input,
        Guid operation, string plan, CancellationToken ct)
    {
        if (connection.AzureScope().ContainerApp is { } target)
            await app.TargetAsync(connection.AzureScope(), target, authentication.Credential(connection), ct);

        var output = await stacks.ApplyAsync(RegistryStack(connection, input), operation, plan, ct);
        var result = new RegistryProvisionResult(output("registryHost"), output("registryId"));
        if (result.Host != input.RegistryName + ".azurecr.io" ||
            !result.ResourceId.Equals(connection.AzureScope().RegistryId(input.RegistryName), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Pulumi outputs do not match the approved registry.");
        return result;
    }

    public async Task<(string Plan, CloudPreview Summary)> PreviewEnvironmentAsync(CloudConnection connection, EnvironmentProvisionInput input, CancellationToken ct)
    {
        await SettleAsync(connection, input, ct);
        return await stacks.PreviewAsync(await EnvironmentStackAsync(connection, input, ct), ct);
    }

    public async Task<AzureEnvironment> ProvisionEnvironmentAsync(CloudConnection connection, EnvironmentProvisionInput input,
        Guid operation, string plan, CancellationToken ct)
    {
        await SettleAsync(connection, input, ct);
        var result = AzureEnvironmentStack.Read(await stacks.ApplyAsync(await EnvironmentStackAsync(connection, input, ct), operation, plan, ct), input.Postgres);
        if (!result.EnvironmentId.Equals(connection.Scope.EnvironmentTarget(input.Name, input.EnvironmentId).Id, StringComparison.OrdinalIgnoreCase) ||
            !await SettleAsync(connection, input, ct))
            throw new InvalidDataException("The Pulumi outputs do not match the approved environment.");
        if (result.Databases is not null)
            await new AzureDatabases(new(http, authentication.Credential(connection), TimeSpan.FromSeconds(5)), connection.AzureScope(), result).AllowPasswordsAsync(ct);
        return result;
    }

    private Task<bool> SettleAsync(CloudConnection connection, EnvironmentProvisionInput input, CancellationToken ct) =>
        environments.SettleAsync(connection.Scope.EnvironmentTarget(input.Name, input.EnvironmentId).Id, authentication.Credential(connection), ct);

    private async Task<PulumiStack> EnvironmentStackAsync(CloudConnection connection, EnvironmentProvisionInput input, CancellationToken ct) =>
        AzureEnvironmentStack.For(connection, input, await authentication.PrincipalAsync(connection, ct), authentication.PulumiEnvironment(connection));

    internal static string RegistryProject(AzureCloudScope scope) => scope.Namespace + "-registries";
    internal static string RepositoryCondition(AzureCloudScope scope) =>
        $"@Resource[Microsoft.ContainerRegistry/registries/repositories:name] StringLike '{scope.Namespace}/*'";

    private PulumiStack RegistryStack(CloudConnection connection, RegistryProvisionInput input) =>
        new(RegistryProject(connection.AzureScope()), $"{connection.Provider}-{connection.Id:N}-{input.RegistryName}", "registry",
            PulumiFn.Create(() => RegistryProgram(connection.AzureScope(), input)), authentication.PulumiEnvironment(connection))
        {
            Resources = new Dictionary<string, PulumiResource>
            {
                ["registry"] = new("Container registry", input.RegistryName, connection.AzureScope().RegistryId(input.RegistryName))
            }
        };

    private static Dictionary<string, object?> RegistryProgram(AzureCloudScope scope, RegistryProvisionInput input)
    {
        var registry = new AzureProvider.ContainerService.Registry("registry", new()
        {
            Name = input.RegistryName, ResourceGroupName = scope.ResourceGroup, Location = scope.Location,
            Sku = "Basic", AdminEnabled = false, RoleAssignmentMode = "AbacRepositoryPermissions",
            AnonymousPullEnabled = false, AzureadAuthenticationAsArmPolicyEnabled = true,
            Tags = { ["managed-by"] = scope.Namespace }
        }, new CustomResourceOptions { Protect = true });
        Grant("publish", scope.PublisherPrincipalId, scope.CliUser && scope.PublisherClientId is null ? "User" : "ServicePrincipal", WriterRole);
        if (scope.Reader is { } reader) Grant("portal-read", reader.PrincipalId, "ServicePrincipal", ReaderRole);
        if (scope.ContainerApp is { } target && target.PullPrincipalId != scope.Reader?.PrincipalId)
            Grant("runtime-pull", target.PullPrincipalId, "ServicePrincipal", ReaderRole);
        return new() { ["registryHost"] = registry.LoginServer, ["registryId"] = registry.Id };

        void Grant(string name, Guid principal, string type, string role)
        {
            _ = new AzureProvider.Authorization.Assignment(name, new()
            {
                Scope = registry.Id, PrincipalId = principal.ToString(), PrincipalType = type,
                RoleDefinitionId = $"{scope.SubscriptionPath}/providers/Microsoft.Authorization/roleDefinitions/{role}",
                ConditionVersion = "2.0",
                Condition = RepositoryCondition(scope)
            });
        }
    }

    public async Task<AzureApplicationProgress> RollOutAsync(CloudConnection connection, AzureEnvironment environment, AzureApplicationInput input,
        Func<AzureApplicationProgress, Task> report, RolloutOutput output, CancellationToken ct)
    {
        var pace = new AzureRolloutPace(TimeSpan.FromSeconds(4), TimeSpan.FromMinutes(6), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(12), TimeProvider.System);
        var azure = new AzureManagement(http, authentication.Credential(connection), pace.Interval);
        var apps = new ContainerApps(azure, connection.AzureScope());
        // The rollout may ask Azure again when that is too busy. Reading along may not take its place.
        var reading = new AzureManagement(http, authentication.Credential(connection), pace.Interval, attempts: 1);
        await using var reader = new AzureOutput(http, new(reading, connection.AzureScope()), output, pace);
        return await new AzureApplicationRollout(apps, new(azure, connection.AzureScope(), environment), new(azure, connection.AzureScope(), environment),
            new(azure, connection.AzureScope(), environment, pace.Clock), connection.AzureScope(), environment, input, report, reader, pace).RunAsync(ct);
    }

    public Task<ServiceObservation[]> ObserveAsync(CloudConnection connection, AzureEnvironment environment, AzureRelease release, CancellationToken ct)
    {
        var credential = observers.GetOrAdd($"{connection.Id:N}/{connection.ScopeHash}/{connection.Version}", _ => new(() => authentication.Credential(connection)));
        var azure = new AzureManagement(http, credential, TimeSpan.FromSeconds(2));
        return new AzureApplicationCheck(new(azure, connection.AzureScope()), new(azure, connection.AzureScope(), environment), http, environment, TimeProvider.System, logger).RunAsync(release, ct);
    }

    public async Task<bool?> MailAsync(CloudConnection connection, AzureEnvironment environment, Guid environmentId, string name, MailRule? rule, CancellationToken ct)
    {
        var mail = new AzureMail(new(http, authentication.Credential(connection), TimeSpan.FromSeconds(3)), connection.AzureScope(), http, environment, environmentId);
        if (rule is not null) return await mail.ApplyAsync(name, rule, ct);
        await mail.RemoveAsync(name, ct);
        return null;
    }

    public async Task<DeploymentResult> DeployAsync(CloudConnection connection, DeploymentInput input, Guid operation, CancellationToken ct)
    {
        var target = connection.AzureScope().ContainerApp ?? throw new CloudOperationException("The Container App connection is unavailable.");
        var credential = authentication.Credential(connection);
        var path = connection.AzureScope().AppId(target);
        var suffix = "np-" + operation.ToString("N")[..16];
        var revision = $"{target.Name}--{suffix}";
        var snapshot = await app.TargetAsync(connection.AzureScope(), target, credential, ct);
        var properties = snapshot.Properties;
        var current = properties["latestRevisionName"]?.GetValue<string>();
        var host = input.Image[..input.Image.IndexOf('/')];
        if (current != revision)
        {
            await app.RequireBaselineAsync(connection.AzureScope(), target, credential, snapshot, input, ct);
            var template = properties["template"]!.DeepClone();
            template["revisionSuffix"] = suffix;
            AzureContainerApp.Container(template, target.Container)["image"] = input.Image;
            var registries = properties["configuration"]!["registries"]?.DeepClone().AsArray() ?? new JsonArray();
            var existing = registries.SingleOrDefault(item => item?["server"]?.GetValue<string>().Equals(host, StringComparison.OrdinalIgnoreCase) == true);
            if (existing is not null && existing["identity"]?.GetValue<string>() != "system")
                throw new CloudOperationException("The app already uses a different identity for this registry. Review its registry connection.");
            if (existing is null) registries.Add(new JsonObject { ["server"] = host, ["identity"] = "system" });
            var patch = new JsonObject
            {
                ["location"] = snapshot.Body["location"]!.GetValue<string>(),
                ["properties"] = new JsonObject
                {
                    ["template"] = template,
                    ["configuration"] = new JsonObject { ["registries"] = registries }
                }
            };
            // Redispatches use the same revision suffix and reattach to that exact revision.
            await app.PatchAsync(path, credential, patch, snapshot.Etag, ct);
        }

        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(4), ct);
            if (await app.ObserveRolloutAsync(connection.AzureScope(), target, credential, revision, input.Image, ct) is { } result)
                return result;
        }
    }

}
