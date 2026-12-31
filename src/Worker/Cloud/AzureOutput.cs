using System.Collections.Concurrent;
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
    private readonly ConcurrentDictionary<string, string> answers = [];

    /// <summary>Adds a line of Packboat itself.</summary>
    public void Say(AzureService service, string text, bool problem = false) =>
        output.Add(service.Name, new(pace.Clock.GetUtcNow().UtcDateTime, OutputSource.Packboat, text, problem));

    /// <summary>The HTTP status that the health check of this service got the last time that it failed. Null when nothing answered, or when Azure didn't say.</summary>
    public string? Answer(AzureService service) => answers.GetValueOrDefault(service.Name);

    /// <summary>Starts to read about this revision, also when Azure still has to make it.</summary>
    public void Follow(AzureService service, string revision)
    {
        if (followed.ContainsKey(service.App)) return;
        var door = new Door(apps, service.App);
        followed[service.App] = Task.WhenAll(Task.Run(() => FollowEventsAsync(service, revision, door, stop.Token)), Task.Run(() => FollowCopiesAsync(service, revision, door, stop.Token)));
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        await Task.WhenAll(followed.Values);
        stop.Dispose();
    }

    private async Task FollowEventsAsync(AzureService service, string revision, Door door, CancellationToken ct)
    {
        var silent = new HashSet<string>();
        for (var failures = 0; !ct.IsCancellationRequested; await PauseAsync(failures, pace.Interval, ct))
        {
            try
            {
                // The app of a first deployment has no stream until Azure accepted it.
                if (await door.OpenAsync(ct) is { } open)
                    await ReadAsync(open.Events, open.Token, (row, line) =>
                    {
                        failures = 0;
                        // Azure cuts off the revision in what it says about a copy. The name of the copy has all of it.
                        if (Text(row, "ReplicaName") is { Length: > 0 } copy ? !copy.StartsWith(revision + "-", StringComparison.Ordinal) :
                            Text(row, "RevisionName") is { Length: > 0 } other && other != revision) return;
                        var text = Text(row, "Msg") ?? line;
                        if (Noise().IsMatch(Text(row, "Reason") ?? "") || Bookkeeping().IsMatch(text)) return;
                        if (Probe().Match(text) is { Success: true } probe)
                        {
                            // A version that ran before comes with its old events, and those must not take the place of a new one.
                            if (Time(Text(row, "TimeStamp")) < output.Since) return;
                            // Azure says this for every try, so once is enough. One try says little, so only the stop after many of them is a problem.
                            text = probe.Groups[1].Value == "Liveness" ? $"It didn’t answer on port {service.Port}, although it did before." :
                                probe.Groups[1].Value != "Readiness" || service.Readiness is not { } path ? $"It didn’t answer on port {service.Port}." :
                                $"Its check on {path} didn’t succeed{(probe.Groups[2].Success ? $" (HTTP {probe.Groups[2].Value})" : "")}.";
                            if (probe.Groups[2].Success) answers[service.Name] = probe.Groups[2].Value;
                            else answers.TryRemove(service.Name, out _);
                            if (silent.Add(text)) Add(service, row, text, OutputSource.Azure, false);
                            return;
                        }
                        if (text.EndsWith("reason 'ProbeFailure'", StringComparison.Ordinal)) text = "Azure stopped it, because it didn’t answer in time.";
                        Add(service, row, text, OutputSource.Azure, Text(row, "Type") is { Length: > 0 } type && type != "Normal");
                    }, ct);
                failures = 0;
            }
            catch (Exception error)
            {
                // The rollout ended. This may also come as another error than a cancellation.
                if (ct.IsCancellationRequested) return;
                door.Refuses(error);
                if (++failures >= 3) Miss(service, door, error);
            }
        }
    }

    /// <summary>Says once for each service that output is missing.</summary>
    private void Miss(AzureService service, Door door, Exception error)
    {
        if (door.Missed()) return;
        Say(service, $"Packboat can’t read all output of this service{((error as HttpRequestException)?.StatusCode is { } status ? $" (HTTP {(int)status})" : "")}. The deployment itself continues.");
    }

    private async Task FollowCopiesAsync(AzureService service, string revision, Door door, CancellationToken ct)
    {
        var copies = new Dictionary<string, (int? Number, Task Reads)>();
        // Whether each copy that exists now has started its program.
        IReadOnlyDictionary<string, bool> present = new Dictionary<string, bool>();
        for (var failures = 0; !ct.IsCancellationRequested; await PauseAsync(failures, copies.Count == 0 ? pace.Interval : pace.Interval * 3, ct))
        {
            try
            {
                present = (await apps.CopiesAsync(service.App, revision, ct)).ToDictionary(copy => copy.Name, copy => copy.Started);
                foreach (var name in present.Keys)
                {
                    var known = copies.TryGetValue(name, out var copy);
                    if (known && !copy.Reads.IsCompleted) continue;
                    int? number = known ? copy.Number : copies.Count == 0 ? null : copies.Count + 1;
                    copies[name] = (number, FollowCopyAsync(service, revision, name, number, door, () => present.TryGetValue(name, out var started) ? started : null, ct));
                }
                failures = 0;
            }
            catch (Exception error)
            {
                if (ct.IsCancellationRequested) break;
                if (++failures >= 3) Miss(service, door, error);
            }
        }
        await Task.WhenAll(copies.Values.Select(copy => copy.Reads));
    }

    /// <summary>A program that stops also ends its stream. The next connection then gives what the one after it prints.</summary>
    private async Task FollowCopyAsync(AzureService service, string revision, string copy, int? number, Door door, Func<bool?> started, CancellationToken ct)
    {
        DateTimeOffset? missing = null;
        // A program that keeps stopping runs only for a moment, so come back soon.
        for (var failures = 0; !ct.IsCancellationRequested && started() is not null; await PauseAsync(failures, failures == 0 ? pace.Interval / 4 : pace.Interval, ct))
        {
            var opened = false;
            try
            {
                if (await door.OpenAsync(ct) is { } open)
                {
                    opened = true;
                    await ReadAsync(apps.ConsoleStream(open.Events, service.App, revision, copy), open.Token, (row, line) =>
                    {
                        missing = null;
                        // The container runtime puts the stream and "full" or "partial" in front of a line.
                        var text = Prefix().Replace(Text(row, "Log") ?? line, "");
                        // Azure says these itself, in between what the program prints.
                        if (text.StartsWith("Connecting to the container '", StringComparison.Ordinal) || text.StartsWith("Successfully Connected to container: '", StringComparison.Ordinal) ||
                            text.StartsWith("No logs since last ", StringComparison.Ordinal)) return;
                        Add(service, row, text, OutputSource.Program, false, number);
                    }, ct);
                }
                failures = 0;
                missing = null;
            }
            catch (Exception error)
            {
                if (ct.IsCancellationRequested) return;
                var closed = door.Refuses(error) || !opened;
                // Asking the stream again costs the rollout nothing, unless Azure says that this is too often.
                failures = closed || error is HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } ? failures + 1 : 0;
                // It has no stream before its program starts, and a program may print nothing for a long time.
                var quiet = error is OperationCanceledException { InnerException: not TimeoutException };
                missing = closed || started() == true && !quiet ? missing ?? pace.Clock.GetUtcNow() : null;
                // A program that keeps stopping has no stream for a moment, until the next look at its copies knows that.
                if (pace.Clock.GetUtcNow() - missing >= pace.Interval * 6) Miss(service, door, error);
            }
        }
    }

    private void Add(AzureService service, JsonObject? row, string text, OutputSource source, bool problem, int? copy = null)
    {
        var time = Time(Text(row, "TimeStamp"));
        output.Add(service.Name, new(time ?? pace.Clock.GetUtcNow().UtcDateTime, source, text, problem, copy), timed: time is not null);
    }

    private static string? Text(JsonObject? row, string field) => row?[field] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <summary>Also reads "2026-12-30 12:00:00 +0000 UTC".</summary>
    private static DateTime? Time(string? text) => DateTimeOffset.TryParse(text?.Replace(" +0000 UTC", "Z", StringComparison.Ordinal), CultureInfo.InvariantCulture,
        DateTimeStyles.AssumeUniversal, out var time) ? time.UtcDateTime : null;

    /// <summary>Reads one stream until it ends. A line that is no JSON comes without a row.</summary>
    private async Task ReadAsync(Uri address, string token, Action<JsonObject?, string> read, CancellationToken ct)
    {
        using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, address + Query);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode) throw new HttpRequestException(null, null, response.StatusCode);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
        while (true)
        {
            // A connection can be gone without anybody saying so.
            quiet.CancelAfter(Silence);
            if (await reader.ReadLineAsync(quiet.Token) is not { } line) return;
            JsonObject? row = null;
            try { row = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { }
            read(row, line);
        }
    }

    /// <summary>After a failure it waits longer every time, because Azure limits how often somebody may ask, and the rollout asks too.</summary>
    private static async Task PauseAsync(int failures, TimeSpan time, CancellationToken ct)
    {
        time *= 1 << Math.Min(failures, 4);
        // Without a real pause, a stream that ends at once would keep a whole processor busy.
        try { await Task.Delay(time < Shortest ? Shortest : time, ct); }
        catch (OperationCanceledException) { }
    }

    /// <summary>The address and the token of the streams of one app. Every reader of that app shares them, so Azure is asked only once.</summary>
    private sealed class Door(ContainerApps apps, string app)
    {
        private readonly SemaphoreSlim one = new(1);
        private Uri? events;
        private string? token;
        private int missed;

        /// <returns>Null until the app exists.</returns>
        public async Task<(Uri Events, string Token)?> OpenAsync(CancellationToken ct)
        {
            await one.WaitAsync(ct);
            try
            {
                events ??= await apps.EventStreamAsync(app, ct);
                return events is null ? null : (events, token ??= await apps.StreamTokenAsync(app, ct));
            }
            finally { one.Release(); }
        }

        /// <returns>False only the first time.</returns>
        public bool Missed() => Interlocked.Exchange(ref missed, 1) == 1;

        /// <summary>A token works for a limited time, so ask for another one when it is refused.</summary>
        public bool Refuses(Exception error)
        {
            if (error is not HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden }) return false;
            token = null;
            return true;
        }
    }

    // An empty line is only the letter.
    [GeneratedRegex("^(std(out|err) )?[FP]( |$)")]
    private static partial Regex Prefix();

    [GeneratedRegex("^Probe of (\\w+) failed(?:.*status code: ([1-5][0-9]{2})$)?")]
    private static partial Regex Probe();

    // That somebody started to listen, and the part of Azure that changes the number of copies. Packboat sets a fixed number, and Azure warns about that every time.
    [GeneratedRegex("^(StartingGettingEvents|ConnectedToEventsServer|KEDA.*|ScaledObject.*|RollingRevisionCompleted|ContainerAppReady)$")]
    private static partial Regex Noise();

    // What Azure writes about its own settings, and what it repeats about a failing check. Packboat already says when a service is live, and what its check gives.
    [GeneratedRegex("^(No revision restart|Successfully updated containerApp|Setting a traffic weight|Container app failed readiness probe$|Readiness Probe reached failure threshold )|No new revision was provisioned")]
    private static partial Regex Bookkeeping();
}
