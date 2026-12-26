namespace Nuplane.Portal.Persistence;

/// <summary>
/// Who gets an e-mail when an application in the cloud is down. The cloud itself tests the address and sends the e-mail, so that also
/// works while Packboat is off. The worker keeps the rule in the cloud the same as this row.
/// </summary>
public sealed class ApplicationMail
{
    public Guid OrganizationId { get; init; }
    /// <summary>The same key as <see cref="CloudOperation.Target"/>.</summary>
    public required string Target { get; init; }
    /// <summary>What the parts of the rule are called in the cloud. The e-mail shows it, and it never changes.</summary>
    public required string Name { get; init; }
    /// <summary>Empty when it must be switched off. The worker deletes the row after the rule.</summary>
    public string? Email { get; set; }
    public required string Actor { get; set; }
    public DateTime ChangedUtc { get; set; }

    /// <summary>The <see cref="MailRule"/> that the cloud has now. Empty when it has none, and while a worker changes it.</summary>
    public string? Applied { get; set; }
    /// <summary>
    /// The cloud sends nothing until somebody enters a code that it sent to the address. False while it waits for that, and empty when it doesn't say.
    /// </summary>
    public bool? Confirmed { get; set; }
    /// <summary>Why the last try failed.</summary>
    public string? Error { get; set; }
    /// <summary>When a worker started to change the rule. Empty when that worked. Until then it keeps other workers away and delays the next try.</summary>
    public DateTime? StartedUtc { get; set; }

    public MailRule? Rule => Applied is null ? null : PortalJson.Decode<MailRule>(Applied);
}

/// <param name="AskedUtc">When somebody chose this address. Choosing the same one again asks for a new code when the last one wasn't used.</param>
/// <param name="Application">The application and its environment, for the text of the e-mail.</param>
/// <param name="Release">Another version can answer differently, so the rule is made again after every deployment.</param>
public sealed record MailRule(string Email, DateTime AskedUtc, string Address, string Application, Guid Release);
