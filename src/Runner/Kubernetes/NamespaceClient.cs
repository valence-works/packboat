using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

// Deliberately independent of the current kubectl context. The runner reads a rotating token on each request.
internal sealed class NamespaceClient : IDisposable
{
    private readonly string tokenFile;
    private readonly X509Certificate2 ca;
    private readonly HttpClient http;
    public Guid Organization { get; }
    public KubernetesPlacement Target { get; }

    internal NamespaceClient(IConfiguration section)
    {
        var managed = section.GetValue<bool>("Managed");
        if (!Guid.TryParse(section["OrganizationId"], out var org) || org == Guid.Empty ||
            section["Namespace"] is not { Length: > 0 and <= 63 } ns ||
            !Regex.IsMatch(ns, @"\A[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\z") || ns.StartsWith("kube-") || ns == "default" ||
            section["Platform"] is not ("linux/amd64" or "linux/arm64") ||
            !Uri.TryCreate(section["Server"], UriKind.Absolute, out var server) || server.Scheme != "https" ||
            server.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6) ||
            !managed && (!IPAddress.TryParse(server.Host, out var ip) || !IPAddress.IsLoopback(ip)) ||
            server.AbsolutePath != "/" || server.UserInfo.Length != 0 || server.Query.Length != 0 || server.Fragment.Length != 0 ||
            section["CaFile"] is not { } cert || !Path.IsPathFullyQualified(cert) ||
            section["TokenFile"] is not { } token || !Path.IsPathFullyQualified(token) || !File.Exists(token))
            throw new InvalidOperationException("Set a dedicated workspace, namespace, Linux platform, HTTPS API (loopback unless managed), CA and token file.");
        Organization = org;
        tokenFile = token;
        ca = X509Certificate2.CreateFromPem(File.ReadAllText(cert));
        var key = $"{server}|{org:N}|{ns}|{ca.GetCertHashString(HashAlgorithmName.SHA256)}";
        var profile = managed ? new KubernetesProfile(section["PullSource"], section["Mirror"], section["PullSecret"]) : null;
        if (profile is { } p && (
            p.PullSource is null && (p.Mirror is not null || p.PullSecret is not null) ||
            p.PullSource is { } source && !Regex.IsMatch(source, @"\A[a-z0-9][a-z0-9-]{0,62}\z") ||
            p.PullSecret is { } secret && !Regex.IsMatch(secret, @"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\z") ||
            p.Mirror is { } mirror && (!Uri.TryCreate("https://" + mirror, UriKind.Absolute, out var uri) ||
                uri.IsLoopback || uri.Authority != mirror || uri.UserInfo.Length != 0 || uri.Port == 0)))
            throw new InvalidOperationException("Check the managed pull source, registry host and existing pull Secret name.");
        Target = new(ns, section["Platform"]!, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))), profile);
        var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
        handler.SslOptions.CertificateChainPolicy = new()
        {
            TrustMode = X509ChainTrustMode.CustomRootTrust, CustomTrustStore = { ca },
            RevocationMode = X509RevocationMode.NoCheck, DisableCertificateDownloads = true
        };
        http = new(handler) { BaseAddress = new Uri(server, $"api/v1/namespaces/{ns}/"), Timeout = TimeSpan.FromSeconds(8) };
    }

    private async Task<JsonElement?> SendAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", (await File.ReadAllTextAsync(tokenFile, ct)).Trim());
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.NotFound && method != HttpMethod.Post) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
    }

    private string Resource(string kind) => kind switch
    {
        "deployments" => $"/apis/apps/v1/namespaces/{Target.Namespace}/deployments",
        "networkpolicies" => $"/apis/networking.k8s.io/v1/namespaces/{Target.Namespace}/networkpolicies",
        _ => kind
    };

    public async Task<bool> AllowedAsync(string group, string resource, string verb, CancellationToken ct)
    {
        var result = await SendAsync(HttpMethod.Post, "/apis/authorization.k8s.io/v1/selfsubjectaccessreviews", new
        {
            apiVersion = "authorization.k8s.io/v1", kind = "SelfSubjectAccessReview",
            spec = new { resourceAttributes = new { @namespace = Target.Namespace, group, resource, verb } }
        }, ct);
        return result!.Value.GetProperty("status").GetProperty("allowed").GetBoolean();
    }

    public async Task<JsonElement[]> PodsAsync(Guid app, Guid member, CancellationToken ct)
    {
        var selector = Uri.EscapeDataString($"packboat.dev/application={app:N},packboat.dev/member={member:N}");
        var result = await SendAsync(HttpMethod.Get, "pods?labelSelector=" + selector, null, ct);
        return result!.Value.GetProperty("items").EnumerateArray().ToArray();
    }

    public async Task<Guid> CreateAsync(string kind, object body, CancellationToken ct) =>
        (await SendAsync(HttpMethod.Post, Resource(kind), body, ct))!.Value.GetProperty("metadata").GetProperty("uid").GetGuid();

    public Task<JsonElement?> ReadAsync(string kind, string name, CancellationToken ct) =>
        SendAsync(HttpMethod.Get, Resource(kind) + "/" + name, null, ct);

    public async Task RemoveAsync(string kind, string name, Guid uid, CancellationToken ct) =>
        await SendAsync(HttpMethod.Delete, Resource(kind) + "/" + name, new { apiVersion = "v1", kind = "DeleteOptions",
            propagationPolicy = "Background", preconditions = new { uid } }, ct);

    public void Dispose() { http.Dispose(); ca.Dispose(); }
}
