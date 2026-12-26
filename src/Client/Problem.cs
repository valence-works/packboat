namespace Packboat.Client;

/// <summary>Why a request was refused, in the format of RFC 9457.</summary>
/// <param name="Title">The kind of answer, such as Conflict.</param>
/// <param name="Status">The HTTP status code.</param>
/// <param name="Detail">What is wrong, for people. The wording can change.</param>
/// <param name="Code">What is wrong, for programs, such as name-taken. It never changes.</param>
public sealed record Problem(string Title, int Status, string Detail, string Code);
