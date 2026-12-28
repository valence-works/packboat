using System.Buffers.Text;
using System.IO.Enumeration;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Packboat.CloudAccess;

/// <summary>Which login Packboat uses, and the one resource group in which it works. It is not secret.</summary>
public sealed partial record AzureLogin(Guid Tenant, Guid Subscription, Guid Client, string Group)
{
    public const string Form = "tenant/subscription/client/resource-group";

    public static AzureLogin? Read(string text) => text.Trim().Split('/') is [var tenant, var subscription, var client, var group] &&
        Guid.TryParse(tenant, out var tenantId) && Guid.TryParse(subscription, out var subscriptionId) && Guid.TryParse(client, out var clientId) && IsGroup(group)
        ? new(tenantId, subscriptionId, clientId, group) : null;

    /// <summary>The name of a resource group ends up in addresses, so nothing else may.</summary>
    public static bool IsGroup(string name) => GroupName().IsMatch(name);

    public override string ToString() => $"{Tenant}/{Subscription}/{Client}/{Group}";

    [GeneratedRegex(@"\A[A-Za-z0-9_-][A-Za-z0-9._-]{0,88}[A-Za-z0-9_-]\z|\A[A-Za-z0-9_-]\z")] private static partial Regex GroupName();
}

/// <summary>What Azure said, or why it couldn't be asked, for the person who gave the login.</summary>
/// <param name="early">Whether waiting can help. Azure needs a few minutes before a new login works everywhere.</param>
/// <param name="expired">Whether the login needs a new secret.</param>
public sealed class AzureException(string message, bool early = false, bool expired = false) : Exception(message)
{
    public bool Early => early;
    public bool Expired => expired;
}

public sealed record AzureResource(string Name, string Type, Dictionary<string, string>? Tags)
{
    public string? Tag(string name) => Tags?.GetValueOrDefault(name);
}

/// <summary>Asks Azure as Packboat's login. It only reads. The worker makes the changes.</summary>
public sealed class AzureAccount(HttpClient http, AzureLogin login, string secret)
{
    private string Group => $"/subscriptions/{login.Subscription}/resourceGroups/{login.Group}";
    private string? token;

    /// <summary>What Packboat does in the resource group, with the role that allows it.</summary>
    private static readonly (string Action, string Role)[] Needed =
        [("Microsoft.App/containerApps/write", "Contributor"), ("Microsoft.Authorization/roleAssignments/write", "Role Based Access Control Administrator")];

    /// <returns>The object ID of the login, which Azure uses when it gives access.</returns>
    public async Task<Guid> SignInAsync(CancellationToken ct)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials", ["client_id"] = login.Client.ToString(), ["client_secret"] = secret, ["scope"] = "https://management.azure.com/.default"
        });
        using var request = new HttpRequestMessage(HttpMethod.Post, $"https://login.microsoftonline.com/{login.Tenant}/oauth2/v2.0/token") { Content = form };
        var (status, body) = await SendAsync(request, ct);
        if (status != HttpStatusCode.OK)
        {
            // Such as "AADSTS7000222: The provided client secret keys for app '...' are expired. Visit ... Trace ID: ...".
            var reason = Text(body, "error_description")?.Split('\n', '\r')[0].Split(" Trace ID")[0] ?? $"HTTP {(int)status}";
            if (reason.StartsWith("AADSTS7000215", StringComparison.Ordinal)) reason += " If you made this secret just now, try again in a minute.";
            throw new AzureException($"Azure doesn't accept the login. {reason}", early: reason.StartsWith("AADSTS700016", StringComparison.Ordinal),
                expired: reason.StartsWith("AADSTS7000222", StringComparison.Ordinal));
        }
        token = Text(body, "access_token") ?? throw new AzureException("Azure returned no access token.");
        using var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(token.Split('.')[1]));
        return claims.RootElement.GetProperty("oid").GetGuid();
    }

    /// <summary>Checks that Packboat can work in the resource group.</summary>
    /// <returns>The region of the resource group.</returns>
    public async Task<string> CheckAsync(CancellationToken ct)
    {
        var group = await ReadAsync($"{Group}?api-version=2022-09-01", ct);
        var rows = await PagesAsync($"{Group}/providers/Microsoft.Authorization/permissions?api-version=2022-04-01", ct);
        foreach (var (action, role) in Needed)
            if (!rows.Any(row => Has(row, "actions", action) && !Has(row, "notActions", action)))
                throw new AzureException($"The login has no role {role} on the resource group {login.Group}.", early: true);
        return group.GetProperty("location").GetString()!;

        static bool Has(JsonElement row, string list, string action) => row.TryGetProperty(list, out var actions) &&
            actions.EnumerateArray().Any(pattern => FileSystemName.MatchesSimpleExpression(pattern.GetString(), action));
    }

    public async Task<IReadOnlyList<AzureResource>> ListAsync(CancellationToken ct) =>
        [.. (await PagesAsync($"{Group}/resources?api-version=2021-04-01", ct)).Select(row => row.Deserialize<AzureResource>(JsonSerializerOptions.Web)!)];

    private async Task<IReadOnlyList<JsonElement>> PagesAsync(string address, CancellationToken ct)
    {
        var rows = new List<JsonElement>();
        for (var next = address; next is not null;)
        {
            var page = await ReadAsync(next, ct);
            rows.AddRange(page.GetProperty("value").EnumerateArray());
            next = Text(page, "nextLink");
        }
        return rows;
    }

    private async Task<JsonElement> ReadAsync(string address, CancellationToken ct)
    {
        var url = new Uri(new Uri("https://management.azure.com"), address);
        // The next page is an address that Azure sends, and the request carries the token.
        if (url.Host != "management.azure.com" || url.Scheme != Uri.UriSchemeHttps) throw new AzureException("Azure returned an unexpected link.");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var (status, body) = await SendAsync(request, ct);
        return status switch
        {
            HttpStatusCode.OK => body,
            HttpStatusCode.Forbidden => throw new AzureException($"The login has no access to the resource group {login.Group}.", early: true),
            HttpStatusCode.NotFound => throw new AzureException($"There is no resource group {login.Group} in this subscription."),
            _ => throw new AzureException($"Azure didn't answer as expected (HTTP {(int)status}).")
        };
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        try
        {
            using var response = await http.SendAsync(request, ct);
            try { return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(ct)); }
            catch (JsonException) { return (response.StatusCode, default); }
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new AzureException($"This server can't reach {request.RequestUri!.Host}.");
        }
    }

    private static string? Text(JsonElement body, string name) =>
        body.ValueKind == JsonValueKind.Object && body.TryGetProperty(name, out var value) ? value.GetString() : null;
}
