using Microsoft.AspNetCore.Diagnostics;
using Packboat.Client;

namespace Nuplane.Portal.Api;

internal static class Problems
{
    public const string ContentType = "application/problem+json";

    /// <summary>Tells the description of the API how an address can refuse.</summary>
    public static T Refuses<T>(this T addresses, params int[] statuses) where T : IEndpointConventionBuilder => addresses.WithMetadata(
        [.. statuses.Select(status => new ProducesResponseTypeMetadata(status, typeof(Problem), [ContentType]))]);

    /// <summary>For addresses that ask a registry or Azure something.</summary>
    public static T ExplainsTrouble<T>(this T addresses) where T : IEndpointConventionBuilder =>
        addresses.AddEndpointFilter((context, next) => OciRuntimeEndpoints.ExplainTroubleAsync(context, next, refusal => refusal.AsResult(), onlyOutside: true))
            .Refuses(StatusCodes.Status429TooManyRequests, StatusCodes.Status503ServiceUnavailable);

    /// <summary>Gives every answer without content the form of the others, such as for an address that doesn't exist or a body that can't be read.</summary>
    public static void UseProblems(this IApplicationBuilder api)
    {
        api.UseExceptionHandler(broken => broken.Run(http => Describe(
            http.Features.Get<IExceptionHandlerFeature>()?.Error is BadHttpRequestException error ? error.StatusCode : 500).AsResult().ExecuteAsync(http)));
        api.UseStatusCodePages(context => Describe(context.HttpContext.Response.StatusCode).AsResult().ExecuteAsync(context.HttpContext));
    }

    private static Refusal Describe(int status) => status switch
    {
        StatusCodes.Status400BadRequest => new(status, "invalid-request", "The request isn't valid. Check that the body is JSON, that no required field is missing, and that every field name is spelled right."),
        StatusCodes.Status404NotFound => new(status, "unknown-address", "The API has no such address."),
        StatusCodes.Status405MethodNotAllowed => new(status, "wrong-method", "This address doesn't support that HTTP method."),
        StatusCodes.Status413PayloadTooLarge => new(status, "too-large", "The request is too large."),
        StatusCodes.Status415UnsupportedMediaType => new(status, "invalid-request", "Send the body as application/json, or a package as application/octet-stream."),
        >= 500 => new(status, "internal-error", "Something went wrong inside Packboat. Its log says what."),
        _ => new(status, "refused", "Packboat refused this request.")
    };
}
