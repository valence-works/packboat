using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Worker;

/// <summary>
/// Reads along while a rollout runs: what Azure does with each app, and what its programs print. It uses the same two streams as
/// "az containerapp logs show". Whatever goes wrong here never stops the rollout, and only leaves lines out.
/// </summary>
internal sealed partial class AzureOutput(HttpClient http, ContainerApps apps, RolloutOutput output, AzureRolloutPace pace) : IAsyncDisposable
{
    /// <summary>Azure gives at most this many earlier lines.</summary>
    private const string Query = "?follow=true&output=json&tailLines=300";
    private static readonly TimeSpan Silence = TimeSpan.FromMinutes(2), Shortest = TimeSpan.FromMilliseconds(1);
    private readonly CancellationTokenSource stop = new();
    private readonly Dictionary<string, Task> followed = [];

    /// <summary>Adds a line of Packboat itself.</summary>
    public void Say(AzureService service, string text, bool problem = false) =>
        output.Add(service.Name, new(pace.Clock.GetUtcNow().UtcDateTime, OutputSource.Packboat, text, problem));

    /// <summary>Starts to read about this revision, also when Azure still has to make it.</summary>
    public void Follow(AzureService service, string revision)
    {
        if (!followed.ContainsKey(service.App))
            followed[service.App] = Task.WhenAll(Task.Run(() => FollowEventsAsync(service, revision, stop.Token)), Task.Run(() => FollowCopiesAsync(service, revision, stop.Token)));
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        await Task.WhenAll(followed.Values);
        stop.Dispose();
    }

    private async Task FollowEventsAsync(AzureService service, string revision, CancellationToken ct)
    {
        var said = false;
        for (var failures = 0; !ct.IsCancellationRequested;)
        {
            try
            {
                // The app of a first deployment has no stream until Azure accepted it.
                if (await apps.EventStreamAsync(service.App, ct) is { } address)
                {
                    await ReadAsync(service.App, address, row =>
                    {
                        failures = 0;
                        if ((string?)row["RevisionName"] is { Length: > 0 } other && other != revision) return;
                        // Azure also says that somebody started to listen.
                        if ((string?)row["Reason"] is "StartingGettingEvents" or "ConnectedToEventsServer") return;
                        Add(service, row, "Msg", OutputSource.Azure, (string?)row["Type"] is { Length: > 0 } type && type != "Normal");
                    }, ct);
                    failures = 0;
                }
            }
            catch (Exception error)
            {
                // The rollout ended. This may also come as another error than a cancellation.
                if (ct.IsCancellationRequested) return;
                if (++failures >= 5 && !said)
                {
                    said = true;
                    Say(service, $"Packboat can’t read what Azure says about this service{((error as HttpRequestException)?.StatusCode is { } status ? $" (HTTP {(int)status})" : "")}. The deployment itself continues.");
                }
            }
            await PauseAsync(pace.Interval, ct);
        }
    }

    private async Task FollowCopiesAsync(AzureService service, string revision, CancellationToken ct)
    {
        var copies = new Dictionary<string, Task>();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                foreach (var copy in await apps.CopiesAsync(service.App, revision, ct))
                    if (!copies.ContainsKey(copy.Name)) copies[copy.Name] = FollowCopyAsync(service, revision, copy.Name, copies.Count == 0 ? null : copies.Count + 1, ct);
            }
            catch (Exception) { /* The next round asks again. */ }
            await PauseAsync(pace.Interval, ct);
        }
        await Task.WhenAll(copies.Values);
    }

    /// <summary>A program that stops also ends its stream. The next connection then gives what the one after it prints.</summary>
    private async Task FollowCopyAsync(AzureService service, string revision, string copy, int? number, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (await apps.EventStreamAsync(service.App, ct) is { } address)
                    await ReadAsync(service.App, apps.ConsoleStream(address, service.App, revision, copy), row => Add(service, row, "Log", OutputSource.Program, false, number), ct);
            }
            // It has no stream before its program starts.
            catch (Exception) { }
            // A program that keeps stopping runs only for a moment.
            await PauseAsync(pace.Interval / 4, ct);
        }
    }

    private void Add(AzureService service, JsonObject row, string field, OutputSource source, bool problem, int? copy = null)
    {
        var text = (string?)row[field] ?? "";
        if (source == OutputSource.Program)
        {
            // The container runtime puts the stream and "full" or "partial" in front of a line.
            text = Prefix().Replace(text, "");
            // Azure says these itself, in between what the program prints.
            if (text.StartsWith("Connecting to the container '", StringComparison.Ordinal) || text.StartsWith("Successfully Connected to container: '", StringComparison.Ordinal) ||
                text.StartsWith("No logs since last ", StringComparison.Ordinal)) return;
        }
        output.Add(service.Name, new(Time((string?)row["TimeStamp"]) ?? pace.Clock.GetUtcNow().UtcDateTime, source, text, problem, copy));
    }

    /// <summary>Also reads "2026-12-30 12:00:00 +0000 UTC".</summary>
    private static DateTime? Time(string? text) => DateTimeOffset.TryParse(text?.Replace(" +0000 UTC", "Z", StringComparison.Ordinal), CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal, out var time) ? time.UtcDateTime : null;

    /// <summary>Reads one stream until it ends.</summary>
    private async Task ReadAsync(string app, Uri address, Action<JsonObject> read, CancellationToken ct)
    {
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, address + Query);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await apps.StreamTokenAsync(app, ct));
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException(null, null, response.StatusCode);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        while (true)
        {
            // A connection can be gone without anybody saying so.
            quiet.CancelAfter(Silence);
            if (await reader.ReadLineAsync(quiet.Token) is not { } line) return;
            try
            {
                if (JsonNode.Parse(line) is JsonObject row) read(row);
            }
            // One line that nobody understands is no reason to miss the rest.
            catch (Exception error) when (error is JsonException or InvalidOperationException) { }
        }
    }

    private static async Task PauseAsync(TimeSpan time, CancellationToken ct)
    {
        // Without a real pause, a stream that ends at once would keep a whole processor busy.
        try { await Task.Delay(time < Shortest ? Shortest : time, ct); }
        catch (OperationCanceledException) { }
    }

    [GeneratedRegex("^(std(out|err) )?[FP] ")]
    private static partial Regex Prefix();
}
