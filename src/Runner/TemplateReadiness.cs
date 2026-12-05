using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal static class TemplateReadiness
{
    private static readonly HttpClient TextClient = CreateClient(128);
    private static readonly HttpClient JsonClient = CreateClient(4096);

    private static HttpClient CreateClient(int maxBytes) =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        { Timeout = TimeSpan.FromSeconds(1), MaxResponseContentBufferSize = maxBytes };

    public static async Task<string> ObserveAsync(TemplateProbe? probe, int? port, CancellationToken ct)
    {
        if (probe is null || port is null) return "Unknown";
        try
        {
            var client = probe.Shell is null ? TextClient : JsonClient;
            using var response = await client.GetAsync($"http://127.0.0.1:{port}{probe.Path}", ct);
            if (response.Content.Headers.ContentType?.MediaType != probe.MediaType) return "Unknown";
            var body = await response.Content.ReadAsStringAsync(ct);
            var status = probe.Shell is not { } shell ? body.Trim() :
                probe.JsonShape == "workbench-shell-v1" ? WorkbenchStatus(body, shell) : ShellStatus(body, shell);
            return probe.Responses.FirstOrDefault(r => r.Status == (int)response.StatusCode && r.Body == status)?.State ?? "Unknown";
        }
        catch (Exception error) when (error is HttpRequestException or JsonException || error is OperationCanceledException && !ct.IsCancellationRequested)
        { return "Unknown"; }
    }

    private static string? WorkbenchStatus(string body, string expectedShell)
    {
        using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("shell", out var shell) ||
            shell.ValueKind != JsonValueKind.String || shell.GetString() != expectedShell ||
            !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String)
            return null;
        return status.GetString() switch
        {
            "ready" when root.TryGetProperty("generation", out var generation) && generation.ValueKind == JsonValueKind.Number &&
                generation.TryGetInt32(out var value) && value > 0 => "ready",
            "notstarted" or "starting" or "failed" => status.GetString(),
            _ => null
        };
    }

    private static string? ShellStatus(string body, string expectedShell)
    {
        using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 8, AllowDuplicateProperties = false });
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("status", out var status) ||
            status.ValueKind != JsonValueKind.String || !root.TryGetProperty("shells", out var shells) ||
            shells.ValueKind != JsonValueKind.Array || shells.GetArrayLength() != 1)
            return null;
        var shell = shells[0];
        if (shell.ValueKind != JsonValueKind.Object || !shell.TryGetProperty("name", out var name) ||
            name.ValueKind != JsonValueKind.String || name.GetString() != expectedShell || !shell.TryGetProperty("active", out var active))
            return null;
        return (status.GetString(), active.ValueKind) switch
        {
            ("ready", JsonValueKind.True) => "ready",
            ("not-ready", JsonValueKind.False) => "not-ready",
            _ => null
        };
    }
}
