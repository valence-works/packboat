using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class CloudEndpoints
{
    private const string RegistrationPurpose = "packboat.hosted-registration.v1";
    private sealed record RegistrationRecord(Guid Id, Guid FromProjectId, string Actor, DateTime ObservedUtc, DateTime RegisteredUtc)
    {
        public static RegistrationRecord From(HostedResourceRegistration row) => new(row.Id, row.FromProjectId, row.Actor,
            DateTime.SpecifyKind(row.ObservedUtc, DateTimeKind.Utc), DateTime.SpecifyKind(row.RegisteredUtc, DateTimeKind.Utc));
    }
    private sealed record RegistrationReview(Guid Id, Guid OrganizationId, string OrganizationName, HostedTarget Target, DateTime ObservedUtc, string? Ticket);
    private sealed record RegistrationApproval(RegistrationReview Review, string ScopeHash, string ResourceVersion);

    private static IQueryable<HostedResourceRegistration> RegistrationQuery(PortalDb db, CloudConnection connection, HostedTarget target) =>
        db.HostedResourceRegistrations.AsNoTracking().Where(row => row.OrganizationId == connection.OrganizationId &&
            row.Provider == connection.Provider && row.ConnectionId == connection.Id && row.ResourceId == target.ResourceId);

    private static async Task<IResult> ReviewRegistrationAsync(HttpContext http, PortalDb db, CloudConnections connections,
        IEnumerable<IHostedBerthObserver> observers, IDataProtectionProvider protector, TimeProvider clock, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        var connection = await DeploymentConnectionAsync(project, connections, db, ct);
        if (connection is null || Describe(connection) is not { } target) return Results.NotFound();
        if (await RegistrationQuery(db, connection, target).AnyAsync(ct))
            return Conflict("This Container App is already registered. Refresh the project.");
        var live = await ObserveAsync(connection, observers, ct);
        if (string.IsNullOrEmpty(live.ResourceVersion)) return CannotVerify();
        var observedUtc = clock.GetUtcNow().UtcDateTime;
        var organization = await db.Organizations.AsNoTracking().Where(row => row.Id == project.OrganizationId).Select(row => row.Name).SingleAsync(ct);
        var review = new RegistrationReview(Guid.NewGuid(), project.OrganizationId, organization, target, observedUtc, null);
        var signed = ProtectedReview(project, http, protector, RegistrationPurpose).Protect(
            PortalJson.Encode(new RegistrationApproval(review, connection.ScopeHash, live.ResourceVersion)), TimeSpan.FromMinutes(15));
        return Results.Ok(review with { Ticket = signed });
    }

    private static async Task<IResult> ConfirmRegistrationAsync(RegistrationReview request, HttpContext http, PortalDb db, CloudConnections connections,
        IEnumerable<IHostedBerthObserver> observers, IDataProtectionProvider protector, TimeProvider clock, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        if (request.Ticket is not { Length: > 0 and <= 20000 } ticket) return Conflict("Review the existing Container App before registering it.");
        RegistrationApproval approval;
        try { approval = PortalJson.Decode<RegistrationApproval>(ProtectedReview(project, http, protector, RegistrationPurpose).Unprotect(ticket)); }
        catch (CryptographicException) { return Conflict("The registration review expired or belongs to a different project or user."); }
        if (approval.Review != request with { Ticket = null }) return Conflict("The reviewed registration changed.");

        var connection = await DeploymentConnectionAsync(project, connections, db, ct);
        if (connection is null || connection.ScopeHash != approval.ScopeHash || Describe(connection) != request.Target)
            return Conflict("The authorized target changed. Review the current Container App.");
        var matching = RegistrationQuery(db, connection, request.Target);
        // A lost acknowledgement can be recovered without contacting Azure or modifying the first receipt.
        var existing = await matching.SingleOrDefaultAsync(ct);
        if (existing?.Id == request.Id)
            return Results.Ok(RegistrationRecord.From(existing));
        var live = await ObserveAsync(connection, observers, ct);
        if (string.IsNullOrEmpty(live.ResourceVersion)) return CannotVerify();
        if (live.ResourceVersion != approval.ResourceVersion)
            return Conflict("The provider resource changed after review. Review it again.");
        var observedUtc = clock.GetUtcNow().UtcDateTime;
        // Hold the checked membership and project/registry binding through the local insert.
        // Provider I/O is complete before opening the transaction.
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        var member = await OnboardingEndpoints.MembershipsFor(db, http.User).AsNoTracking()
            .SingleOrDefaultAsync(row => row.OrganizationId == project.OrganizationId, ct);
        if (member is null) return Results.NotFound();
        if (!Rights.Of(member).Contains(Permission.InfrastructureManage)) return Access.Forbidden();
        var currentProject = await db.Projects.AsNoTracking().SingleOrDefaultAsync(row =>
            row.OrganizationId == project.OrganizationId && row.Id == project.Id, ct);
        if (currentProject is null || await DeploymentConnectionAsync(currentProject, connections, db, ct) is not { } current ||
            current.ScopeHash != approval.ScopeHash || Describe(current) != request.Target)
            return Conflict("The project no longer selects this reviewed resource.");
        if (existing is not null) return Results.Ok(RegistrationRecord.From(existing));
        var now = clock.GetUtcNow().UtcDateTime;
        var row = new HostedResourceRegistration { OrganizationId = project.OrganizationId, Id = request.Id, FromProjectId = project.Id,
            ConnectionId = connection.Id, Provider = connection.Provider, ResourceId = request.Target.ResourceId, ScopeHash = approval.ScopeHash,
            ActorId = member.Id, Actor = OrganizationAccess.DisplayName(http.User) ?? "Organization owner", ObservedVersion = live.ResourceVersion,
            ObservedUtc = observedUtc, RegisteredUtc = now };
        db.Add(row);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 2601 or 2627 } or
            SqliteException { SqliteExtendedErrorCode: 1555 or 2067 })
        {
            if (await matching.SingleOrDefaultAsync(ct) is { } winner) return Results.Ok(RegistrationRecord.From(winner));
            throw;
        }
        await tx.CommitAsync(ct);
        return Results.Json(RegistrationRecord.From(row), statusCode: 201);
    }

    private static IResult CannotVerify() => Conflict("The configured provider could not verify a settled Container App resource. Refresh its observation and review again.");
}
