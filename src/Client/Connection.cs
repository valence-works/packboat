using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Packboat.Client;

/// <summary>Sends requests to one Packboat, and turns its answers into results.</summary>
internal sealed class Connection(HttpClient http)
{
    private const string Broken = "internal-error";
    // Packboat can restart in the middle of a build or a deployment, such as for an update of itself. The work goes on after that.
    private static readonly TimeSpan Patience = TimeSpan.FromMinutes(5);

    /// <summary>How long to wait between two looks at work that is going on.</summary>
    internal TimeSpan Pause { get; init; } = TimeSpan.FromSeconds(3);

    public Task<Result<T>> GetAsync<T>(string address, CancellationToken ct) => SendAsync<T>(HttpMethod.Get, address, null, ct);

    public Task<Result<T>> SendAsync<T>(HttpMethod method, string address, object? body, CancellationToken ct) =>
        SendAsync(method, address, body as HttpContent ?? (body is null ? null : JsonContent.Create(body, JsonTypes.Default.GetTypeInfo(body.GetType())!)), ReadAsync<T>, ct);

    public Task<Result<string>> GetTextAsync(string address, CancellationToken ct) => SendAsync(HttpMethod.Get, address, null, (content, stop) => content.ReadAsStringAsync(stop), ct);

    /// <summary>Asks again and again until the work is done.</summary>
    public async Task<Result<T>> FollowAsync<T>(string address, Func<T, bool> running, CancellationToken ct)
    {
        var heard = DateTime.UtcNow;
        while (true)
        {
            try
            {
                var answer = await GetAsync<T>(address, ct).ConfigureAwait(false);
                if (answer is not Success<T> { Value: var value }) return answer;
                if (!running(value)) return answer;
                heard = DateTime.UtcNow;
            }
            catch (Exception error) when (!ct.IsCancellationRequested && DateTime.UtcNow - heard < Patience &&
                error is HttpRequestException or TaskCanceledException or PackboatException { Error.Code: Broken }) { }
            await Task.Delay(Pause, ct).ConfigureAwait(false);
        }
    }

    private async Task<Result<T>> SendAsync<T>(HttpMethod method, string address, HttpContent? body, Func<HttpContent, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, "api/v1/" + address) { Content = body };
        using var answer = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (answer.IsSuccessStatusCode) return new Success<T>(answer.StatusCode == HttpStatusCode.NoContent && Nothing.Instance is T nothing ? nothing : await read(answer.Content, ct).ConfigureAwait(false));

        // Something in front of Packboat can answer too, such as a proxy while Packboat restarts.
        if (answer.Content.Headers.ContentType?.MediaType != "application/problem+json")
            throw new HttpRequestException($"{http.BaseAddress} answered {(int)answer.StatusCode}, and that answer isn't from Packboat's API.", null, answer.StatusCode);
        var problem = await ReadAsync<Problem>(answer.Content, ct).ConfigureAwait(false);
        var error = new Error(problem.Code, problem.Detail);
        return answer.StatusCode == HttpStatusCode.Unauthorized || problem.Code is "invalid-request" or "unknown-address" or "wrong-method" or Broken ? throw new PackboatException(error) : new Failure<T>(error);
    }

    private static async Task<T> ReadAsync<T>(HttpContent content, CancellationToken ct) =>
        await content.ReadFromJsonAsync((JsonTypeInfo<T>)JsonTypes.Default.GetTypeInfo(typeof(T))!, ct).ConfigureAwait(false) ?? throw new JsonException("Packboat gave an empty answer.");

    /// <summary>A name as a part of an address.</summary>
    public static string Part(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        // These would lead to another address.
        if (name is "." or "..") throw new ArgumentException($"“{name}” isn't a name.", nameof(name));
        return Uri.EscapeDataString(name);
    }
}

/// <summary>What Packboat gives when there is nothing to tell.</summary>
public sealed record Nothing
{
    internal static readonly Nothing Instance = new();
    private Nothing() { }
}
