using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Packboat.Tests.Support;

/// <summary>
/// Just enough of Azure Resource Manager for the real Pulumi provider: sign-in, a resource store, and Container Apps
/// environments that are accepted first and finished later. It accepts any well-formed resource, so it can't prove that Azure would accept it too.
/// </summary>
internal sealed class SimulatedAzure : IAsyncDisposable
{
    public static readonly Guid AppsClient = Guid.Parse("33333333-3333-3333-3333-333333333333");
    public static readonly Guid AppsPrincipal = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private readonly WebApplication app;
    private readonly string origin;

    /// <summary>Every stored resource by its Azure ID.</summary>
    public ConcurrentDictionary<string, JsonObject> Resources { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ConcurrentQueue<string> Writes { get; } = new();
    /// <summary>Refuses to create resources whose ID contains this text.</summary>
    public string? Refuse { get; set; }
    /// <summary>Refuses to read resources whose ID contains this text.</summary>
    public string? Unreadable { get; set; }
    /// <summary>How creating a Container Apps environment ends: InProgress, Succeeded or Failed.</summary>
    public string Creation { get; set; } = "Succeeded";
    /// <summary>Completes when the provider first asks how far the creation is.</summary>
    public Task CreationStarted => creationStarted.Task;
    private readonly TaskCompletionSource creationStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public string Host { get; }
    public string CertificateFile { get; }

    private SimulatedAzure(WebApplication app, string certificateFile)
    {
        this.app = app;
        CertificateFile = certificateFile;
        origin = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features
            .Get<IServerAddressesFeature>()!.Addresses.Single().Replace("127.0.0.1", "localhost");
        Host = new Uri(origin).Authority;
    }

    public static async Task<SimulatedAzure> StartAsync(string directory)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var file = Path.Combine(directory, "azure.pem");
        await File.WriteAllTextAsync(file, certificate.ExportCertificatePem());

        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(certificate)));
        var app = builder.Build();
        SimulatedAzure? azure = null;
        app.Run(context => azure!.AnswerAsync(context));
        await app.StartAsync();
        return azure = new(app, file);
    }

    private async Task AnswerAsync(HttpContext context)
    {
        var path = context.Request.Path.Value!;
        if (path == "/metadata/endpoints")
        {
            await context.Response.WriteAsJsonAsync(new
            {
                name = "Simulated", portal = origin, resourceManager = origin + "/", graph = origin, microsoftGraphResourceId = origin,
                authentication = new { loginEndpoint = origin + "/", audiences = new[] { origin }, tenant = "common", identityProvider = "AAD" },
                suffixes = new { keyVaultDns = "vault.simulated.example", storage = "core.simulated.example", acrLoginServer = "azurecr.simulated.example" }
            });
            return;
        }
        if (path.EndsWith("/.well-known/openid-configuration", StringComparison.Ordinal))
        {
            var tenant = $"{origin}/{path.Split('/')[1]}";
            await context.Response.WriteAsJsonAsync(new { token_endpoint = tenant + "/oauth2/v2.0/token", authorization_endpoint = tenant + "/authorize", issuer = tenant + "/v2.0" });
            return;
        }
        if (path.EndsWith("/oauth2/v2.0/token", StringComparison.Ordinal))
        {
            await context.Response.WriteAsJsonAsync(new { token_type = "Bearer", expires_in = 3600, ext_expires_in = 3600, access_token = "simulated" });
            return;
        }
        if (path == "/creation")
        {
            creationStarted.TrySetResult();
            foreach (var environment in Resources.Where(row => IsEnvironment(row.Key))) environment.Value["properties"]!["provisioningState"] = Creation;
            context.Response.Headers.RetryAfter = "1";
            await context.Response.WriteAsJsonAsync(new { status = Creation, error = Creation == "Failed" ? new { code = "SimulatedFailure", message = "The simulated Azure ran out of capacity." } : null });
            return;
        }

        switch (context.Request.Method)
        {
            case "PUT" when Refuse is { } text && path.Contains(text, StringComparison.OrdinalIgnoreCase):
                context.Response.StatusCode = 400;
                await context.Response.WriteAsJsonAsync(new { error = new { code = "SimulatedRefusal", message = "The simulated Azure refused this resource." } });
                return;
            case "PUT":
                var resource = (await JsonNode.ParseAsync(context.Request.Body))!.AsObject();
                resource["id"] = path;
                resource["name"] = path[(path.LastIndexOf('/') + 1)..];
                var type = path[(path.LastIndexOf("/providers/", StringComparison.Ordinal) + 11)..].Split('/');
                Complete(type[0] + "/" + type[^2], resource);
                context.Response.StatusCode = Resources.ContainsKey(path) ? 200 : 201;
                Resources[path] = resource;
                Writes.Enqueue(path);
                if (IsEnvironment(path))
                {
                    resource["properties"]!["provisioningState"] = "InProgress";
                    context.Response.Headers["Azure-AsyncOperation"] = origin + "/creation";
                    context.Response.Headers.RetryAfter = "1";
                }
                await context.Response.WriteAsJsonAsync(WithDefaults(path, resource));
                return;
            case "GET" when Unreadable is { } text && path.Contains(text, StringComparison.OrdinalIgnoreCase):
                context.Response.StatusCode = 403;
                await context.Response.WriteAsJsonAsync(new { error = new { code = "SimulatedDenial", message = "The simulated Azure doesn't let you read this." } });
                return;
            case "GET" when Resources.TryGetValue(path, out var stored):
                await context.Response.WriteAsJsonAsync(WithDefaults(path, stored));
                return;
            case "DELETE" when Resources.TryRemove(path, out _):
                Writes.Enqueue("DELETE " + path);
                return;
            default:
                context.Response.StatusCode = 404;
                await context.Response.WriteAsJsonAsync(new { error = new { code = "ResourceNotFound", message = "Not found." } });
                return;
        }
    }

    /// <summary>Azure's answer contains more than was asked for. Pulumi must not mistake that for a change.</summary>
    private JsonObject WithDefaults(string path, JsonObject stored)
    {
        var answer = stored.DeepClone().AsObject();
        var defaults = path.Split('/')[^2] switch
        {
            "managedEnvironments" => """
                {"zoneRedundant":false,"staticIp":"203.0.113.4","publicNetworkAccess":"Enabled","infrastructureResourceGroup":"ME_test",
                 "peerAuthentication":{"mtls":{"enabled":false}},"peerTrafficConfiguration":{"encryption":{"enabled":false}},
                 "kedaConfiguration":{"version":"2"},"daprConfiguration":{"version":"1"},"customDomainConfiguration":{"customDomainVerificationId":"test"}}
                """,
            "vaults" => """{"softDeleteRetentionInDays":90,"publicNetworkAccess":"Enabled","accessPolicies":[],"enabledForDeployment":false}""",
            "flexibleServers" => """
                {"state":"Ready","availabilityZone":"2","minorVersion":"12","replicationRole":"Primary","replicaCapacity":5,"maintenanceWindow":{"customWindow":"Disabled","dayOfWeek":0}}
                """,
            "privateDnsZones" => """{"maxNumberOfRecordSets":25000,"numberOfRecordSets":1}""",
            "virtualNetworks" => """{"enableDdosProtection":false,"privateEndpointVNetPolicies":"Disabled","virtualNetworkPeerings":[]}""",
            "subnets" => """{"privateEndpointNetworkPolicies":"Disabled","privateLinkServiceNetworkPolicies":"Enabled"}""",
            "storageAccounts" => """{"accessTier":"Hot","supportsHttpsTrafficOnly":true,"primaryLocation":"westeurope","encryption":{"keySource":"Microsoft.Storage"}}""",
            "workspaces" => """
                {"publicNetworkAccessForIngestion":"Enabled","publicNetworkAccessForQuery":"Enabled","features":{"legacy":0},"workspaceCapping":{"dailyQuotaGb":-1.0}}
                """,
            _ => "{}"
        };
        foreach (var (name, value) in JsonNode.Parse(defaults)!.AsObject()) answer["properties"]![name] = value?.DeepClone();
        // A real subscription returns this version stamp as if it were a setting, and changes it when the subnet gets its environment.
        if (path.Split('/')[^2] == "subnets")
        {
            foreach (var delegation in answer["properties"]!["delegations"]!.AsArray()) delegation!["etag"] = $"W/\"{Writes.Count}\"";
            foreach (var endpoint in answer["properties"]!["serviceEndpoints"]?.AsArray() ?? [])
                (endpoint!["provisioningState"], endpoint["locations"]) = ("Succeeded", new JsonArray("westeurope", "northeurope"));
        }
        if (path.Split('/')[^2] == "virtualNetworks")
            answer["properties"]!["subnets"] = new JsonArray([.. Resources.Where(row => row.Key.StartsWith(path + "/subnets/", StringComparison.OrdinalIgnoreCase))
                .Select(row => row.Value.DeepClone())]);
        return answer;
    }

    private static bool IsEnvironment(string id) => id.Split('/')[^2] == "managedEnvironments";

    // Values that Azure fills in and that the program reads back.
    private static void Complete(string type, JsonObject resource)
    {
        var properties = resource["properties"] as JsonObject ?? new JsonObject();
        properties["provisioningState"] = "Succeeded";
        switch (type)
        {
            case "Microsoft.App/managedEnvironments": properties["defaultDomain"] = "calm-sea.westeurope.simulated.example"; break;
            case "Microsoft.DBforPostgreSQL/flexibleServers": properties["fullyQualifiedDomainName"] = $"{resource["name"]}.postgres.simulated.example"; break;
            case "Microsoft.KeyVault/vaults": properties["vaultUri"] = $"https://{resource["name"]}.vault.simulated.example/"; break;
            case "Microsoft.ManagedIdentity/userAssignedIdentities":
                properties["principalId"] = AppsPrincipal.ToString();
                properties["clientId"] = AppsClient.ToString();
                break;
        }
        if (resource["properties"] is null) resource["properties"] = properties;
    }

    public async ValueTask DisposeAsync() => await app.DisposeAsync();
}
