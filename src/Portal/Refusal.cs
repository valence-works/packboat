using Microsoft.AspNetCore.WebUtilities;
using Nuplane.Portal.Api;
using Packboat.Client;

namespace Nuplane.Portal;

/// <summary>Why something wasn't done. Programs look at the code, people read the message.</summary>
internal sealed record Refusal(int Status, string Code, string Message)
{
    /// <summary>The answer of the API for programs.</summary>
    public IResult AsResult() => Results.Json(new Problem(ReasonPhrases.GetReasonPhrase(Status), Status, Message, Code), contentType: Problems.ContentType, statusCode: Status);

    /// <summary>The answer to the portal's own pages.</summary>
    public IResult AsError() => Results.Json(new { error = Message }, statusCode: Status);

    public static Refusal Invalid(string code, string message) => new(StatusCodes.Status400BadRequest, code, message);
    public static Refusal Conflict(string code, string message) => new(StatusCodes.Status409Conflict, code, message);
}
