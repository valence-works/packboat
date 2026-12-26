using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// Looks at an application in Container Apps: at every copy, and at the public address like a visitor would. Azure's own health of a
/// revision isn't enough. It stays "Healthy" when a program hangs, fails its readiness check or answers everything with an error.
/// </summary>
internal sealed class AzureApplicationCheck(ContainerApps apps, HttpClient http, AzureEnvironment environment)
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    public Task<ServiceObservation[]> RunAsync(AzureRelease release, CancellationToken ct) =>
        Task.WhenAll(release.Services.Select(service => ObserveAsync(service, release.Revision(service), ct)));

    private async Task<ServiceObservation> ObserveAsync(AzureService service, string revision, CancellationToken ct)
    {
        if ((await apps.RevisionAsync(service.App, revision, ct))?["properties"] is not { } state) return new(service.Name, 0, [], "It no longer exists in Azure.");
        // Azure lists the copies of a stopped revision for another half minute, and answers its visitors with "not found".
        if ((bool?)state["active"] != true) return new(service.Name, 0, [], "Somebody stopped it in Azure.");
        var copies = await apps.CopiesAsync(service.App, revision, ct);
        var site = service.Public ? await VisitAsync($"https://{service.App}.{environment.Domain}/", ct) : null;
        return new(service.Name, copies.Count(copy => copy.Ready), copies.ToDictionary(copy => copy.Name, copy => copy.Restarts),
            copies.Where(copy => !copy.Ready).Select(copy => copy.Problem ?? (copy.Started ? Silent(service) : "It is starting.")).FirstOrDefault(), site);
    }

    private static string Silent(AzureService service) =>
        service.Readiness is { } path ? $"It runs, but its check on {path} fails." : $"It runs, but doesn’t answer on port {service.Port}.";

    /// <returns>What is wrong, or null. An answer such as "not found" or "sign in first" also shows that the program works.</returns>
    private async Task<string?> VisitAsync(string address, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        try
        {
            using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            return (int)response.StatusCode >= 500 ? $"The public address answers with HTTP {(int)response.StatusCode}." : null;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return error is HttpRequestException ? "The public address doesn’t answer." : $"The public address doesn’t answer within {Patience.TotalSeconds:0} seconds.";
        }
    }
}
