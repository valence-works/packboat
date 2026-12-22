using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal static class Workload
{
    // One Pod preserves the application's declared restart semantics. Service DNS is local to this deployment.
    public static IEnumerable<(string Kind, object Body)> Objects(ApplicationRequest request, int index)
    {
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
        var container = new JsonObject
        {
            ["name"] = "workload", ["image"] = start.Image, ["imagePullPolicy"] = "IfNotPresent",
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
            container["env"] = env;
        }
        if (member.ReadinessPath is { } path)
            container["readinessProbe"] = new JsonObject { ["httpGet"] = new JsonObject { ["path"] = path,
                ["port"] = member.Launch.ContainerPort }, ["periodSeconds"] = 2, ["timeoutSeconds"] = 2 };
        yield return ("pods", new { apiVersion = "v1", kind = "Pod", metadata, spec = new {
            automountServiceAccountToken = false, enableServiceLinks = false, terminationGracePeriodSeconds = 5,
            securityContext = new { seccompProfile = new { type = "RuntimeDefault" } },
            nodeSelector = new Dictionary<string, string> { ["kubernetes.io/os"] = "linux",
                ["kubernetes.io/arch"] = member.Launch.Source.Platform.Split('/')[1] },
            restartPolicy = settings.Restart switch { "unless-stopped" => "Always", "on-failure" => "OnFailure", _ => "Never" },
            containers = new[] { container }
        } });
    }
}
