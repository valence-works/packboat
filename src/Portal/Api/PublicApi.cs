using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.OpenApi;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Api;

/// <summary>The API for programs, under /api/v1. The addresses that the portal's pages use are separate, and can change with every release.</summary>
internal static class PublicApi
{
    public const string Path = "/api/v1";
    private const string Version = "v1", Policy = "api";

    public static void AddPublicApi(this IServiceCollection services)
    {
        services.AddAuthentication().AddScheme<AuthenticationSchemeOptions, KeySignIn>(KeySignIn.Scheme, null);
        // This runs before the body of a request is read. An address that forgot to ask for a permission stays closed.
        services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy.AddAuthenticationSchemes(KeySignIn.Scheme).RequireAuthenticatedUser()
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
        api.MapDeploying();
        api.MapBuilding();
    }

    public static Refusal InvalidName => Refusal.Invalid("invalid-name", $"Send a name with lowercase letters, digits and hyphens, at most {ShortName.MaxLength} characters.");

    /// <summary>The key that sent this request.</summary>
    public static ApiKey Key(this HttpContext http) => (ApiKey)http.Items[typeof(ApiKey)]!;

    /// <summary>What the history writes after the name of a key. No person gets a name that ends like this.</summary>
    public const string KeyMark = " (key)";

    /// <summary>How the history shows this key. People and keys choose their own names, and it must not mix them up.</summary>
    public static string Actor(this HttpContext http) => http.Key().Name + KeyMark;

    /// <summary>The permissions that this address asks for and the key doesn't have.</summary>
    public static string[] Missing(HttpContext http) => [.. (Access.RequiredBy(http.GetEndpoint()!) ?? []).Except(http.Items[typeof(ApiKey)] is ApiKey key ? key.Permissions : [])];

    private static Task DescribeAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken ct)
    {
        document.Info = new() { Title = "Packboat", Version = Version, Description = "Everything that Packboat can do, for programs. Errors are problem details (RFC 9457) with a fixed code." };
        // The address of this server would make the description different everywhere.
        document.Servers = [];
        document.Components ??= new();
        document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
        {
            [KeySignIn.Scheme] = new OpenApiSecurityScheme { Type = SecuritySchemeType.Http, Scheme = "bearer", Description = "A key from sudo packboat key create, or from this API." }
        };
        document.Security = [new() { [new OpenApiSecuritySchemeReference(KeySignIn.Scheme, document)] = [] }];
        return Task.CompletedTask;
    }
}
