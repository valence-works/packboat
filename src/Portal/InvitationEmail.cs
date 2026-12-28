using System.Net;
using System.Net.Mail;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Identity;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal sealed class InvitationEmail(IConfiguration configuration, TimeProvider clock, ILogger<InvitationEmail> logger)
{
    internal const string ReturnPath = "/invite/return";
    private readonly IConfiguration settings = configuration.GetSection("InvitationEmail");

    internal bool Enabled => !string.IsNullOrWhiteSpace(settings["PortalOrigin"]);

    /// <summary>The link for an invitation, for a Packboat that doesn't send mail or when that failed.</summary>
    internal string Link(HttpRequest request, string token) => $"{(Enabled ? settings["PortalOrigin"]!.TrimEnd('/') : $"{request.Scheme}://{request.Host}")}/#invite={token}";

    /// <summary>Sends an invitation when Packboat can do that. Save it first, because nobody can take a mail back.</summary>
    /// <param name="accounts">Null when Packboat can't make accounts at the provider.</param>
    /// <returns>Whether it was sent.</returns>
    internal async Task<bool> SendAsync(PortalDb db, OrganizationInvitation invitation, string organization, string token, IInvitationAccounts? accounts, CancellationToken ct)
    {
        if (!Enabled || !await SendAsync(invitation, organization, token, accounts, ct)) return false;
        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            await db.Invitations.Where(row => row.Id == invitation.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(row => row.EmailSentUtc, now), CancellationToken.None);
        }
        catch (Exception error) when (error is System.Data.Common.DbException or TimeoutException)
        {
            logger.LogWarning("Could not save the send time for invitation {InvitationId} ({ErrorType}).", invitation.Id, error.GetType().Name);
        }
        invitation.EmailSentUtc = now;
        return true;
    }

    private async Task<bool> SendAsync(OrganizationInvitation invitation, string organization, string token, IInvitationAccounts? accounts, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(18));
            var portal = new Uri(Required("PortalOrigin"));
            if ((portal.Scheme != Uri.UriSchemeHttps && !(portal.Scheme == Uri.UriSchemeHttp && portal.IsLoopback)) ||
                !string.IsNullOrEmpty(portal.UserInfo) || portal.PathAndQuery != "/" || !string.IsNullOrEmpty(portal.Fragment))
                throw new InvalidOperationException("Set InvitationEmail:PortalOrigin to a trusted origin.");

            if (accounts is not null && await accounts.InviteAsync(invitation.Email, new Uri(portal, ReturnPath + "/#invite=" + token), invitation.ExpiresUtc, timeout.Token)) return true;

            var link = new Uri(portal, "/#invite=" + token);
            using var message = new MailMessage(new MailAddress(Required("Sender"), "Packboat"), new MailAddress(invitation.Email))
            {
                Subject = "Your invitation to Packboat",
                Body = $"You were invited to join {organization} in Packboat as {OrganizationAccess.Describe(invitation.Roles)}.\n\n"
                    + $"Sign in with the email address that received this invitation.\n\n{link}\n\n"
                    + $"This invitation expires on {invitation.ExpiresUtc:yyyy-MM-dd} (UTC)."
            };
            using var smtp = new SmtpClient(Required("SmtpHost"), settings.GetValue("SmtpPort", 587))
            {
                EnableSsl = true,
                Credentials = new NetworkCredential(Required("SmtpUsername"), Required("SmtpPassword"))
            };
            await smtp.SendMailAsync(message, timeout.Token);
            return true;
        }
        catch (Exception error) when (error is HttpRequestException or SmtpException or IOException or
            InvalidOperationException or OperationCanceledException or FormatException or JsonException)
        {
            // Invitation URLs, recipient addresses and provider credentials must not enter application logs.
            logger.LogWarning("Invitation email {InvitationId} was not confirmed ({ErrorType}, {ProviderStatus}).", invitation.Id,
                error.GetType().Name, (error as HttpRequestException)?.StatusCode);
            return false;
        }
    }

    private string Required(string key) => settings[key] is { Length: > 0 } value ? value
        : throw new InvalidOperationException($"Set InvitationEmail:{key}.");
}
