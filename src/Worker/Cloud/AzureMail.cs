using System.Net;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// Lets Azure open the public address of an application and send an e-mail when that fails, and another one when it works again.
/// Azure needs four things for it: a place for the results, which the environment shares, and a test, a receiver and a rule.
/// </summary>
internal sealed class AzureMail(AzureManagement azure, AzureCloudScope scope, HttpClient http, AzureEnvironment environment, Guid environmentId)
{
    // Two of these must fail, so trouble at one place sends nothing.
    private static readonly string[] Places = ["emea-nl-ams-azr", "emea-gb-db3-azr", "us-va-ash-azr"];
    private const int Every = 15 * 60;
    private string Insights => $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/providers/Microsoft.Insights";
    private string Results => $"{Insights}/components/{environment.EnvironmentId.Split('/')[^1]}-tests";

    /// <summary>Makes or changes everything. Repeating it changes nothing.</summary>
    public async Task ApplyAsync(string name, MailRule rule, CancellationToken ct)
    {
        var (test, group) = ($"{Insights}/webtests/{name}", $"{Insights}/actionGroups/{name}");
        if (await azure.ReadAsync(Results, "2020-02-02", ct) is null)
            await PutAsync(Results, "2020-02-02", scope.Location, new() { ["Application_Type"] = "web", ["WorkspaceResourceId"] = environment.LogWorkspaceId }, ct, kind: "web");
        await PutAsync(group, "2023-01-01", "global", new()
        {
            ["groupShortName"] = "Packboat", ["enabled"] = true,
            ["emailReceivers"] = new JsonArray(new JsonObject { ["name"] = "email", ["emailAddress"] = rule.Email, ["useCommonAlertSchema"] = true })
        }, ct);
        await PutAsync(test, "2022-06-15", scope.Location, new()
        {
            ["SyntheticMonitorId"] = name, ["Name"] = name, ["Kind"] = "standard", ["Enabled"] = true, ["Frequency"] = Every, ["Timeout"] = 30, ["RetryEnabled"] = true,
            ["Locations"] = new JsonArray([.. Places.Select(place => new JsonObject { ["Id"] = place })]),
            ["Request"] = new JsonObject { ["RequestUrl"] = rule.Address, ["HttpVerb"] = "GET", ["FollowRedirects"] = true, ["ParseDependentRequests"] = false },
            ["ValidationRules"] = new JsonObject { ["ExpectedHttpStatusCode"] = await ExpectedAsync(new(rule.Address), ct), ["IgnoreHttpStatusCode"] = false }
        }, ct, kind: "standard", linked: true);
        await PutAsync($"{Insights}/metricAlerts/{name}", "2018-03-01", "global", new()
        {
            ["description"] = $"{rule.Application} does not answer at {rule.Address}. Open it in Packboat to see what is wrong.",
            ["severity"] = 1, ["enabled"] = true, ["autoMitigate"] = true, ["scopes"] = new JsonArray(test, Results),
            ["evaluationFrequency"] = "PT5M", ["windowSize"] = "PT15M",
            ["criteria"] = new JsonObject
            {
                ["odata.type"] = "Microsoft.Azure.Monitor.WebtestLocationAvailabilityCriteria",
                ["webTestId"] = test, ["componentId"] = Results, ["failedLocationCount"] = 2
            },
            ["actions"] = new JsonArray(new JsonObject { ["actionGroupId"] = group })
        }, ct, linked: true);
    }

    /// <summary>The rule goes first, because each of the others is used by the one before it.</summary>
    public async Task RemoveAsync(string name, CancellationToken ct)
    {
        foreach (var (kind, version) in new[] { ("metricAlerts", "2018-03-01"), ("webtests", "2022-06-15"), ("actionGroups", "2023-01-01") })
        {
            using var response = await azure.SendAsync(HttpMethod.Delete, AzureManagement.Url($"{Insights}/{kind}/{name}", version), null, ct);
            if (response.StatusCode != HttpStatusCode.NotFound) await AzureManagement.RequireAsync(response, "switch the e-mail off", ct);
        }
    }

    private async Task PutAsync(string path, string version, string location, JsonObject properties, CancellationToken ct, string? kind = null, bool linked = false)
    {
        var body = new JsonObject
        {
            ["location"] = location, ["properties"] = properties,
            ["tags"] = new JsonObject { ["managed-by"] = "packboat", ["packboat-environment"] = environmentId.ToString("D") }
        };
        if (kind is not null) body["kind"] = kind;
        // Azure finds the results of a test through this tag.
        if (linked) body["tags"]!["hidden-link:" + Results] = "Resource";
        using var response = await azure.SendAsync(HttpMethod.Put, AzureManagement.Url(path, version), body, ct);
        await AzureManagement.RequireAsync(response, "switch the e-mail on", ct);
    }

    /// <summary>
    /// Azure's test accepts exactly one status. Most sites answer 200, but an API can answer "not found" at its address and work well.
    /// So it expects what the application answers now, unless that is an error.
    /// </summary>
    private async Task<int> ExpectedAsync(Uri address, CancellationToken ct)
    {
        const int Usual = 200;
        var next = address;
        for (var steps = 0; steps < 10; steps++)
        {
            HttpResponseMessage response;
            try { response = await http.GetAsync(next, HttpCompletionOption.ResponseHeadersRead, ct); }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { return Usual; }
            using (response)
            {
                var status = (int)response.StatusCode;
                if (status is < 300 or >= 400) return status >= 500 ? Usual : status;
                // The worker only visits the application itself.
                if (response.Headers.Location is not { } location || new Uri(next, location) is var found && found.Host != address.Host) return Usual;
                next = found;
            }
        }
        return Usual;
    }
}
