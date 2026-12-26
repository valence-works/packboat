using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

internal static partial class CloudEndpoints
{
    private sealed record HostedTarget(Guid Id, string Name, string App, string Container, string Group, string Account, string Provider, string ResourceId);
    private sealed record DeploymentReview(Guid Id, Guid ConnectionId, Guid PublicationId, string Image, string Digest, HostedTarget? Target,
        string? PreviousRevision, string? Ticket);
    private sealed record Approval(DeploymentReview Review, Guid RegistryId, string ScopeHash, string Version);

    private static HostedTarget? Describe(CloudConnection? connection) => connection?.Scope.DeploymentTarget is { } target
        ? new(connection.Id, connection.Name, target.Name, target.Container, target.Group, connection.Scope.Account, connection.Provider, target.Id) : null;

    // Project identity was always stored inside the serialized deployment input. Filter and page inside
    // either supported database, including records that predate reviewed deployment and hosted observation.
    private static IQueryable<CloudOperation> ProjectDeployments(PortalDb db, ImageProject project)
    {
        var id = project.Id.ToString("D");
        var query = db is SqlitePortalDb
            ? db.CloudOperations.FromSqlInterpolated($"SELECT * FROM [CloudOperations] WHERE json_extract([Input], '$.projectId') = {id}")
            : db.CloudOperations.FromSqlInterpolated($"SELECT * FROM [CloudOperations] WHERE JSON_VALUE([Input], '$.projectId') = {id}");
        return query.AsNoTracking().Where(row => row.OrganizationId == project.OrganizationId && row.Kind == CloudOperationKind.Deployment);
    }

    private static async Task<IResult> ReadDeploymentsAsync(Guid? operation, HttpContext http, PortalDb db, CloudConnections connections,
        IEnumerable<IHostedBerthObserver> observers, TimeProvider clock, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        var connection = await DeploymentConnectionAsync(project, connections, db, ct);
        var target = Describe(connection);
        var query = ProjectDeployments(db, project).OrderByDescending(row => row.RequestedUtc).ThenByDescending(row => row.Id);
        var history = await query.Take(25).ToListAsync(ct);
        if (operation.HasValue && history.All(row => row.Id != operation) &&
            await query.FirstOrDefaultAsync(row => row.Id == operation, ct) is { } selected) history.Add(selected);
        object? observation = null;
        RegistrationRecord? registration = null;
        object? registryProvenance = null;
        if (connection is not null && target is not null)
        {
            var registered = await RegistrationQuery(db, connection, target).SingleOrDefaultAsync(ct);
            if (registered is not null) registration = RegistrationRecord.From(registered);
            registryProvenance = await db.Resources.AsNoTracking().Where(row => row.OrganizationId == project.OrganizationId &&
                row.Id == project.RegistryId && row.Kind == ResourceKind.Registry).Select(row => new { row.Id, row.Name,
                    ProvisioningOperationId = db.CloudOperations.Where(op => op.Id == row.Id && op.OrganizationId == row.OrganizationId &&
                        op.ConnectionId == connection.Id && op.Kind == CloudOperationKind.Registry && op.Status == CloudOperationStatus.Succeeded)
                        .Select(op => (Guid?)op.Id).SingleOrDefault() }).SingleOrDefaultAsync(ct);
            var successful = query.Where(row => row.ConnectionId == connection.Id && row.ScopeHash == connection.ScopeHash &&
                row.Target == target.ResourceId && row.Status == CloudOperationStatus.Succeeded).Select(row => new { row.Id, row.Result });
            var before = await successful.FirstOrDefaultAsync(ct);
            var live = await ObserveAsync(connection, observers, ct);
            var observedUtc = clock.GetUtcNow();
            var identified = live.State is "Serving" or "NotReady" && live.Revision is not null && live.Image is not null;
            // A worker can record a new success while ARM is answering. Only compare against a
            // successful deployment that stayed current throughout the provider observation.
            var after = before?.Result is not null && identified ? await successful.FirstOrDefaultAsync(ct) : null;
            var expected = before?.Result is { } result && before.Equals(after) ? PortalJson.Decode<DeploymentResult>(result) : null;
            observation = new { live.State, live.Revision, live.Image, live.Health,
                Endpoint = live.State == "Serving" && Uri.TryCreate(live.Endpoint, UriKind.Absolute, out var url) &&
                    url.Scheme == "https" && url.UserInfo.Length == 0 ? live.Endpoint : null,
                live.Detail, ObservedUtc = observedUtc,
                CanReview = CanReview(live), CanRegister = !string.IsNullOrEmpty(live.ResourceVersion),
                Drift = expected is null ? (bool?)null : live.Revision != expected.Revision || live.Image != expected.Image };
        }
        return Results.Ok(new { Target = target, Observation = observation, Registration = registration, Registry = registryProvenance, Operations = history.Select(row =>
        {
            var input = PortalJson.Decode<DeploymentInput>(row.Input);
            return new { row.Id, row.Target, row.Actor, row.Error, Status = row.Status.ToString(), input.PublicationId, input.Digest, input.Image,
                RequestedUtc = DateTime.SpecifyKind(row.RequestedUtc, DateTimeKind.Utc),
                CompletedUtc = row.CompletedUtc is { } time ? DateTime.SpecifyKind(time, DateTimeKind.Utc) : (DateTime?)null,
                Revision = row.Result is null ? null : PortalJson.Decode<DeploymentResult>(row.Result).Revision };
        }) });
    }

    private static bool CanReview(HostedObservation live) => live.State is "Serving" or "NotReady" && !string.IsNullOrEmpty(live.Version);

    private static async Task<HostedObservation> ObserveAsync(CloudConnection connection, IEnumerable<IHostedBerthObserver> observers, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            if (observers.SingleOrDefault(x => x.Provider == connection.Provider) is { } observer)
                return await observer.ObserveAsync(connection, timeout.Token);
        }
        catch (HostedTargetException error) { return new("Unavailable", null, null, null, null, null, error.Message); }
        catch (Exception error) when (error is HttpRequestException or Azure.Identity.AuthenticationFailedException or IOException or
            InvalidOperationException or JsonException or FormatException || error is OperationCanceledException && !ct.IsCancellationRequested)
        { /* Preserve durable history when the cloud provider cannot be observed. */ }
        return new("Unavailable", null, null, null, null, null, "The configured cloud target could not be observed.");
    }

    private static async Task<IResult> ReviewDeploymentAsync(DeployRequest request, HttpContext http, PortalDb db, CloudConnections connections,
        ContainerRegistryReleases registries, IEnumerable<IHostedBerthObserver> observers, IDataProtectionProvider protector, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        var connection = await DeploymentConnectionAsync(project, connections, db, ct);
        if (connection is null || Describe(connection) is not { } target || target.Id != request.ConnectionId ||
            await registries.ResolveAsync(project, ct) is not { RegistryId: { } registryId } destination)
            return Conflict("Select a registry with an authorized Container App connection.");
        var image = await DeploymentPublication.FindAsync(db, project, destination, request.PublicationId, ct);
        if (image is null || image != request.Image) return Conflict("The selected publication does not match the project registry and image.");
        var live = await ObserveAsync(connection, observers, ct);
        if (!CanReview(live)) return Conflict("The current Container App revision cannot be approved. Refresh its observation.");
        var digest = image[(image.LastIndexOf('@') + 1)..];
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            var access = await registries.ConnectAsync(project.OrganizationId, destination, write: false, timeout.Token);
            if (await access.ReadAsync(digest, timeout.Token) is null) return Conflict("The approved publication digest is missing from its registry.");
        }
        catch (Exception error) when (error is HttpRequestException or InvalidDataException or Azure.Identity.AuthenticationFailedException or
            CryptographicException or JsonException || error is OperationCanceledException && !ct.IsCancellationRequested)
        { return Results.Json(new { error = "The publication could not be verified in the project registry." }, statusCode: 503); }
        var review = new DeploymentReview(Guid.NewGuid(), connection.Id, request.PublicationId, image, digest, target, live.Revision, null);
        var signed = ProtectedReview(project, http, protector).Protect(PortalJson.Encode(new Approval(review, registryId, connection.ScopeHash, live.Version!)),
            TimeSpan.FromMinutes(30));
        return Results.Ok(review with { Ticket = signed });
    }

    private static async Task<IResult> RequestDeploymentAsync(DeploymentReview request, HttpContext http, PortalDb db, CloudConnections connections,
        ContainerRegistryReleases registries, IEnumerable<IHostedBerthObserver> observers, IDataProtectionProvider protector, TimeProvider clock, CancellationToken ct)
    {
        var project = BuildEndpoints.Project(http);
        if (request.Ticket is not { Length: > 0 and <= 20000 } ticket || request.Target is null)
            return Conflict("Review the deployment before confirming.");
        Approval approval;
        try { approval = PortalJson.Decode<Approval>(ProtectedReview(project, http, protector).Unprotect(ticket)); }
        catch (CryptographicException) { return Conflict("The deployment review expired or does not belong to this project and user."); }
        if (approval.Review != request with { Ticket = null }) return Conflict("The reviewed deployment inputs changed.");
        var input = new DeploymentInput(project.Id, request.PublicationId, approval.RegistryId, request.Image, request.Digest, approval.Version, request.PreviousRevision);
        var existing = await db.CloudOperations.AsNoTracking().SingleOrDefaultAsync(row => row.Id == request.Id && row.OrganizationId == project.OrganizationId, ct);
        if (existing is not null)
            return existing.Kind == CloudOperationKind.Deployment && existing.ConnectionId == request.ConnectionId && existing.ScopeHash == approval.ScopeHash &&
                existing.Target == request.Target.ResourceId && existing.Input == PortalJson.Encode(input)
                ? Results.Accepted(value: new { existing.Id }) : Conflict("The deployment operation identity is already in use.");
        var connection = await DeploymentConnectionAsync(project, connections, db, ct);
        if (connection is null || connection.ScopeHash != approval.ScopeHash || Describe(connection) != request.Target ||
            await registries.ResolveAsync(project, ct) is not { } destination || destination.RegistryId != approval.RegistryId ||
            await DeploymentPublication.FindAsync(db, project, destination, request.PublicationId, ct) != request.Image)
            return Conflict("The reviewed target or publication changed. Review the current selection.");
        var live = await ObserveAsync(connection, observers, ct);
        if (!CanReview(live) || live.Version != approval.Version || live.Revision != request.PreviousRevision)
            return Conflict("The serving revision or target configuration changed. Review the current revision again.");
        return await QueueAsync(db, connection, CloudOperationKind.Deployment, CloudOperationStatus.DeployQueued,
            request.Target.ResourceId, input, http, clock, ct, request.Id);
    }

    private static Task<bool> MatchesStoredAsync(PortalDb db, CloudOperation intended, CancellationToken ct) =>
        db.CloudOperations.AsNoTracking().AnyAsync(row => row.Id == intended.Id && row.OrganizationId == intended.OrganizationId &&
            row.ConnectionId == intended.ConnectionId && row.ScopeHash == intended.ScopeHash && row.Kind == intended.Kind &&
            row.Target == intended.Target && row.Input == intended.Input, ct);

    private static ITimeLimitedDataProtector ProtectedReview(ImageProject project, HttpContext http, IDataProtectionProvider provider,
        string purpose = "packboat.hosted-berth.v1") =>
        provider.CreateProtector(purpose, project.OrganizationId.ToString("N"), project.Id.ToString("N"),
            http.User.FindFirstValue(PortalFeature.IssuerClaim)!, http.User.FindFirstValue("sub")!).ToTimeLimitedDataProtector();
}
