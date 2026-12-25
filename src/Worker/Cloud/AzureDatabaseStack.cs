using Nuplane.Portal.Persistence;
using Pulumi;
using Pulumi.AzureNative.DBforPostgreSQL;
using Pulumi.AzureNative.ManagedIdentity;
using Pulumi.AzureNative.Network;
using Pulumi.AzureNative.PrivateDns;
using LinkInputs = Pulumi.AzureNative.PrivateDns.Inputs;
using NetworkInputs = Pulumi.AzureNative.Network.Inputs;
using ServerInputs = Pulumi.AzureNative.DBforPostgreSQL.Inputs;

namespace Nuplane.Portal.Worker;

/// <summary>
/// The PostgreSQL server of an environment. It adds to <see cref="AzureEnvironmentStack"/> without changing what is there, so an
/// environment can get one later. The rollout owns the databases and logins.
/// </summary>
internal static class AzureDatabaseStack
{
    private const string Host = "DatabaseHost", SetupIdentity = "DatabaseSetupIdentity", SetupClient = "DatabaseSetupClient", SetupUser = "DatabaseSetupUser";

    public static void Describe(Dictionary<string, PulumiResource> resources, string group, string network, AzureEnvironmentNames names)
    {
        var server = $"{group}/Microsoft.DBforPostgreSQL/flexibleServers/{names.Databases}";
        var zone = $"{group}/Microsoft.Network/privateDnsZones/{names.DatabaseZone}";
        resources["databases-subnet"] = new("Subnet for databases", AzureEnvironmentNames.DatabaseSubnet, $"{network}/subnets/{AzureEnvironmentNames.DatabaseSubnet}");
        resources["databases-zone"] = new("Private DNS zone", names.DatabaseZone, zone);
        resources["databases-link"] = new("DNS link", "Only this network can look up the database server", $"{zone}/virtualNetworkLinks/{names.Network}");
        resources["databases"] = new("PostgreSQL server", $"{names.Databases} (version 17, {Size}, 32 GB)", server);
        resources["databases-identity"] = new("Identity for database setup", names.SetupIdentity, $"{group}/Microsoft.ManagedIdentity/userAssignedIdentities/{names.SetupIdentity}");
        resources["databases-administrator"] = new("Permission", "The setup identity may create databases on this server", $"{server}/administrators/{{objectId}}");
    }

    public static void Add(Dictionary<string, object?> outputs, AzureCloudScope scope, AzureEnvironmentNames names, VirtualNetwork network, Subnet apps,
        InputMap<string> tags, CustomResourceOptions keep)
    {
        var subnet = new Subnet("databases-subnet", new()
        {
            SubnetName = AzureEnvironmentNames.DatabaseSubnet, VirtualNetworkName = network.Name, ResourceGroupName = scope.ResourceGroup,
            AddressPrefix = "10.40.2.0/24",
            Delegations = { new NetworkInputs.DelegationArgs { Name = "postgresql", ServiceName = "Microsoft.DBforPostgreSQL/flexibleServers" } },
            // Azure adds this by itself when the server arrives, because the server writes its backups there.
            ServiceEndpoints = { new NetworkInputs.ServiceEndpointPropertiesFormatArgs { Service = "Microsoft.Storage" } }
            // Azure changes one subnet of a network at a time.
        }, new() { Protect = true, DependsOn = { apps } });
        var zone = new PrivateZone("databases-zone", new()
        {
            PrivateZoneName = names.DatabaseZone, ResourceGroupName = scope.ResourceGroup, Location = "global", Tags = tags
        }, keep);
        var link = new VirtualNetworkLink("databases-link", new()
        {
            VirtualNetworkLinkName = names.Network, PrivateZoneName = zone.Name, ResourceGroupName = scope.ResourceGroup, Location = "global", Tags = tags,
            VirtualNetwork = new LinkInputs.SubResourceArgs { Id = network.Id }, RegistrationEnabled = false
        }, keep);
        var server = new Server("databases", new()
        {
            ServerName = names.Databases, ResourceGroupName = scope.ResourceGroup, Location = scope.Location, Tags = tags,
            Version = PostgresMajorVersion.PostgresMajorVersion_17, CreateMode = "Create",
            Sku = new ServerInputs.SkuArgs { Name = Size, Tier = SkuTier.Burstable },
            Storage = new ServerInputs.StorageArgs { StorageSizeGB = 32, AutoGrow = "Enabled" },
            Backup = new ServerInputs.BackupArgs { BackupRetentionDays = 7, GeoRedundantBackup = "Disabled" },
            HighAvailability = new ServerInputs.HighAvailabilityArgs { Mode = "Disabled" },
            // Creating it like this needs no administrator password. AzureDatabases allows passwords for the logins afterwards.
            AuthConfig = new ServerInputs.AuthConfigArgs { ActiveDirectoryAuth = "Enabled", PasswordAuth = "Disabled", TenantId = scope.TenantId.ToString() },
            Network = new ServerInputs.NetworkArgs { DelegatedSubnetResourceId = subnet.Id, PrivateDnsZoneArmResourceId = zone.Id }
        }, new()
        {
            Protect = true, DependsOn = { link },
            // Azure gives the server more storage when it fills up.
            IgnoreChanges = { "authConfig", "administratorLogin", "storage" }
        });
        var setup = new UserAssignedIdentity("databases-identity", new()
        {
            ResourceName = names.SetupIdentity, ResourceGroupName = scope.ResourceGroup, Location = scope.Location, Tags = tags
        }, keep);
        _ = new AdministratorsMicrosoftEntra("databases-administrator", new()
        {
            ServerName = server.Name, ResourceGroupName = scope.ResourceGroup, ObjectId = setup.PrincipalId, PrincipalName = setup.Name,
            PrincipalType = "ServicePrincipal", TenantId = scope.TenantId.ToString()
        }, keep);
        outputs[Host] = server.FullyQualifiedDomainName;
        outputs[SetupIdentity] = setup.Id;
        outputs[SetupClient] = setup.ClientId;
        outputs[SetupUser] = setup.Name;
    }

    public static AzureDatabaseServer Read(Func<string, string> output) =>
        new(output(Host), output(SetupIdentity), Guid.Parse(output(SetupClient)), output(SetupUser));

    private const string Size = "Standard_B1ms";
}
