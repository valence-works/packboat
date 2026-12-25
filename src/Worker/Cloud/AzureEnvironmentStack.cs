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
using Pulumi.AzureNative.Storage;
using AppInputs = Pulumi.AzureNative.App.Inputs;
using MonitorInputs = Pulumi.AzureNative.Monitor.Inputs;
using NetworkInputs = Pulumi.AzureNative.Network.Inputs;
using StorageInputs = Pulumi.AzureNative.Storage.Inputs;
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
    private const string ReadGrant = "apps-read-secrets";
    private const string WriteGrant = "deployer-writes-secrets";
    private const string PortalGrant = "portal-writes-secrets";
    private const string LogForwarding = "packboat";

    /// <param name="deployer">The identity behind the cloud connection. It writes secret values unless the portal has its own identity.</param>
    public static PulumiStack For(CloudConnection connection, EnvironmentProvisionInput input, AzurePrincipal deployer,
        Dictionary<string, string?> providerEnvironment)
    {
        var scope = connection.AzureScope();
        var names = AzureEnvironmentNames.For(input.Name, input.EnvironmentId);
        return new("packboat-environments", $"{connection.Provider}-{connection.Id:N}-{input.EnvironmentId:N}", "environment",
            PulumiFn.Create(() => Program(scope, names, input, deployer)), providerEnvironment)
        { Resources = Resources(scope, names, input) };
    }

    private static Dictionary<string, PulumiResource> Resources(AzureCloudScope scope, AzureEnvironmentNames names, EnvironmentProvisionInput input)
    {
        var group = $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/providers";
        var network = $"{group}/Microsoft.Network/virtualNetworks/{names.Network}";
        var vault = $"{group}/Microsoft.KeyVault/vaults/{names.Vault}";
        var resources = new Dictionary<string, PulumiResource>
        {
            ["network"] = new("Private network", names.Network, network),
            ["apps-subnet"] = new("Subnet for apps", AzureEnvironmentNames.AppsSubnet, $"{network}/subnets/{AzureEnvironmentNames.AppsSubnet}"),
            ["logs"] = new("Log storage", names.Logs, $"{group}/Microsoft.OperationalInsights/workspaces/{names.Logs}"),
            ["environment"] = new("Container Apps environment", names.Environment, names.EnvironmentId(scope)),
            ["environment-logs"] = new("Log forwarding", names.Logs,
                $"{names.EnvironmentId(scope)}/providers/Microsoft.Insights/diagnosticSettings/{LogForwarding}"),
            ["vault"] = new("Key Vault for secrets", names.Vault, vault),
            ["files"] = new("Storage account for files", names.Files, $"{group}/Microsoft.Storage/storageAccounts/{names.Files}"),
            ["files-retention"] = new("File recovery", "Deleted file shares can be restored for 14 days", $"{group}/Microsoft.Storage/storageAccounts/{names.Files}/fileServices/default"),
            ["apps-identity"] = new("Identity for apps", names.AppsIdentity, $"{group}/Microsoft.ManagedIdentity/userAssignedIdentities/{names.AppsIdentity}"),
            [ReadGrant] = new("Permission", "Apps may read secrets in this Key Vault", Grant(ReadGrant)),
            [WriteGrant] = new("Permission", "This cloud connection may write secrets in this Key Vault", Grant(WriteGrant))
        };
        if (scope.Reader is not null) resources[PortalGrant] = new("Permission", "Packboat's portal may write secrets in this Key Vault", Grant(PortalGrant));
        if (input.Postgres) AzureDatabaseStack.Describe(resources, group, network, names);
        return resources;

        string Grant(string name) => $"{vault}/providers/Microsoft.Authorization/roleAssignments/{AssignmentName(input.EnvironmentId, name)}";
    }

    // Azure names an assignment with a GUID. A fixed one keeps the approved plan and a repeated run identical.
    private static string AssignmentName(Guid environment, string name) =>
        new Guid(SHA256.HashData(Encoding.UTF8.GetBytes($"{environment:N}/{name}")).AsSpan(0, 16)).ToString();

    internal static Dictionary<string, object?> Program(AzureCloudScope scope, AzureEnvironmentNames names, EnvironmentProvisionInput input, AzurePrincipal deployer)
    {
        var tags = new InputMap<string> { ["managed-by"] = "packboat", ["packboat-environment"] = input.EnvironmentId.ToString("D") };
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
            Delegations = { new NetworkInputs.DelegationArgs { Name = "container-apps", ServiceName = "Microsoft.App/environments" } },
            // Lets the storage account below recognize this subnet.
            ServiceEndpoints = { new NetworkInputs.ServiceEndpointPropertiesFormatArgs { Service = "Microsoft.Storage" } }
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
            Name = LogForwarding, ResourceUri = environment.Id, WorkspaceId = logs.Id,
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
        // Only apps in this environment reach the files. Packboat manages the shares through Azure's own API, which the firewall doesn't cover.
        var files = new StorageAccount("files", new()
        {
            AccountName = names.Files, ResourceGroupName = scope.ResourceGroup, Location = scope.Location, Tags = tags,
            Kind = Pulumi.AzureNative.Storage.Kind.StorageV2, Sku = new StorageInputs.SkuArgs { Name = Pulumi.AzureNative.Storage.SkuName.Standard_LRS },
            // Container Apps mounts a share with the account's key.
            AllowSharedKeyAccess = true, AllowBlobPublicAccess = false, EnableHttpsTrafficOnly = true, MinimumTlsVersion = MinimumTlsVersion.TLS1_2,
            NetworkRuleSet = new StorageInputs.NetworkRuleSetArgs
            {
                DefaultAction = DefaultAction.Deny, Bypass = Bypass.None,
                VirtualNetworkRules = { new StorageInputs.VirtualNetworkRuleArgs { VirtualNetworkResourceId = apps.Id, Action = Pulumi.AzureNative.Storage.Action.Allow } }
            }
        }, keep);
        _ = new FileServiceProperties("files-retention", new()
        {
            AccountName = files.Name, ResourceGroupName = scope.ResourceGroup, FileServicesName = "default",
            ShareDeleteRetentionPolicy = new StorageInputs.DeleteRetentionPolicyArgs { Enabled = true, Days = 14 }
        });
        var identity = new UserAssignedIdentity("apps-identity", new()
        {
            ResourceName = names.AppsIdentity, ResourceGroupName = scope.ResourceGroup, Location = scope.Location, Tags = tags
        }, keep);
        Grant(ReadGrant, identity.PrincipalId, "ServicePrincipal", SecretsUser);
        Grant(WriteGrant, deployer.Id.ToString(), deployer.IsUser ? "User" : "ServicePrincipal", SecretsOfficer);
        // A hosted portal has an identity of its own, which receives the values that people type.
        if (scope.Reader is { } portal) Grant(PortalGrant, portal.PrincipalId.ToString(), "ServicePrincipal", SecretsOfficer);

        var outputs = new Dictionary<string, object?>
        {
            [nameof(AzureEnvironment.EnvironmentId)] = environment.Id, [nameof(AzureEnvironment.Domain)] = environment.DefaultDomain,
            [nameof(AzureEnvironment.NetworkId)] = network.Id, [nameof(AzureEnvironment.LogWorkspaceId)] = logs.Id,
            [nameof(AzureEnvironment.VaultUri)] = vault.Properties.Apply(properties => properties.VaultUri),
            [nameof(AzureEnvironment.AppsIdentityId)] = identity.Id, [nameof(AzureEnvironment.AppsIdentityClientId)] = identity.ClientId,
            [nameof(AzureEnvironment.StorageAccount)] = files.Name
        };
        if (input.Postgres) AzureDatabaseStack.Add(outputs, scope, names, network, apps, tags, keep);
        return outputs;

        void Grant(string name, Input<string> principal, string type, string role) => _ = new RoleAssignment(name, new()
        {
            RoleAssignmentName = AssignmentName(input.EnvironmentId, name),
            Scope = vault.Id, PrincipalId = principal, PrincipalType = type,
            RoleDefinitionId = $"{scope.SubscriptionPath}/providers/Microsoft.Authorization/roleDefinitions/{role}"
        });
    }

    public static AzureEnvironment Read(Func<string, string> output, bool postgres = false) => new(output(nameof(AzureEnvironment.EnvironmentId)),
        output(nameof(AzureEnvironment.Domain)), output(nameof(AzureEnvironment.NetworkId)), output(nameof(AzureEnvironment.LogWorkspaceId)),
        output(nameof(AzureEnvironment.VaultUri)), output(nameof(AzureEnvironment.AppsIdentityId)),
        Guid.Parse(output(nameof(AzureEnvironment.AppsIdentityClientId))), output(nameof(AzureEnvironment.StorageAccount)),
        postgres ? AzureDatabaseStack.Read(output) : null);
}
