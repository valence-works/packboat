namespace Packboat.Tests.Support;

/// <summary>Answers HTTP requests in memory, so no test reaches the network.</summary>
internal sealed class RoutingHandler(Func<HttpRequestMessage, HttpResponseMessage> route) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
        Task.FromResult(route(request));
}
