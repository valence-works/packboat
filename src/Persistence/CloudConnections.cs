using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Azure.Core;
using Azure.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Nuplane.Portal.Persistence;

/// <summary>The clouds in which this Packboat can work. A connection comes from the configuration of the server, or somebody saved it through the API.</summary>
public sealed class CloudConnections(IConfiguration configuration, IEnumerable<CloudConnectionDefinition> definitions, WorkspaceCredentials credentials)
{
    public async Task<List<CloudConnection>> ForOrganizationAsync(PortalDb db, Guid organization, CancellationToken ct)
    {
        var saved = await db.CloudConnections.AsNoTracking().Where(row => row.OrganizationId == organization).OrderBy(row => row.Name).ToListAsync(ct);
        return [.. FromServer(organization), .. saved.Select(Read).OfType<CloudConnection>()];
    }

    /// <summary>Those in the configuration of the server.</summary>
    public IEnumerable<CloudConnection> FromServer(Guid organization) =>
        configuration.GetSection("Cloud:Connections").GetChildren().Select(Parse).OfType<CloudConnection>().Where(row => row.OrganizationId == organization);

    public async Task<CloudConnection?> FindAsync(PortalDb db, Guid organization, Guid id, CancellationToken ct) =>
        (await ForOrganizationAsync(db, organization, ct)).SingleOrDefault(connection => connection.Id == id);

    private CloudConnection? Parse(IConfigurationSection row) => Guid.TryParse(row.Key, out var id) && Guid.TryParse(row["OrganizationId"], out var organization) &&
        row["Name"] is { Length: > 0 and <= 100 } name && row["Provider"] is { } provider && ReadScope(provider, row) is { } scope
        ? new(id, organization, name, provider, scope) { Setting = key => row[key], FromServer = true } : null;

    private CloudConnection? Read(SavedCloudConnection row)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(PortalJson.Decode<Dictionary<string, string?>>(row.Settings)).Build();
        return ReadScope(row.Provider, settings) is not { } scope ? null : new(row.Id, row.OrganizationId, row.Name, row.Provider, scope)
        {
            Version = row.Revision,
            // The secret stays encrypted until something signs in with it. A server that lost its key can still show the connection.
            Setting = key => key switch
            {
                "Azure:Authentication" => "ClientSecret",
                "Azure:ClientSecret" => credentials.Read(row.OrganizationId, row.Id, row.Credential).Password,
                _ => settings[key]
            }
        };
    }

    private CloudScope? ReadScope(string provider, IConfiguration settings) => definitions.SingleOrDefault(definition => definition.Provider == provider)?.ReadScope(settings);
}

public sealed record CloudConnection(Guid Id, Guid OrganizationId, string Name, string Provider, CloudScope Scope)
{
    /// <summary>What the scope doesn't have, such as how to sign in.</summary>
    public Func<string, string?> Setting { get; init; } = _ => null;
    /// <summary>Whether only the configuration of the server can change it.</summary>
    public bool FromServer { get; init; }
    /// <summary>Changes with every new secret of a saved connection. For another secret from its configuration, a server restarts.</summary>
    public int Version { get; init; }
    public string ScopeHash => Convert.ToHexStringLower(SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(Scope, Scope.GetType(), PortalJson.Options)));
}

public abstract class CloudConnectionDefinition
{
    public abstract string Provider { get; }
    public abstract CloudScope? ReadScope(IConfiguration settings);
}

public abstract record CloudScope
{
    public abstract string Account { get; }
    public abstract string Group { get; }
    public abstract string Region { get; }
    public abstract CloudDeploymentTarget? DeploymentTarget { get; }
    public abstract CloudRegistryTarget? RegistryTarget(string name);
    public abstract string RegistryNameHint { get; }
    public abstract CloudEnvironmentTarget EnvironmentTarget(string name, Guid environment);
}

public sealed record CloudDeploymentTarget(string Id, string Name, string Group, string Container);
public sealed record CloudRegistryTarget(string Id, string Host, string Description);
public sealed record CloudEnvironmentTarget(string Id, string Description);

public sealed class AzureCloudConnectionDefinition(IConfiguration configuration) : CloudConnectionDefinition
{
    public override string Provider => "azure";

    public override CloudScope? ReadScope(IConfiguration settings)
    {
        var azure = settings.GetSection("Azure");
        if (!Guid.TryParse(azure["SubscriptionId"], out var subscription) || !Guid.TryParse(azure["TenantId"], out var tenant) ||
            !Guid.TryParse(azure["PublisherPrincipalId"], out var publisher) ||
            azure["Location"] is not { } location || !IsSegment(location) || azure["ResourceGroup"] is not { } group || !IsSegment(group)) return null;
        Guid.TryParse(azure["ClientId"], out var client);
        Guid? publisherClient = null;
        if (azure["PublisherClientId"] is { } publisherSetting)
        {
            if (!Guid.TryParse(publisherSetting, out var value) || value == Guid.Empty) return null;
            publisherClient = value;
        }
        AzureRegistryIdentity? reader = null;
        if (azure["ReaderClientId"] is not null || azure["ReaderPrincipalId"] is not null)
        {
            if (!Guid.TryParse(azure["ReaderClientId"], out var readerClient) || readerClient == Guid.Empty ||
                !Guid.TryParse(azure["ReaderPrincipalId"], out var readerPrincipal) || readerPrincipal == Guid.Empty) return null;
            reader = new(readerClient, readerPrincipal);
        }
        ContainerAppTarget? target = null;
        if (azure["ContainerApp"] is { } app && IsSegment(app) && azure["Container"] is { } container && IsSegment(container) &&
            azure["ContainerAppResourceGroup"] is { } appGroup && IsSegment(appGroup) &&
            Guid.TryParse(azure["PullPrincipalId"], out var pull))
            target = new(app, appGroup, container, pull);
        else if (azure["ContainerApp"] is not null) return null;
        return new AzureCloudScope(subscription, tenant, client, publisher, group, location, target, azure["Authentication"] == "Cli",
            publisherClient, reader) { Namespace = InstallationNamespace.Of(configuration) };
    }

    private static bool IsSegment(string value) => Regex.IsMatch(value, @"\A[A-Za-z0-9._()-]{1,90}\z") && value is not ("." or "..");
}

public sealed record AzureCloudScope(Guid SubscriptionId, Guid TenantId, Guid ClientId, Guid PublisherPrincipalId,
    string ResourceGroup, string Location, ContainerAppTarget? ContainerApp, bool CliUser,
    Guid? PublisherClientId, AzureRegistryIdentity? Reader) : CloudScope
{
    // Not part of the hash that a pending approval saved.
    [System.Text.Json.Serialization.JsonIgnore] public string Namespace { get; init; } = InstallationNamespace.Original;
    public string SubscriptionPath => $"/subscriptions/{SubscriptionId}";
    public string RegistryId(string registry) => $"{SubscriptionPath}/resourceGroups/{ResourceGroup}/providers/Microsoft.ContainerRegistry/registries/{registry}";
    public string AppId(ContainerAppTarget target) => $"{SubscriptionPath}/resourceGroups/{target.ResourceGroup}/providers/Microsoft.App/containerApps/{target.Name}";
    public override CloudEnvironmentTarget EnvironmentTarget(string name, Guid environment) =>
        new(AzureEnvironmentNames.For(name, environment).EnvironmentId(this),
            "A private network with room for apps and a database, and a Container Apps environment on Azure's own domain.");
    public override string Account => SubscriptionId.ToString();
    public override string Group => ResourceGroup;
    public override string Region => Location;
    public override string RegistryNameHint => "Enter 5–50 lowercase letters and digits for the Azure registry name.";
    public override CloudDeploymentTarget? DeploymentTarget => ContainerApp is { } target
        ? new(AppId(target), target.Name, target.ResourceGroup, target.Container) : null;
    public override CloudRegistryTarget? RegistryTarget(string name) => WorkspaceAddresses.IsRegistry(name + ".azurecr.io")
        ? new(RegistryId(name), name + ".azurecr.io", ContainerApp is null
            ? $"Basic tier. Private images. Publishing access is scoped to repositories under {Namespace}/."
            : $"Basic tier. Private images. Publishing and app pull access are scoped to repositories under {Namespace}/.") : null;
}

public sealed record AzureRegistryIdentity(Guid ClientId, Guid PrincipalId);

public sealed record ContainerAppTarget(string Name, string ResourceGroup, string Container, Guid PullPrincipalId);

public sealed class AzureCloudAuthentication(IHostEnvironment environment)
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, ManagedIdentityCredential> observationReaders = new();
    public TokenCredential Credential(CloudConnection connection) =>
        connection.Setting("Azure:Authentication") switch
        {
            "Cli" when environment.IsDevelopment() => new AzureCliCredential(new AzureCliCredentialOptions
            {
                Subscription = connection.AzureScope().SubscriptionId.ToString()
            }),
            "ManagedIdentity" => new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(connection.AzureScope().ClientId.ToString())),
            "WorkloadIdentity" => new WorkloadIdentityCredential(new WorkloadIdentityCredentialOptions
            {
                TenantId = connection.AzureScope().TenantId.ToString(), ClientId = connection.AzureScope().ClientId.ToString(),
                TokenFilePath = Setting(connection, "TokenFilePath")
            }),
            "ClientSecret" => new ClientSecretCredential(connection.AzureScope().TenantId.ToString(), connection.AzureScope().ClientId.ToString(),
                Setting(connection, "ClientSecret")),
            _ => throw new InvalidOperationException("Configure an Azure connection authentication method.")
        };

    public TokenCredential ObservationCredential(CloudConnection connection)
    {
        if (connection.AzureScope().Reader is { } reader)
            return observationReaders.GetOrAdd(reader.ClientId, id => new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(id.ToString())));
        if (environment.IsDevelopment() && connection.AzureScope().CliUser) return Credential(connection);
        throw new HostedTargetException("The Container App has no configured observation identity.");
    }

    /// <summary>The portal writes secrets itself, so a value never passes through the database. When hosted, it has only its own identity.</summary>
    public TokenCredential SecretCredential(CloudConnection connection) =>
        connection.AzureScope().Reader is null ? Credential(connection) : ObservationCredential(connection);

    public TokenCredential RegistryCredential(CloudConnection connection, bool write)
    {
        var scope = connection.AzureScope();
        var client = write ? scope.PublisherClientId : scope.Reader?.ClientId ?? scope.PublisherClientId;
        return client is { } identity
            ? new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(identity.ToString()))
            : Credential(connection);
    }

    /// <summary>Asks Azure who this connection is. The object ID in the access token is the identity that role assignments use.</summary>
    public async Task<AzurePrincipal> PrincipalAsync(CloudConnection connection, CancellationToken ct)
    {
        var token = await Credential(connection).GetTokenAsync(new(["https://management.azure.com/.default"]), ct);
        return AzurePrincipal.FromToken(token.Token);
    }

    public Dictionary<string, string?> PulumiEnvironment(CloudConnection connection)
    {
        var settings = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["ARM_SUBSCRIPTION_ID"] = connection.AzureScope().SubscriptionId.ToString(),
            ["ARM_TENANT_ID"] = connection.AzureScope().TenantId.ToString(),
            ["ARM_CLIENT_ID"] = connection.AzureScope().ClientId == Guid.Empty ? "" : connection.AzureScope().ClientId.ToString(),
            ["ARM_USE_CLI"] = "false", ["ARM_USE_MSI"] = "false", ["ARM_USE_OIDC"] = "false",
            ["ARM_RESOURCE_PROVIDER_REGISTRATIONS"] = "none", ["ARM_CLIENT_SECRET"] = "", ["ARM_OIDC_TOKEN_FILE_PATH"] = "",
            ["ARM_OIDC_TOKEN"] = "", ["ARM_CLIENT_CERTIFICATE_PATH"] = ""
        };
        switch (Setting(connection, "Authentication"))
        {
            case "Cli" when environment.IsDevelopment(): settings["ARM_USE_CLI"] = "true"; break;
            case "ManagedIdentity": settings["ARM_USE_MSI"] = "true"; break;
            case "WorkloadIdentity":
                settings["ARM_USE_OIDC"] = "true";
                settings["ARM_OIDC_TOKEN_FILE_PATH"] = Setting(connection, "TokenFilePath");
                break;
            case "ClientSecret": settings["ARM_CLIENT_SECRET"] = Setting(connection, "ClientSecret"); break;
            default: throw new InvalidOperationException("Configure an Azure connection authentication method.");
        }
        return settings;
    }

    private static string Setting(CloudConnection connection, string key) =>
        connection.Setting("Azure:" + key) is { Length: > 0 } value ? value :
            throw new InvalidOperationException($"The Azure connection is missing {key}.");

}

public static class AzureCloudConnectionExtensions
{
    public static AzureCloudScope AzureScope(this CloudConnection connection) => connection.Scope as AzureCloudScope
        ?? throw new InvalidOperationException("This connection is not an Azure connection.");
}

public static class ManagedRegistry
{
    private static readonly TokenRequestContext RegistryScope = new(["https://containerregistry.azure.net/.default"]);
    /// <summary>The path that gets access in a registry made by Packboat.</summary>
    public static string RepositoryPrefix(IConfiguration configuration) => InstallationNamespace.Of(configuration) + "/";
    public static bool IsRepository(IConfiguration configuration, string value) =>
        value.StartsWith(RepositoryPrefix(configuration), StringComparison.Ordinal) && WorkspaceAddresses.IsRepository(value);

    public static Task<string> ExchangeAsync(HttpClient http, string host, Guid tenant, TokenCredential credential, CancellationToken ct) =>
        ExchangeAsync(http, host, tenant.ToString(), credential, ct);

    public static async Task<string> ExchangeAsync(HttpClient http, string host, string tenant, TokenCredential credential, CancellationToken ct)
    {
        if (!WorkspaceAddresses.IsRegistry(host)) throw new InvalidDataException("Invalid Azure registry.");
        var token = await credential.GetTokenAsync(RegistryScope, ct);
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "access_token", ["service"] = host, ["tenant"] = tenant, ["access_token"] = token.Token
        });
        using var response = await http.PostAsync($"https://{host}/oauth2/exchange", form, ct);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(cancellationToken: ct);
        return json.ValueKind == System.Text.Json.JsonValueKind.Object && json.TryGetProperty("refresh_token", out var refresh) &&
            refresh.ValueKind == System.Text.Json.JsonValueKind.String && refresh.GetString() is { Length: > 0 } value
            ? value : throw new InvalidDataException("ACR returned no token.");
    }
}
