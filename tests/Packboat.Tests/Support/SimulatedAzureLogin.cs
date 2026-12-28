using System.Buffers.Text;
using System.Net;
using System.Text;

namespace Packboat.Tests.Support;

/// <summary>The part of Azure that says whether a login works in a resource group.</summary>
internal sealed class SimulatedAzureLogin : HttpMessageHandler
{
    public static readonly Guid Principal = Guid.NewGuid();
    /// <summary>The secret that works.</summary>
    public string Secret { get; set; } = "secret";
    public string[] Roles { get; set; } = [Contributor, AccessAdministrator];

    public const string Contributor = """{"actions":["*"],"notActions":["Microsoft.Authorization/*/Delete","Microsoft.Authorization/*/Write"]}""";
    public const string AccessAdministrator = """{"actions":["Microsoft.Authorization/roleAssignments/write"],"notActions":[]}""";

    /// <summary>What Azure answers instead, such as 503.</summary>
    public HttpStatusCode? Fails { get; set; }

    /// <summary>What somebody else does while Azure looks at the next login.</summary>
    public Func<Task>? Meanwhile { get; set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Meanwhile is { } other) { Meanwhile = null; await other(); }
        return await AnswerAsync(request, ct);
    }

    private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken ct) => Fails is { } status ? new(status) : request.RequestUri!.AbsolutePath switch
    {
        var path when path.EndsWith("/token", StringComparison.Ordinal) => (await request.Content!.ReadAsStringAsync(ct)).Contains($"client_secret={Secret}&", StringComparison.Ordinal) ? Token()
            : Json(HttpStatusCode.Unauthorized, """{"error_description":"AADSTS7000222: The provided client secret keys are expired. Trace ID: 1"}"""),
        var path when path.EndsWith("/permissions", StringComparison.Ordinal) => Json(HttpStatusCode.OK, $$"""{"value":[{{string.Join(',', Roles)}}]}"""),
        _ => Json(HttpStatusCode.OK, """{"location":"northeurope"}""")
    };

    private static HttpResponseMessage Token() => Json(HttpStatusCode.OK,
        $$"""{"access_token":"header.{{Base64Url.EncodeToString(Encoding.UTF8.GetBytes($$"""{"oid":"{{Principal}}"}"""))}}.signature"}""");

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
