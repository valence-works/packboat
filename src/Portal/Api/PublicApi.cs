using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Api;

/// <summary>The API under /api/v1, for programs and for the pages of the portal. The other addresses of those pages can change with every release.</summary>
internal static class PublicApi
{
    public const string Path = "/api/v1";
    private const string Version = "v1", Policy = "api";

    public static void AddPublicApi(this IServiceCollection services)
    {
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, ApiSignIn>(ApiSignIn.Scheme, null);
        // This runs before the body of a request is read. An address that forgot to ask for a permission stays closed.
        services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy.AddAuthenticationSchemes(ApiSignIn.Scheme).RequireAuthenticatedUser()
            .RequireAssertion(context => context.Resource is HttpContext http && Access.RequiredBy(http.GetEndpoint()!) is not null && Missing(http).Length == 0));
        services.AddOpenApi(Version, options =>
        {
            options.ShouldInclude = address => address.GroupName == Version;
            options.AddDocumentTransformer(DescribeAsync);
            // Packboat also reads a number from a text, but that is no reason to describe it as one.
            options.AddSchemaTransformer((schema, context, _) =>
            {
                // A closed list of words would make a generated client fail on one that is added later.
                if ((Nullable.GetUnderlyingType(context.JsonTypeInfo.Type) ?? context.JsonTypeInfo.Type) is { IsEnum: true } words)
                    (schema.Type, schema.Description) = (JsonSchemaType.String, $"One of {string.Join(", ", Enum.GetNames(words).Select(JsonNamingPolicy.CamelCase.ConvertName))}. A newer version can add words.");
                if (schema.Type is { } type && type.HasFlag(JsonSchemaType.Integer)) (schema.Type, schema.Pattern) = (type & ~JsonSchemaType.String, null);
                return Task.CompletedTask;
            });
        });
    }

    /// <summary>Has to come before routing, so that it also covers addresses that don't exist.</summary>
    public static void UsePublicApi(this IApplicationBuilder app) => app.UseWhen(http => http.Request.Path.StartsWithSegments(Path), api =>
    {
        api.Use((http, next) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return next(http);
        });
        api.UseProblems();
    });

    public static void MapPublicApi(this IEndpointRouteBuilder app)
    {
        app.MapOpenApi(Path + "/openapi.json");
        var api = app.MapGroup(Path).WithGroupName(Version).RequireAuthorization(Policy)
            .Refuses(StatusCodes.Status401Unauthorized, StatusCodes.Status403Forbidden);
        api.AddEndpointFilter(Names.ResolveAsync);
        api.MapKeys();
        api.MapPeople();
        api.MapInstallation();
        api.MapReading();
        api.MapAzureConnecting();
        api.MapCreating();
        api.MapSuppliers();
        api.MapProjectSetup();
        api.MapDefining();
        api.MapTemplates();
        api.MapDeploying();
        api.MapBuilding();
        api.MapReleasing();
    }

    public static Refusal InvalidName => Refusal.Invalid("invalid-name", $"Send a name with lowercase letters, digits and hyphens, at most {ShortName.MaxLength} characters.");

    public static Caller Caller(this HttpContext http) => (Caller)http.Items[typeof(Caller)]!;

    /// <summary>The permissions that this address asks for and the caller doesn't have.</summary>
    public static string[] Missing(HttpContext http) => [.. (Access.RequiredBy(http.GetEndpoint()!) ?? []).Except(http.Items[typeof(Caller)] is Caller caller ? caller.Permissions : [])];

    private static Task DescribeAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken ct)
    {
        document.Info = new() { Title = "Packboat", Version = Version, Description = "Everything that Packboat can do, for programs. Errors are problem details (RFC 9457) with a fixed code." };
        // The address of this server would make the description different everywhere.
        document.Servers = [];
        document.Components ??= new();
        document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
        {
            [ApiSignIn.Scheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", Description = "A key from sudo packboat key create, or from this API." }
        };
        document.Security = [new() { [new OpenApiSecuritySchemeReference(ApiSignIn.Scheme, document)] = [] }];
        return Task.CompletedTask;
    }
}
