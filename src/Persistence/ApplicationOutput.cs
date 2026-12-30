namespace Nuplane.Portal.Persistence;

/// <summary>
/// The last lines about one service during one deployment. A program can print secrets, so only somebody who may deploy sees them,
/// and the next deployment to the same place removes them.
/// </summary>
public sealed class ApplicationOutput
{
    public Guid OperationId { get; init; }
    public required string Service { get; init; }
    /// <summary>A list of <see cref="OutputLine"/>.</summary>
    public required string Lines { get; set; }
}

public enum OutputSource { Packboat, Azure, Program }
/// <param name="Copy">Which copy of the program wrote it. Null for the first, because most services have only one.</param>
public sealed record OutputLine(DateTime AtUtc, OutputSource Source, string Text, bool Problem = false, int? Copy = null);
