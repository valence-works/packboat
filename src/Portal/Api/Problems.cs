using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.WebUtilities;
using Packboat.Client;

namespace Nuplane.Portal.Api;

/// <summary>Why something wasn't done. Programs look at the code, people read the message.</summary>
internal sealed record Refusal(int Status, string Code, string Message)
{
    public IResult AsResult() => Results.Json(new Problem(ReasonPhrases.GetReasonPhrase(Status), Status, Message, Code), contentType: Problems.ContentType, statusCode: Status);
}

internal static class Problems
{
    public const string ContentType = "application/problem+json";

    /// <summary>Tells the description of the API how an address can refuse.</summary>
    public static T Refuses<T>(this T addresses, params int[] statuses) where T : IEndpointConventionBuilder => addresses.WithMetadata(
        [.. statuses.Select(status => new ProducesResponseTypeMetadata(status, typeof(Problem), [ContentType]))]);

    /// <summary>Gives every answer without content the form of the others, such as for an address that doesn't exist or a body that can't be read.</summary>
    public static void UseProblems(this IApplicationBuilder api)
    {
        api.UseExceptionHandler(broken => broken.Run(http => Describe(
            http.Features.Get<IExceptionHandlerFeature>()?.Error is BadHttpRequestException error ? error.StatusCode : 500).AsResult().ExecuteAsync(http)));
        api.UseStatusCodePages(context => Describe(context.HttpContext.Response.StatusCode).AsResult().ExecuteAsync(context.HttpContext));
    }

    private static Refusal Describe(int status) => status switch
    {
        StatusCodes.Status400BadRequest => new(status, "invalid-request", "The request isn't valid. Check that the body is JSON and that no required field is missing."),
        StatusCodes.Status404NotFound => new(status, "unknown-address", "The API has no such address."),
        StatusCodes.Status405MethodNotAllowed => new(status, "wrong-method", "This address doesn't support that HTTP method."),
        StatusCodes.Status413PayloadTooLarge => new(status, "too-large", "The request is too large."),
        StatusCodes.Status415UnsupportedMediaType => new(status, "invalid-request", "Send the body as application/json."),
        >= 500 => new(status, "internal-error", "Something went wrong inside Packboat. Its log says what."),
        _ => new(status, "refused", "Packboat refused this request.")
    };
}
