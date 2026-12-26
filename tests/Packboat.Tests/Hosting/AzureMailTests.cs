using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Nuplane.Portal.Persistence;
using Nuplane.Portal.Worker;
using Packboat.Tests.Support;

namespace Packboat.Tests.Hosting;

/// <summary>What Azure gets when somebody wants an e-mail.</summary>
public sealed class AzureMailTests
{
    private static readonly AzureCloudScope Scope = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.Empty, "packboat-test", "westeurope", null, false, null, null);
    private static readonly AzureEnvironment Place = new("/environments/staging", "calm-sea.example", "/network", "/logs", "https://vault.example", "/identity", Guid.NewGuid());
    private static readonly MailRule Rule = new("ops@example.com", "https://shop.calm-sea.example/", "Shop", Guid.NewGuid());
    private readonly Dictionary<string, JsonObject> resources = [];
    private readonly List<string> log = [];
    private Func<string, HttpResponseMessage> site = _ => new(HttpStatusCode.OK);
    private static CancellationToken Stop => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Two_of_three_places_must_fail_before_an_e_mail_goes_out()
    {
        await Mail.ApplyAsync("shop-down", Rule, Stop);
        Assert.Equal(["components/staging-tests", "actionGroups/shop-down", "webtests/shop-down", "metricAlerts/shop-down"], log);
        Assert.Equal("ops@example.com", (string?)Of("actionGroups/shop-down")["emailReceivers"]![0]!["emailAddress"]);
        var test = Of("webtests/shop-down");
        Assert.Equal((900, 3, Rule.Address, 200), ((int)test["Frequency"]!, test["Locations"]!.AsArray().Count, (string)test["Request"]!["RequestUrl"]!, (int)test["ValidationRules"]!["ExpectedHttpStatusCode"]!));
        var rule = Of("metricAlerts/shop-down");
        Assert.Equal(2, (int)rule["criteria"]!["failedLocationCount"]!);
        Assert.Contains("Shop does not answer at https://shop.calm-sea.example/", (string?)rule["description"]);
        // The environment shares the first one. It isn't made again.
        await Mail.ApplyAsync("other-down", Rule, Stop);
        Assert.Single(log, line => line.StartsWith("components", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/", HttpStatusCode.NotFound, 404)]
    [InlineData("/", HttpStatusCode.BadGateway, 200)]
    [InlineData("/login", HttpStatusCode.Unauthorized, 401)]
    [InlineData("https://elsewhere.example/", HttpStatusCode.Unauthorized, 200)]
    public async Task What_the_application_answers_now_is_what_Azure_expects(string leads, HttpStatusCode answer, int expected)
    {
        List<string> visits = [];
        site = address =>
        {
            visits.Add(address);
            return address == Rule.Address && leads != "/" ? new(HttpStatusCode.Redirect) { Headers = { Location = new(leads, UriKind.RelativeOrAbsolute) } } : new(answer);
        };
        await Mail.ApplyAsync("shop-down", Rule, Stop);
        Assert.Equal(expected, (int)Of("webtests/shop-down")["ValidationRules"]!["ExpectedHttpStatusCode"]!);
        Assert.All(visits, address => Assert.StartsWith(Rule.Address, address));
    }

    [Fact]
    public async Task Switching_off_removes_everything_that_belongs_to_the_application()
    {
        await Mail.ApplyAsync("shop-down", Rule, Stop);
        log.Clear();
        await Mail.RemoveAsync("shop-down", Stop);
        await Mail.RemoveAsync("shop-down", Stop);
        Assert.Equal(["delete metricAlerts/shop-down", "delete webtests/shop-down", "delete actionGroups/shop-down"], log);
        Assert.Equal(["components/staging-tests"], resources.Keys);
    }

    private JsonNode Of(string resource) => resources[resource]["properties"]!;
    private AzureMail Mail => new(new(new(new RoutingHandler(Azure)), new SimulatedCredential(), TimeSpan.Zero), Scope, new(new RoutingHandler(request => site(request.RequestUri!.AbsoluteUri))), Place, Guid.NewGuid());

    private HttpResponseMessage Azure(HttpRequestMessage request)
    {
        var name = request.RequestUri!.AbsolutePath.Split("/Microsoft.Insights/")[1];
        if (request.Method == HttpMethod.Put)
        {
            log.Add(name);
            resources[name] = request.Content!.ReadFromJsonAsync<JsonObject>(Stop).GetAwaiter().GetResult()!;
        }
        if (!resources.ContainsKey(name)) return new(HttpStatusCode.NotFound);
        if (request.Method == HttpMethod.Delete)
        {
            log.Add("delete " + name);
            resources.Remove(name);
            return new(HttpStatusCode.OK);
        }
        return new(HttpStatusCode.OK) { Content = JsonContent.Create(resources[name].DeepClone()) };
    }
}
