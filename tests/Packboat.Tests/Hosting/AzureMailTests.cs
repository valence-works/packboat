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
    private static readonly MailRule Rule = new("ops@example.com", new(2026, 12, 26), "https://shop.calm-sea.example/", "Shop in Staging", Guid.NewGuid());
    private readonly Dictionary<string, JsonObject> resources = [];
    private readonly List<string> log = [];
    private Func<string, HttpResponseMessage> site = _ => new(HttpStatusCode.OK);
    private string confirmation = "Verified";
    private HttpStatusCode? preview = HttpStatusCode.OK;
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
        Assert.Contains("Shop in Staging does not answer at https://shop.calm-sea.example/", (string?)rule["description"]);
        // The environment shares the first one. It isn't made again.
        await Mail.ApplyAsync("other-down", Rule, Stop);
        Assert.Single(log, line => line.StartsWith("components", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("/", HttpStatusCode.NotFound, 404)]
    [InlineData("/", HttpStatusCode.BadGateway, 200)]
    [InlineData("/", HttpStatusCode.TooManyRequests, 200)]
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
    public async Task Only_a_new_version_visits_again_and_a_visit_that_fails_changes_nothing()
    {
        site = _ => new(HttpStatusCode.NotFound);
        await Mail.ApplyAsync("shop-down", Rule, Stop);
        log.Clear();
        site = _ => new(HttpStatusCode.BadGateway);
        await Mail.ApplyAsync("shop-down", Rule, Stop);
        Assert.Empty(log);
        // The alert stays as it is. It may be active, and Azure must still notice that it ends.
        await Mail.ApplyAsync("shop-down", Rule with { Release = Guid.NewGuid() }, Stop);
        Assert.Equal(["webtests/shop-down"], log);
        Assert.Equal(404, (int)Of("webtests/shop-down")["ValidationRules"]!["ExpectedHttpStatusCode"]!);
    }

    /// <summary>Azure sends a code to an address that is new, or that was taken away.</summary>
    [Fact]
    public async Task Asking_again_sends_a_new_code_unless_the_address_is_confirmed()
    {
        confirmation = "VerificationPending";
        Assert.False(await Mail.ApplyAsync("shop-down", Rule, Stop));
        log.Clear();
        Assert.False(await Mail.ApplyAsync("shop-down", Rule, Stop));
        Assert.Empty(log);
        Assert.False(await Mail.ApplyAsync("shop-down", Rule with { AskedUtc = Rule.AskedUtc.AddHours(1) }, Stop));
        Assert.Equal(["actionGroups/shop-down without receivers", "actionGroups/shop-down"], log);
        log.Clear();
        confirmation = "Verified";
        Assert.True(await Mail.ApplyAsync("shop-down", Rule with { AskedUtc = Rule.AskedUtc.AddHours(2) }, Stop));
        Assert.Equal(["actionGroups/shop-down"], log);
    }

    /// <summary>A preview of Azure's API tells it. The rest must work without that.</summary>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(null)]
    public async Task The_rule_is_made_when_Azure_does_not_say_whether_the_address_is_confirmed(HttpStatusCode? answer)
    {
        preview = answer;
        Assert.Null(await Mail.ApplyAsync("shop-down", Rule, Stop));
        Assert.Equal("metricAlerts/shop-down", log[^1]);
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
            // Application Insights reads a body that comes without a length as empty.
            if (request.Content!.Headers.ContentLength is null)
                return new(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new JsonObject { ["error"] = new JsonObject { ["message"] = "Value cannot be null." } }) };
            resources[name] = request.Content!.ReadFromJsonAsync<JsonObject>(Stop).GetAwaiter().GetResult()!;
            log.Add(name + (Of(name)["emailReceivers"] is JsonArray { Count: 0 } ? " without receivers" : ""));
        }
        if (request.RequestUri.Query.Contains("preview"))
        {
            if (preview is null) throw new TaskCanceledException();
            if (preview != HttpStatusCode.OK) return new(preview.Value);
            Of(name)["emailReceivers"]![0]!["verificationStatus"] = confirmation;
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
