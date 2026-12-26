using System.Net.Mail;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <summary>The e-mail that Azure sends when an application is down. The worker makes the rule in Azure.</summary>
internal static partial class CloudEndpoints
{
    /// <param name="Email">Empty to switch it off.</param>
    /// <param name="Again">Only asks for a new code. It must not bring back an address that somebody else just changed.</param>
    private sealed record MailChoice(string? Email, bool Again = false);

    private static async Task<IResult> ReadMailAsync(Guid org, Guid environment, Guid definition, PortalDb db, HttpContext http, CancellationToken ct)
    {
        // An address is personal, and only somebody who can change it needs to see it.
        if (!BerthEndpoints.CanManage(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
        var target = AzureApplication.Target(org, environment, definition);
        return Results.Ok(DescribeMail(await db.ApplicationMails.AsNoTracking().SingleOrDefaultAsync(row => row.Target == target, ct)));
    }

    private static async Task<IResult> ChangeMailAsync(Guid org, Guid environment, Guid definition, MailChoice choice, PortalDb db, HttpContext http, TimeProvider clock, CancellationToken ct)
    {
        var (email, target) = (choice.Email?.Trim(), AzureApplication.Target(org, environment, definition));
        if (email is not null && (email.Length > 254 || email.Contains('"') || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email ||
            !parsed.Host.Contains('.') || Uri.CheckHostName(parsed.Host) != UriHostNameType.Dns))
            return Results.BadRequest(new { error = "Enter one e-mail address." });
        var row = await db.ApplicationMails.SingleOrDefaultAsync(row => row.Target == target, ct);
        if (choice.Again && (email is null || row?.Email != email)) return Conflict("The e-mail setting changed. Refresh and try again.");
        if (row is null && email is null) return Results.Ok(DescribeMail(null));
        var state = await StateAsync(db, org, environment, definition, ct);
        if (state.Current is null) return Results.NotFound();
        if (email is not null && state.Address is null) return Conflict("This application has no public address, so Azure can't test it.");
        if (row is null) db.Add(row = new()
        {
            OrganizationId = org, Target = target, Name = AzureApplication.AppName(environment, definition, state.Current.Name, "down"), Actor = ""
        });
        (row.Email, row.Error, row.Actor, row.ChangedUtc) = (email, null, OrganizationAccess.DisplayName(http.User) ?? "Organization owner", clock.GetUtcNow().UtcDateTime);
        try { await db.SaveChangesAsync(ct); }
        // Somebody else was first, or the worker just finished switching it off.
        catch (DbUpdateException) { return Conflict("The e-mail setting changed. Refresh and try again."); }
        return Results.Ok(DescribeMail(row));
    }

    private static object DescribeMail(ApplicationMail? row) => new
    {
        row?.Email, row?.Error,
        State = row switch { null => "Off", { Error: not null } => "Failed", { Email: null } => "TurningOff", { Rule: { } rule } when rule.Email == row.Email && rule.AskedUtc == row.ChangedUtc => row.Confirmed switch { true => "On", false => "Unconfirmed", null => "Unsure" }, _ => "TurningOn" }
    };
}
