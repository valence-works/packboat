using System.Text.Json;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// Looks at an application in Container Apps: at every copy, at the public address like a visitor would, at the requests that failed, and
/// at the database server. Azure's own health of a
/// revision isn't enough. It stays "Healthy" when a program hangs, fails its readiness check or answers everything with an error.
/// </summary>
internal sealed class AzureApplicationCheck(ContainerApps apps, AzureDatabases databases, HttpClient http, AzureEnvironment environment, TimeProvider clock, ILogger logger)
{
    /// <summary>How long the public address and Azure Monitor may each take.</summary>
    internal TimeSpan Patience { get; init; } = TimeSpan.FromSeconds(10);

    public Task<ServiceObservation[]> RunAsync(AzureRelease release, CancellationToken ct) =>
        Task.WhenAll([.. release.Services.Select(service => ObserveAsync(service, release.Revision(service), ct)),
            .. release.Services.Any(service => service.Database is not null) ? [ObserveServerAsync(ct)] : Array.Empty<Task<ServiceObservation>>()]);

    private async Task<ServiceObservation> ObserveServerAsync(CancellationToken ct)
    {
        var problem = await databases.ProblemAsync(ct);
        return new(ServiceObservation.DatabaseServer, problem is null ? 1 : 0, [], problem);
    }

    private async Task<ServiceObservation> ObserveAsync(AzureService service, string revision, CancellationToken ct)
    {
        if ((await apps.RevisionAsync(service.App, revision, ct))?["properties"] is not { } state) return Gone("It no longer exists in Azure.");
        // Azure lists the copies of a stopped revision for another half minute, and answers its visitors with "not found".
        if ((bool?)state["active"] != true) return Gone("Somebody stopped it in Azure.");
        var requests = service.Http ? RequestsAsync(service.App, revision, ct) : Task.FromResult<RequestCount?>(null);
        var copies = await apps.CopiesAsync(service.App, revision, ct);
        var (site, detour) = service.Public ? await SiteAsync(service.App, revision, ct) : (null, null);
        return new(service.Name, copies.Count(copy => copy.Ready), copies.ToDictionary(copy => copy.Name, copy => copy.Restarts),
            copies.Where(copy => !copy.Ready).Select(copy => Reason(service, copy)).FirstOrDefault(), site, detour, await requests, service.Http && await requests is null);

        ServiceObservation Gone(string reason) => new(service.Name, 0, [], reason, Uncounted: service.Http);
    }

    /// <summary>The numbers come from another part of Azure. When that doesn't answer, this is null and the rest of the check still counts.</summary>
    private async Task<RequestCount?> RequestsAsync(string app, string revision, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        try { return await apps.RequestsAsync(app, revision, clock.GetUtcNow(), limit.Token); }
        catch (Exception error) when (error is CloudOperationException or OperationCanceledException or JsonException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Could not read the number of failed requests of {App} ({ErrorType}). {Reason}", app, error.GetType().Name,
                error is OperationCanceledException ? "Azure Monitor took too long." : (error as CloudOperationException)?.Message);
            return null;
        }
    }

    /// <summary>Why a copy isn't ready. Azure never tells why a program stopped: running out of memory looks the same as any other crash.</summary>
    internal static string Reason(AzureService service, ContainerAppCopy copy) => copy.Problem switch
    {
        { } text when text.Contains("CrashLoopBackOff", StringComparison.Ordinal) => "It crashed, and Azure is starting it again.",
        { } text when text.Contains("PullingImage", StringComparison.Ordinal) => "Azure is pulling its image to start it.",
        { } text => text.TrimEnd('.') + ".",
        null when !copy.Started => "It is starting.",
        null => (service.Readiness, service.Port) switch
        {
            ({ } path, _) => $"It runs, but its check on {path} fails.",
            (_, { } port) => $"It runs, but doesn’t answer on port {port}.",
            _ => "It runs, but isn’t ready."
        }
    };

    /// <summary>Azure also answers for an address that leads nowhere, so a visit alone doesn't tell everything.</summary>
    private async Task<(string? Problem, string? Detour)> SiteAsync(string app, string revision, CancellationToken ct)
    {
        var properties = (await apps.FindAsync(app, ct))?["properties"];
        var ingress = properties?["configuration"]?["ingress"];
        if ((bool?)ingress?["external"] != true) return ("Somebody closed the public address in Azure.", null);
        var elsewhere = ingress["traffic"]?.AsArray().Where(route => (int?)route?["weight"] > 0 && (string?)route["revisionName"] != revision &&
            ((bool?)route["latestRevision"] != true || (string?)properties?["latestRevisionName"] != revision)).Sum(route => (int?)route?["weight"]) ?? 0;
        return (await VisitAsync(AzureApplication.PublicAddress(app, environment.Domain) + "/", ct), elsewhere == 0 ? null : $"Azure sends {elsewhere}% of the visitors to another version.");
    }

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
