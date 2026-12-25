using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal static class Workload
{
    // The local Pod mode preserves restart rules. Managed mode requires continuous operation.
    public static IEnumerable<(string Kind, object Body)> Objects(KubernetesPlan plan, int index)
    {
        var request = plan.Request;
        var managed = plan.Target.Managed;
        var app = request.Application;
        var member = app.Members[index];
        var start = request.Starts[index];
        var name = member.NetworkName!;
        var labels = new Dictionary<string, string> { ["app.kubernetes.io/managed-by"] = "packboat",
            ["packboat.dev/application"] = app.Id.ToString("N"), ["packboat.dev/member"] = member.Launch.Id.ToString("N") };
        var metadata = new { name, labels };
        var settings = member.Launch.Source!.Container!;
        var ports = app.Connections!.Where(c => c.Provider == member.Service).Select(c => c.Port)
            .Append(member.Launch.ContainerPort).OfType<int>().Distinct().Order().ToArray();
        // A headless Service preserves a host-only connection whose port the image knows.
        if (ports.Length > 0)
            yield return ("services", new { apiVersion = "v1", kind = "Service", metadata,
                spec = new { selector = labels, ports = ports.Select(port => new { name = $"tcp-{port}", port }) } });
        else if (app.Connections!.Any(c => c.Provider == member.Service))
            yield return ("services", new { apiVersion = "v1", kind = "Service", metadata, spec = new { clusterIP = "None", selector = labels } });
        if (managed is not null)
        {
            // The namespace default denies ingress. Open only declared TCP links from this instance.
            var rules = app.Connections!.Where(c => c.Provider == member.Service && c.Port is not null)
                .Select(c => (c.Consumer, c.Port)).Distinct().Select(link =>
                {
                    var caller = app.Members.Single(m => m.Service == link.Consumer);
                    var matchLabels = new Dictionary<string, string> {
                        ["packboat.dev/application"] = app.Id.ToString("N"),
                        ["packboat.dev/member"] = caller.Launch.Id.ToString("N")
                    };
                    return new { from = new[] { new { podSelector = new { matchLabels } } },
                        ports = new[] { new { port = link.Port, protocol = "TCP" } } };
                }).ToArray();
            if (rules.Length > 0)
                yield return ("networkpolicies", new { apiVersion = "networking.k8s.io/v1", kind = "NetworkPolicy", metadata,
                    spec = new { podSelector = new { matchLabels = labels }, policyTypes = new[] { "Ingress" }, ingress = rules } });
        }
        var container = new JsonObject
        {
            ["name"] = "workload", ["image"] = managed?.Image(member.Launch.Source) ?? start.Image,
            ["imagePullPolicy"] = managed is null ? "IfNotPresent" : "Always",
            ["securityContext"] = new JsonObject
            {
                ["allowPrivilegeEscalation"] = false,
                ["capabilities"] = new JsonObject { ["drop"] = new JsonArray("ALL") }
            }
        };
        if (settings.User is { } uid) container["securityContext"]!["runAsUser"] = int.Parse(uid);
        if (start.Variables is { Length: > 0 } values)
        {
            // envFrom preserves literal values (including dollar signs) without exposing them in Pod specs.
            yield return ("secrets", new { apiVersion = "v1", kind = "Secret", metadata, type = "Opaque",
                immutable = true, stringData = values.ToDictionary(v => v.Name, v => v.Value) });
            container["envFrom"] = new JsonArray(new JsonObject { ["secretRef"] = new JsonObject { ["name"] = name } });
        }
        if (member.DatabaseGrant is { } grant)
        {
            var prefix = grant.Binding.Prefix;
            var env = new JsonArray(new JsonObject { ["name"] = prefix + "HOST", ["value"] = grant.Host });
            foreach (var key in new[] { "USER", "PASSWORD", "DATABASE" })
                env.Add(new JsonObject { ["name"] = prefix + key, ["valueFrom"] = new JsonObject {
                    ["secretKeyRef"] = new JsonObject { ["name"] = $"pb-binding-{grant.Id:N}", ["key"] = key } } });
            // Kubernetes fills in the values of the variables above it.
            if (grant.Binding.ConnectionString is { } whole)
                env.Add(new JsonObject { ["name"] = whole, ["value"] = ResourceBinding.PostgresConnection(
                    $"$({prefix}HOST)", $"$({prefix}DATABASE)", $"$({prefix}USER)", $"$({prefix}PASSWORD)") });
            container["env"] = env;
        }
        if (member.ReadinessPath is { } path)
            container["readinessProbe"] = new JsonObject { ["httpGet"] = new JsonObject { ["path"] = path,
                ["port"] = member.Launch.ContainerPort }, ["periodSeconds"] = 2, ["timeoutSeconds"] = 2 };
        var spec = new {
            imagePullSecrets = managed?.PullSecret is { } secret && managed.PullSource == member.Launch.Source.SourceId
                ? new[] { new { name = secret } } : [],
            automountServiceAccountToken = false, enableServiceLinks = false, terminationGracePeriodSeconds = 5,
            securityContext = new { seccompProfile = new { type = "RuntimeDefault" } },
            nodeSelector = new Dictionary<string, string> { ["kubernetes.io/os"] = "linux",
                ["kubernetes.io/arch"] = member.Launch.Source.Platform.Split('/')[1] },
            restartPolicy = settings.Restart switch { "unless-stopped" => "Always", "on-failure" => "OnFailure", _ => "Never" },
            containers = new[] { container }
        };
        if (managed is null)
        {
            yield return ("pods", new { apiVersion = "v1", kind = "Pod", metadata, spec });
            yield break;
        }
        container["resources"] = new JsonObject {
            ["requests"] = new JsonObject { ["cpu"] = KubernetesProfile.CpuRequest, ["memory"] = KubernetesProfile.MemoryRequest },
            ["limits"] = new JsonObject { ["cpu"] = KubernetesProfile.CpuLimit, ["memory"] = KubernetesProfile.MemoryLimit }
        };
        yield return ("deployments", new { apiVersion = "apps/v1", kind = "Deployment", metadata,
            spec = new { replicas = 1, revisionHistoryLimit = 1, progressDeadlineSeconds = 120,
                strategy = new { type = "Recreate" }, selector = new { matchLabels = labels },
                template = new { metadata = new { labels }, spec } } });
    }
}
