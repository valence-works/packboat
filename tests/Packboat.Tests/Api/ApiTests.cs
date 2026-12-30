using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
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
    protected static readonly DateTime Noon = new(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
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

    protected async Task<Guid> EnvironmentAsync(string name, bool connected = true, Organization? organization = null, AzureDatabaseServer? databases = null, string? storage = null)
    {
        var (id, owner) = (Guid.NewGuid(), (organization ?? Acme).Id);
        await Portal.SaveAsync(new ServiceEnvironment { OrganizationId = owner, Id = id, Name = name, NameKey = name.ToUpperInvariant(), ExecutionTargetId = AzureEnvironment.TargetId(id) });
        if (!connected) return id;
        var configuration = Portal.Services.GetRequiredService<IConfiguration>();
        foreach (var (key, value) in new[]
        {
            ("OrganizationId", owner.ToString()), ("Name", "Test"), ("Provider", "azure"), ("Azure:SubscriptionId", Guid.NewGuid().ToString()), ("Azure:TenantId", Guid.NewGuid().ToString()),
            ("Azure:PublisherPrincipalId", Guid.NewGuid().ToString()), ("Azure:Location", "westeurope"), ("Azure:ResourceGroup", "test")
        }) configuration[$"Cloud:Connections:{id}:{key}"] = value;
        var connection = Portal.Services.GetRequiredService<CloudConnections>().FromServer(owner).Single(row => row.Id == id);
        await Portal.SaveAsync(new CloudOperation
        {
            Id = Guid.NewGuid(), OrganizationId = owner, ConnectionId = id, ScopeHash = connection.ScopeHash, Kind = CloudOperationKind.Environment, Status = CloudOperationStatus.Succeeded,
            Target = $"{owner:N}/{AzureEnvironment.TargetId(id)}", Input = PortalJson.Encode(new EnvironmentProvisionInput(name, id)), Actor = "admin", RequestedUtc = Noon,
            Result = PortalJson.Encode(new AzureEnvironment("/environments/" + name, "calm-sea.example", "/network", "/logs", "https://vault.example", "/identity", Guid.NewGuid(), storage, databases))
        });
        return id;
    }

    protected async Task<Membership> MemberAsync(string name, string role, string? email = null)
    {
        var member = new Membership { OrganizationId = Acme.Id, Issuer = PortalHost.Issuer, Subject = $"{name} {Guid.NewGuid()}", DisplayName = name, Email = email }.Give([role]);
        await Portal.SaveAsync(member);
        return member;
    }

    protected static string Problem<T>(Result<T> result) => result.Match(_ => "it worked", error => error.Code);

    /// <summary>Somebody on a page of the portal, which is about this organization.</summary>
    protected async Task<HttpClient> PersonAsync(string subject, Organization? organization = null)
    {
        var browser = await Portal.SignInAsync(subject);
        browser.DefaultRequestHeaders.Add(Caller.OrganizationHeader, (organization ?? Acme).Slug);
        return browser;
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
        http.SendAsync(new(new(method), address)
        {
            Content = method is "GET" or "DELETE" ? null : address.EndsWith("/packages", StringComparison.Ordinal) ? new ByteArrayContent([0]) { Headers = { ContentType = new("application/octet-stream") } } : JsonContent.Create(new { })
        }, Stop);

    /// <summary>What a registry that doesn't work means for a program: try again later, or change something.</summary>
    protected static readonly (HttpStatusCode Registry, HttpStatusCode Answer, string Code)[] RegistryTrouble =
    [
        (0, HttpStatusCode.ServiceUnavailable, "unreachable"), (HttpStatusCode.BadGateway, HttpStatusCode.ServiceUnavailable, "unreachable"),
        (HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests, "registry-limit"),
        (HttpStatusCode.Forbidden, HttpStatusCode.Conflict, "registry-denied"), (HttpStatusCode.Unauthorized, HttpStatusCode.Conflict, "unexpected-answer"),
        (HttpStatusCode.OK, HttpStatusCode.Conflict, "unexpected-answer")
    ];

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
