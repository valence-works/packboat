using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal static class NamespaceReadiness
{
    // Check access as the runner, without reading Secrets or requesting any cluster-wide grants.
    private static readonly (string Group, string Kind, string[] Actions)[] Required =
    [
        ("apps", "deployments", ["get", "create", "delete"]),
        ("networking.k8s.io", "networkpolicies", ["get", "create", "delete"]),
        ("", "pods", ["list"]),
        ("", "services", ["get", "create", "delete"]),
        ("", "secrets", ["create", "delete"])
    ];

    public static async Task<string?> PermissionErrorAsync(NamespaceClient api, CancellationToken ct)
    {
        var checks = Required.SelectMany(r => r.Actions.Select(async verb =>
            await api.AllowedAsync(r.Group, r.Kind, verb, ct) ? null : $"{verb} {r.Kind}"));
        var denied = (await Task.WhenAll(checks)).OfType<string>().ToArray();
        return denied.Length == 0 ? null : $"Ask the namespace operator to grant the runner permission to {string.Join(", ", denied)}.";
    }

    // Policy objects describe intent. Other additive policies and the CNI remain the operator's responsibility.
    public static async Task<string?> IngressRevisionAsync(NamespaceClient api, CancellationToken ct)
    {
        if (await api.ReadAsync("networkpolicies", "packboat-isolation", ct) is not { } policy) return null;
        var meta = policy.GetProperty("metadata");
        var spec = policy.GetProperty("spec");
        if (meta.TryGetProperty("deletionTimestamp", out _) ||
            spec.GetProperty("podSelector").EnumerateObject().Any() ||
            !spec.GetProperty("policyTypes").EnumerateArray().Any(t => t.GetString() == "Ingress") ||
            spec.TryGetProperty("ingress", out var rules) && rules.GetArrayLength() > 0) return null;
        return meta.GetProperty("uid").GetString() + "." + meta.GetProperty("resourceVersion").GetString();
    }
}
