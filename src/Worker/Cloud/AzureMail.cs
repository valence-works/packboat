using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
    private const int Every = 15 * 60, Usual = 200;
    /// <summary>Change this together with the places, the interval or another setting. Existing rules then follow.</summary>
    private const string Settings = "1 ";
    private const string MadeFrom = "packboat-made-from";
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);
    private string Insights => $"{scope.SubscriptionPath}/resourceGroups/{scope.ResourceGroup}/providers/Microsoft.Insights";
    private string Results => $"{Insights}/components/{environment.EnvironmentId.Split('/')[^1]}-tests";

    /// <summary>
    /// Makes or changes what isn't right yet. The rule stays as it is after a rollback, so an alert that is active then still ends with an
    /// e-mail that the site is back.
    /// </summary>
    /// <returns>Whether Azure sends e-mails to this address, or null when it doesn't say.</returns>
    public async Task<bool?> ApplyAsync(string name, MailRule rule, CancellationToken ct)
    {
        var (test, group) = ($"{Insights}/webtests/{name}", $"{Insights}/actionGroups/{name}");
        if (await azure.ReadAsync(Results, "2020-02-02", ct) is null)
            await PutAsync(Results, "2020-02-02", scope.Location, new() { ["Application_Type"] = "web", ["WorkspaceResourceId"] = environment.LogWorkspaceId }, "", ct, kind: "web");
        await ReceiveAsync(group, rule, ct);
        await TestAsync(test, name, rule, ct);
        var (alert, made) = ($"{Insights}/metricAlerts/{name}", $"{rule.Application} {rule.Address}");
        if (Is(await azure.ReadAsync(alert, "2018-03-01", ct), made)) return await ConfirmedAsync(group, ct);
        await PutAsync(alert, "2018-03-01", "global", new()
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
        }, made, ct, linked: true);
        return await ConfirmedAsync(group, ct);
    }

    /// <summary>
    /// Azure sends a code to a new address, and nothing else until somebody enters it. The code works for 30 minutes. There is no request
    /// for a new one, but an address that is taken away and added again gets one.
    /// </summary>
    private async Task ReceiveAsync(string group, MailRule rule, CancellationToken ct)
    {
        var made = $"{rule.Email} {rule.AskedUtc.Ticks}";
        var before = await azure.ReadAsync(group, "2023-01-01", ct);
        if (Is(before, made)) return;
        if (Receiver(before) is { } old && rule.Email.Equals((string?)old["emailAddress"], StringComparison.OrdinalIgnoreCase) && await ConfirmedAsync(group, ct) != true)
            await PutAsync(group, "2023-01-01", "global", Receivers([]), "", ct);
        await PutAsync(group, "2023-01-01", "global", Receivers([new() { ["name"] = "email", ["emailAddress"] = rule.Email, ["useCommonAlertSchema"] = true }]), made, ct);

        static JsonObject Receivers(JsonObject[] receivers) => new() { ["groupShortName"] = "Packboat", ["enabled"] = true, ["emailReceivers"] = new JsonArray([.. receivers]) };
    }

    private static JsonNode? Receiver(JsonObject? group) => group?["properties"]?["emailReceivers"]?.AsArray().FirstOrDefault();

    /// <summary>
    /// Only a preview of Azure's API tells this. The others call every address "Enabled". A preview can fail or end, and everything else
    /// works without it.
    /// </summary>
    private async Task<bool?> ConfirmedAsync(string group, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        try
        {
            using var response = await azure.SendAsync(HttpMethod.Get, AzureManagement.Url(group, "2026-03-01-preview"), null, limit.Token);
            if (!response.IsSuccessStatusCode) return null;
            return (string?)Receiver(await response.Content.ReadFromJsonAsync<JsonObject>(limit.Token))?["verificationStatus"] switch
            {
                "Verified" or "LegacyAllowed" => true,
                "VerificationPending" => false,
                _ => null
            };
        }
        catch (Exception error) when (error is CloudOperationException or HttpRequestException or JsonException or OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    private async Task TestAsync(string test, string name, MailRule rule, CancellationToken ct)
    {
        var made = $"{rule.Address} {rule.Release}";
        var before = await azure.ReadAsync(test, "2022-06-15", ct);
        if (Is(before, made)) return;
        var expected = await ExpectedAsync(new(rule.Address), ct) ?? (int?)before?["properties"]?["ValidationRules"]?["ExpectedHttpStatusCode"] ?? Usual;
        await PutAsync(test, "2022-06-15", scope.Location, new()
        {
            ["SyntheticMonitorId"] = name, ["Name"] = name, ["Kind"] = "standard", ["Enabled"] = true, ["Frequency"] = Every, ["Timeout"] = 30, ["RetryEnabled"] = true,
            ["Locations"] = new JsonArray([.. Places.Select(place => new JsonObject { ["Id"] = place })]),
            ["Request"] = new JsonObject { ["RequestUrl"] = rule.Address, ["HttpVerb"] = "GET", ["FollowRedirects"] = true, ["ParseDependentRequests"] = false },
            ["ValidationRules"] = new JsonObject { ["ExpectedHttpStatusCode"] = expected, ["IgnoreHttpStatusCode"] = false }
        }, made, ct, kind: "standard", linked: true);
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

    /// <param name="made">What it is made from, for <see cref="Is"/>.</param>
    private async Task PutAsync(string path, string version, string location, JsonObject properties, string made, CancellationToken ct, string? kind = null, bool linked = false)
    {
        var body = new JsonObject
        {
            ["location"] = location, ["properties"] = properties,
            ["tags"] = new JsonObject { ["managed-by"] = "packboat", ["packboat-environment"] = environmentId.ToString("D"), [MadeFrom] = Mark(made) }
        };
        if (kind is not null) body["kind"] = kind;
        // Azure finds the results of a test through this tag.
        if (linked) body["tags"]!["hidden-link:" + Results] = "Resource";
        using var response = await azure.SendAsync(HttpMethod.Put, AzureManagement.Url(path, version), body, ct);
        await AzureManagement.RequireAsync(response, "switch the e-mail on", ct);
    }

    /// <summary>Whether it was made from this before, so it can stay.</summary>
    private static bool Is(JsonObject? resource, string made) => (string?)resource?["tags"]?[MadeFrom] == Mark(made);
    private static string Mark(string made) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Settings + made)))[..32];

    /// <summary>
    /// Azure's test accepts exactly one status. Most sites answer 200, but an API can answer "not found" at its address and work well.
    /// So it expects what the application answers now.
    /// </summary>
    /// <returns>Null when this visit doesn't tell, because the application fails or is too busy.</returns>
    private async Task<int?> ExpectedAsync(Uri address, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        var next = address;
        for (var steps = 0; steps < 10; steps++)
        {
            HttpResponseMessage response;
            try { response = await http.GetAsync(next, HttpCompletionOption.ResponseHeadersRead, limit.Token); }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested) { return null; }
            using (response)
            {
                var status = (int)response.StatusCode;
                if (status is < 300 or >= 400) return status is >= 500 or 408 or 425 or 429 ? null : status;
                // The worker only visits the application itself.
                if (response.Headers.Location is not { } location || new Uri(next, location) is var found && found.Host != address.Host) return Usual;
                next = found;
            }
        }
        return null;
    }
}
