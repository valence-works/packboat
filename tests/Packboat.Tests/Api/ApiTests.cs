using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal.Api;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.Tests.Support;
using Organization = Nuplane.Portal.Persistence.Organization;

namespace Packboat.Tests.Api;

/// <summary>Programs use the real API in this process with a key.</summary>
public abstract class ApiTests(PortalHost portal) : IClassFixture<PortalHost>, IAsyncLifetime
{
    protected PortalHost Portal { get; } = portal;
    // The tests of a class share one portal, because starting it takes seconds. Each has its own organizations.
    protected Organization Acme { get; } = new() { Id = Guid.NewGuid(), Name = "Acme Ltd", Slug = $"acme-{Guid.NewGuid():N}" };
    protected Organization Contoso { get; } = new() { Id = Guid.NewGuid(), Name = "Contoso", Slug = $"contoso-{Guid.NewGuid():N}" };
    protected static CancellationToken Stop => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await Portal.SaveAsync(Acme, Contoso);

    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    protected async Task<HttpClient> KeyAsync(string name, string[] permissions, DateTime? now = null, Organization? organization = null,
        string[]? projects = null, string[]? environments = null)
    {
        var (created, refusal) = await InDatabaseAsync(db => Keys.CreateAsync(db, (organization ?? Acme).Id, new(name, permissions, null, projects, environments), Permission.All, "the server", now ?? DateTime.UtcNow, Stop));
        Assert.Null(refusal);
        return Client(created!.Secret);
    }

    protected HttpClient Client(string secret)
    {
        var http = Portal.CreateClient(new() { AllowAutoRedirect = false });
        http.DefaultRequestHeaders.Authorization = new("Bearer", secret);
        return http;
    }

    protected async Task<T> InDatabaseAsync<T>(Func<PortalDb, Task<T>> work)
    {
        await using var scope = Portal.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<PortalDb>());
    }

    protected static Task<HttpResponseMessage> SendAsync(HttpClient http, string method, string address) =>
        http.SendAsync(new(new(method), address) { Content = method is "GET" or "DELETE" ? null : JsonContent.Create(new { }) }, Stop);

    protected static async Task RefusedAsync(HttpResponseMessage answer, HttpStatusCode status, string code)
    {
        Assert.Equal(status, answer.StatusCode);
        Assert.Equal("application/problem+json", answer.Content.Headers.ContentType?.MediaType);
        Assert.True(answer.Headers.CacheControl?.NoStore);
        var problem = (await answer.Content.ReadFromJsonAsync<Problem>(Stop))!;
        Assert.Equal((code, (int)status), (problem.Code, problem.Status));
        Assert.False(string.IsNullOrWhiteSpace(problem.Detail) || string.IsNullOrWhiteSpace(problem.Title));
    }
}
