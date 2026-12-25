using System.Security.Cryptography;
using System.Text;
using Nuplane.Portal.Persistence;
using Pulumi;
using Pulumi.Automation;
using Pulumi.AzureNative.App;
using Pulumi.AzureNative.Authorization;
using Pulumi.AzureNative.KeyVault;
using Pulumi.AzureNative.ManagedIdentity;
using Pulumi.AzureNative.Monitor;
using Pulumi.AzureNative.Network;
using Pulumi.AzureNative.OperationalInsights;
using AppInputs = Pulumi.AzureNative.App.Inputs;
using MonitorInputs = Pulumi.AzureNative.Monitor.Inputs;
using NetworkInputs = Pulumi.AzureNative.Network.Inputs;
using VaultInputs = Pulumi.AzureNative.KeyVault.Inputs;

namespace Nuplane.Portal.Worker;

/// <summary>
/// The infrastructure of one environment. Container Apps are left out on purpose: the rollout owns them,
/// so running this program again can never undo an image update.
/// </summary>
internal static class AzureEnvironmentStack
{
    private const string SecretsUser = "4633458b-17de-408a-b874-0445c86b69e6";
    private const string SecretsOfficer = "b86a8fe4-44ce-4948-aee5-eccb2c155cd7";

    /// <param name="deployer">The identity behind the cloud connection. It writes secret values during a deployment.</param>
    public static PulumiStack For(CloudConnection connection, EnvironmentProvisionInput input, AzurePrincipal deployer,
        Dictionary<string, string?> providerEnvironment)
    {
        var scope = connection.AzureScope();
        var names = AzureEnvironmentNames.For(input.Name, input.EnvironmentId);
        return new("packboat-environments", $"{connection.Provider}-{connection.Id:N}-{input.EnvironmentId:N}", "environment",
            PulumiFn.Create(() => Program(scope, names, input.EnvironmentId, deployer)), providerEnvironment)
        { Describe = resource => Describe(resource, names) };
    }

    private static (string Kind, string Name)? Describe(string resource, AzureEnvironmentNames names) => resource switch
    {
        "network" => ("Private network", names.Network),
        "apps-subnet" => ("Subnet for apps", AzureEnvironmentNames.AppsSubnet),
        "logs" => ("Log storage", names.Logs),
        "environment" => ("Container Apps environment", names.Environment),
        "environment-logs" => ("Log forwarding", names.Logs),
        "vault" => ("Key Vault for secrets", names.Vault),
        "apps-identity" => ("Identity for apps", names.AppsIdentity),
        "apps-read-secrets" => ("Permission", "Apps may read secrets in this Key Vault"),
        "deployer-writes-secrets" => ("Permission", "This cloud connection may write secrets in this Key Vault"),
        _ => null
    };

    internal static Dictionary<string, object?> Program(AzureCloudScope scope, AzureEnvironmentNames names, Guid environmentId, AzurePrincipal deployer)
    {
        var tags = new InputMap<string> { ["managed-by"] = "packboat", ["packboat-environment"] = environmentId.ToString("D") };
        var keep = new CustomResourceOptions { Protect = true };

        // Azure fixes an environment's network when it is created. The rest of this range stays free for a database subnet.
        var network = new VirtualNetwork("network", new()
        {
            VirtualNetworkName = names.Network, ResourceGroupName = scope.ResourceGroup, Location = scope.Location, Tags = tags,
            AddressSpace = new NetworkInputs.AddressSpaceArgs { AddressPrefixes = { "10.40.0.0/16" } }
        }, keep);
        var apps = new Subnet("apps-subnet", new()
        {
            SubnetName = AzureEnvironmentNames.AppsSubnet, VirtualNetworkName = network.Name, ResourceGroupName = scope.ResourceGroup,
            AddressPrefix = "10.40.0.0/23",
            Delegations = { new NetworkInputs.DelegationArgs { Name = "container-apps", ServiceName = "Microsoft.App/environments" } }
        }, keep);

        var logs = new Pulumi.AzureNative.OperationalInsights.Workspace("logs", new()
        {
            WorkspaceName = names.Logs, ResourceGroupName = scope.ResourceGroup, Location = scope.Location, Tags = tags,
            Sku = new Pulumi.AzureNative.OperationalInsights.Inputs.WorkspaceSkuArgs { Name = WorkspaceSkuNameEnum.PerGB2018 }, RetentionInDays = 30
        });
        var environment = new ManagedEnvironment("environment", new()
        {
            EnvironmentName = names.Environment, ResourceGroupName = scope.ResourceGroup, Location = scope.Location, Tags = tags,
            VnetConfiguration = new AppInputs.VnetConfigurationArgs { InfrastructureSubnetId = apps.Id, Internal = false },
            WorkloadProfiles = { new AppInputs.WorkloadProfileArgs { Name = "Consumption", WorkloadProfileType = "Consumption" } },
            // Forwarding through Azure Monitor needs no workspace key, so neither the plan nor the saved state holds a credential.
            AppLogsConfiguration = new AppInputs.AppLogsConfigurationArgs { Destination = "azure-monitor" }
        }, keep);
        _ = new DiagnosticSetting("environment-logs", new()
        {
            Name = "packboat", ResourceUri = environment.Id, WorkspaceId = logs.Id,
            Logs =
            {
                new MonitorInputs.DiagnosticsLogSettingsArgs { Category = "ContainerAppConsoleLogs", Enabled = true },
                new MonitorInputs.DiagnosticsLogSettingsArgs { Category = "ContainerAppSystemLogs", Enabled = true }
            }
        });

        var vault = new Vault("vault", new()
        {
            VaultName = names.Vault, ResourceGroupName = scope.ResourceGroup, Location = scope.Location, Tags = tags,
            Properties = new VaultInputs.VaultPropertiesArgs
            {
                TenantId = scope.TenantId.ToString(), EnableRbacAuthorization = true, EnableSoftDelete = true,
                Sku = new VaultInputs.SkuArgs { Family = SkuFamily.A, Name = Pulumi.AzureNative.KeyVault.SkuName.Standard }
            }
        }, keep);
        var identity = new UserAssignedIdentity("apps-identity", new()
        {
            ResourceName = names.AppsIdentity, ResourceGroupName = scope.ResourceGroup, Location = scope.Location, Tags = tags
        }, keep);
        Grant("apps-read-secrets", identity.PrincipalId, "ServicePrincipal", SecretsUser);
        Grant("deployer-writes-secrets", deployer.Id.ToString(), deployer.IsUser ? "User" : "ServicePrincipal", SecretsOfficer);

        return new()
        {
            [nameof(AzureEnvironment.EnvironmentId)] = environment.Id, [nameof(AzureEnvironment.Domain)] = environment.DefaultDomain,
            [nameof(AzureEnvironment.NetworkId)] = network.Id, [nameof(AzureEnvironment.LogWorkspaceId)] = logs.Id,
            [nameof(AzureEnvironment.VaultUri)] = vault.Properties.Apply(properties => properties.VaultUri),
            [nameof(AzureEnvironment.AppsIdentityId)] = identity.Id, [nameof(AzureEnvironment.AppsIdentityClientId)] = identity.ClientId
        };

        void Grant(string name, Input<string> principal, string type, string role) => _ = new RoleAssignment(name, new()
        {
            // Azure names an assignment with a GUID. A fixed one keeps the approved plan and a repeated run identical.
            RoleAssignmentName = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{environmentId:N}/{name}")).AsSpan(0, 16)).ToString(),
            Scope = vault.Id, PrincipalId = principal, PrincipalType = type,
            RoleDefinitionId = $"{scope.SubscriptionPath}/providers/Microsoft.Authorization/roleDefinitions/{role}"
        });
    }

    public static AzureEnvironment Read(Func<string, string> output) => new(output(nameof(AzureEnvironment.EnvironmentId)),
        output(nameof(AzureEnvironment.Domain)), output(nameof(AzureEnvironment.NetworkId)), output(nameof(AzureEnvironment.LogWorkspaceId)),
        output(nameof(AzureEnvironment.VaultUri)), output(nameof(AzureEnvironment.AppsIdentityId)),
        Guid.Parse(output(nameof(AzureEnvironment.AppsIdentityClientId))));
}
