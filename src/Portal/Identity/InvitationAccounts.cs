namespace Nuplane.Portal.Identity;

/// <summary>Makes accounts for people who are invited. Only the module of a provider that Packboat may manage has this. Elsewhere people already have an account.</summary>
internal interface IInvitationAccounts
{
    /// <summary>Makes sure that this person has an account.</summary>
    /// <param name="email">Where the invitation goes.</param>
    /// <param name="returnTo">Leads back to the invitation.</param>
    /// <param name="expiresUtc">When the invitation ends.</param>
    /// <param name="ct">Stops the work.</param>
    /// <returns>Whether the provider sent them a mail to choose a password, which then leads to the invitation. Otherwise Packboat sends its own.</returns>
    Task<bool> InviteAsync(string email, Uri returnTo, DateTime expiresUtc, CancellationToken ct);
}
