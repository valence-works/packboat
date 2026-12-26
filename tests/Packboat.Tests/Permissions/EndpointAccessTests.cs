using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Nuplane.Portal;
using Nuplane.Portal.Persistence;
using Packboat.Tests.Support;

namespace Packboat.Tests.Permissions;

/// <summary>
/// Calls every address of the portal's pages as every kind of member. endpoint-access.txt records the permission it asks for and who isn't refused, so a change in rights always shows up in a review.
/// </summary>
public sealed partial class EndpointAccessTests
{
    private static readonly Guid Org = Guid.NewGuid(), Project = Guid.NewGuid();

    private static readonly Membership[] Members =
    [
        Member("owner", MembershipRole.Owner, false, false),
        Member("developer", MembershipRole.Developer, true, true),
        Member("builder", MembershipRole.Developer, true, false),
        Member("publisher", MembershipRole.Developer, false, true),
        Member("maintainer", MembershipRole.Developer, false, false),
        Member("reader", MembershipRole.Developer, false, false)
    ];

    [Fact]
    public async Task Everyone_can_use_exactly_the_recorded_addresses()
    {
        await using var portal = new PortalHost();
        var project = Seed.CreateSampleProject(Org, Project);
        await portal.SaveAsync([new Organization { Id = Org, Name = "Acme", Slug = "acme" }, project, .. Members,
            new ProjectMaintainer { OrganizationId = Org, ProjectId = Project, MemberId = Members.Single(member => member.Subject == "maintainer").Id }]);
        var people = await Task.WhenAll(Members.Select(async member => (member.Subject, Client: await portal.SignInAsync(member.Subject))));
        using var stranger = await portal.SignInAsync("stranger");
        using var forged = await portal.SignInAsync("owner");
        forged.DefaultRequestHeaders.Remove("X-CSRF");

        var lines = new List<string>();
        foreach (var (method, route, permissions) in Routes(portal))
        {
            var allowed = new List<string>();
            foreach (var (name, client) in people)
                if ((await SendAsync(client, method, route)).Status != HttpStatusCode.Forbidden) allowed.Add(name);
            if (route.Contains("{org"))
            {
                Assert.True(permissions.Length > 0, $"{method} {route} doesn't ask for a permission.");
                var (answer, _) = await SendAsync(stranger, method, route);
                Assert.True(answer == HttpStatusCode.NotFound, $"{method} {route} answers {answer} to someone from outside the organization.");
                if (method != "GET")
                    Assert.True((await SendAsync(forged, method, route)).Error.Contains("Invalid request verification token."), $"{method} {route} accepts a change without a verification token.");
            }
            lines.Add($"{method,-6} {route} [{string.Join(" + ", permissions)}] {(allowed.Count == people.Length ? "every member" : allowed.Count == 0 ? "no member" : string.Join(", ", allowed))}");
        }

        var actual = string.Join('\n', lines) + "\n";
        var recorded = Path.Combine(AppContext.BaseDirectory, "Permissions", "endpoint-access.txt");
        if (await File.ReadAllTextAsync(recorded, TestContext.Current.CancellationToken) == actual) return;
        await File.WriteAllTextAsync(recorded + ".new", actual, TestContext.Current.CancellationToken);
        Assert.Fail($"Who can use which address changed. Compare tests/Packboat.Tests/Permissions/endpoint-access.txt with {recorded}.new, and replace it if the change is meant.");
    }

    private static IEnumerable<(string Method, string Route, string[] Permissions)> Routes(PortalHost portal) =>
        from endpoint in portal.Services.GetServices<EndpointDataSource>().SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
        from method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []
        let route = "/" + endpoint.RoutePattern.RawText!.Trim('/')
        where route.StartsWith("/api/") && !route.StartsWith("/api/v1/")
        orderby route, method
        select (method, route, Access.RequiredBy(endpoint) ?? []);

    private static async Task<(HttpStatusCode Status, string Error)> SendAsync(HttpClient client, string method, string route)
    {
        var address = Parameter().Replace(route, match => match.Groups[1].Value switch
        {
            "org" => Org.ToString(),
            "project" => Project.ToString(),
            "serviceName" => "web",
            _ => match.Value.Contains(":int") ? "1" : Guid.NewGuid().ToString()
        });
        // Without its required input, a request ends before anybody looks at who sent it.
        using var request = new HttpRequestMessage(new(method), address + "?revision=1&expectedRevision=1&application=" + Guid.NewGuid() + "&environment=" + Guid.NewGuid() + "&q=x&prerelease=false&packageId=x");
        if (method is not ("GET" or "DELETE"))
            request.Content = JsonContent.Create<object>(route.EndsWith("/system/placements/{id:guid}") ? new { projectId = (Guid?)null, hostedDeploymentId = (Guid?)null } : new { });
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
        if (route.Contains("{org")) Assert.True(response.Headers.CacheControl?.NoStore, $"{method} {route} may be stored by a cache.");
        return (response.StatusCode, response.StatusCode == HttpStatusCode.BadRequest
            ? await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken) : "");
    }

    private static Membership Member(string name, MembershipRole role, bool build, bool publish) =>
        new() { OrganizationId = Org, Issuer = PortalHost.Issuer, Subject = name, Role = role, CanBuild = build, CanPublish = publish };

    [GeneratedRegex(@"\{\*{0,2}([a-zA-Z]+)[^}]*\}")]
    private static partial Regex Parameter();
}
