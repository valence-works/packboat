using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;
using Packboat.Client;
using Packboat.CloudAccess;

namespace Nuplane.Portal.Api;

/// <summary>Gives Packboat logins for Azure. Each works in one resource group.</summary>
internal static class AzureConnecting
{
    public const string Client = "azure-login";

    public static void MapAzureConnecting(this IEndpointRouteBuilder api)
    {
        var connections = api.MapGroup("/azure-connections").WithTags("Azure connections");
        connections.MapGet("", ListAsync).RequirePermission(Permission.InfrastructureRead).WithSummary("Lists where in Azure this Packboat can work").Produces<AzureConnection[]>();
        connections.MapPost("", SaveAsync).RequirePermission(Permission.InfrastructureManage)
            .WithSummary("Tries a login and connects Packboat to its resource group, or gives an existing connection a new secret")
            .Produces<AzureConnection>().Produces<AzureConnection>(StatusCodes.Status201Created)
            .Refuses(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict, StatusCodes.Status503ServiceUnavailable);
        connections.MapDelete("/{connection}", RemoveAsync).RequirePermission(Permission.InfrastructureManage)
            .WithSummary("Forgets a connection that nothing uses. Azure keeps the login").Produces(StatusCodes.Status204NoContent)
            .Refuses(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> ListAsync(HttpContext http, PortalDb db, CloudConnections connections, CancellationToken ct)
    {
        var names = (await http.NamesAsync(NamedKind.Connection)).ToDictionary(row => row.Id, row => row.Name);
        return Results.Ok((await connections.ForOrganizationAsync(db, http.Caller().OrganizationId, ct)).Where(row => row.Scope is AzureCloudScope && names.ContainsKey(row.Id))
            .Select(row => Describe(row, names[row.Id])).OrderBy(row => row.Name, StringComparer.Ordinal));
    }

    private static async Task<IResult> SaveAsync(SaveAzureConnection input, HttpContext http, PortalDb db, CloudConnections connections, WorkspaceCredentials credentials,
        IHttpClientFactory clients, TimeProvider clock, CancellationToken ct)
    {
        var organization = http.Caller().OrganizationId;
        if (input.Name is not null && !ShortName.IsValid(input.Name))
            return Refusal.Invalid("invalid-name", $"Name the connection with lowercase letters, digits and hyphens, at most {ShortName.MaxLength} characters.").AsResult();
        var title = input.Title?.Trim();
        if (title is { Length: 0 or > 100 } || title?.Any(char.IsControl) is true) return Refusal.Invalid("invalid-title", "Enter a title of at most 100 characters.").AsResult();
        if (input.Tenant == Guid.Empty || input.Subscription == Guid.Empty || input.Client == Guid.Empty || input.ResourceGroup is not { } group || !AzureLogin.IsGroup(group) ||
            input.Secret?.Trim() is not { Length: > 0 and <= 500 } secret || secret.Any(char.IsControl))
            return Refusal.Invalid("invalid-login", "Send the IDs of the tenant, the subscription and the client, the name of a resource group, and the secret of the client.").AsResult();
        if (!credentials.Enabled)
            return Refusal.Conflict("no-encryption-key", "This Packboat has no key to encrypt secrets with. Set Workspace:CredentialKey on the server.").AsResult();

        var names = await http.NamesAsync(NamedKind.Connection);
        // Environments and applications belong to one connection, and Packboat recognizes it by all its values except the secret.
        var existing = (await connections.ForOrganizationAsync(db, organization, ct)).Find(row => row.Scope is AzureCloudScope scope &&
            scope.SubscriptionId == input.Subscription && string.Equals(scope.ResourceGroup, group, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && !names.Exists(row => row.Id == existing.Id)) return Changed(input.Name ?? group);
        var name = names.Find(row => row.Id == existing?.Id)?.Name ?? input.Name ?? ShortName.From(title ?? group, NamedKind.Connection, new HashSet<string>());
        if (existing is { FromServer: true })
            return Refusal.Conflict("from-server", $"The configuration of the server already has a connection to {group}, called {name}. Change it there, such as with sudo packboat azure connect.").AsResult();
        if (existing?.AzureScope() is { } known && (known.TenantId, known.ClientId) != (input.Tenant, input.Client))
            return Refusal.Conflict("other-login", $"The connection {name} already works in {group}, with the client {known.ClientId}. What it made there belongs to that client, so send a new secret for that one.").AsResult();
        if (existing is not null && input.Name is not null && input.Name != name)
            return Refusal.Conflict("already-connected", $"The connection to {group} is called {name}.").AsResult();
        if (existing is null && names.Any(row => row.Name == name)) return Taken(name);

        Guid principal;
        string region;
        try
        {
            var account = new AzureAccount(clients.CreateClient(Client), new(input.Tenant, input.Subscription, input.Client, existing?.Scope.Group ?? group), secret);
            principal = await account.SignInAsync(ct);
            region = await account.CheckAsync(ct);
        }
        catch (AzureException error)
        {
            return (error.Problem switch
            {
                AzureProblem.Early => Refusal.Conflict("azure-not-ready", $"{error.Message} When you made this login just now, try again in a few minutes."),
                AzureProblem.Secret => Refusal.Conflict("azure-not-ready", error.Message),
                AzureProblem.Unavailable => new(StatusCodes.Status503ServiceUnavailable, "azure-unavailable", error.Message),
                _ => Refusal.Conflict("azure-refused", error.Message)
            }).AsResult();
        }

        // Azure gives a login that was made again another identity, while roles and approvals belong to the old one.
        if (existing is not null && existing.AzureScope().PublisherPrincipalId != principal)
            return Refusal.Conflict("other-login", $"The login of {name} was made again in Azure, so it is another one now. What Packboat made in {group} belongs to the old one.").AsResult();

        var id = existing?.Id ?? Guid.NewGuid();
        var credential = credentials.Protect(organization, id, input.Client.ToString(), secret);
        var now = clock.GetUtcNow().UtcDateTime;
        if (existing is not null)
        {
            var row = await db.CloudConnections.SingleOrDefaultAsync(row => row.OrganizationId == organization && row.Id == id, ct);
            if (row is null) return Changed(name);
            (row.Name, row.Credential, row.SavedBy, row.SavedUtc, row.Revision) = (title ?? row.Name, credential, http.Caller().Name, now, row.Revision + 1);
        }
        else
        {
            // The server forgot the connection that had this name. Azure took a while, so somebody can have saved one with it since the first look.
            Guid[] fromServer = [.. connections.FromServer(organization).Select(row => row.Id)];
            db.ShortNames.RemoveRange(await db.ShortNames.Where(row => row.OrganizationId == organization && row.Kind == NamedKind.Connection && row.Name == name && !fromServer.Contains(row.TargetId) &&
                !db.CloudConnections.Any(saved => saved.OrganizationId == organization && saved.Id == row.TargetId)).ToListAsync(ct));
            db.ShortNames.Add(new() { OrganizationId = organization, Kind = NamedKind.Connection, TargetId = id, Name = name });
            db.CloudConnections.Add(new()
            {
                Id = id, OrganizationId = organization, Name = title ?? group, Provider = "azure", Place = $"{input.Subscription}/{group}".ToLowerInvariant(), Credential = credential, SavedBy = http.Caller().Name, SavedUtc = now,
                Settings = PortalJson.Encode(new Dictionary<string, string>
                {
                    ["Azure:TenantId"] = input.Tenant.ToString(), ["Azure:SubscriptionId"] = input.Subscription.ToString(), ["Azure:ClientId"] = input.Client.ToString(),
                    ["Azure:PublisherPrincipalId"] = principal.ToString(), ["Azure:ResourceGroup"] = group, ["Azure:Location"] = region
                })
            });
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return Changed(name); }
        catch (DbUpdateException) when (existing is null)
        {
            // Another request was first, with this resource group or with this name.
            db.ChangeTracker.Clear();
            var saved = await db.CloudConnections.AsNoTracking().Where(row => row.OrganizationId == organization).ToListAsync(ct);
            if (saved.Exists(row => string.Equals(row.Place, $"{input.Subscription}/{group}", StringComparison.OrdinalIgnoreCase))) return Changed(name);
            if (await db.ShortNames.AnyAsync(row => row.OrganizationId == organization && row.Kind == NamedKind.Connection && row.Name == name, ct)) return Taken(name);
            throw;
        }
        return Results.Json(Describe((await connections.FindAsync(db, organization, id, ct))!, name), statusCode: existing is null ? StatusCodes.Status201Created : StatusCodes.Status200OK);
    }

    private static async Task<IResult> RemoveAsync(string connection, HttpContext http, PortalDb db, CloudConnections connections, CancellationToken ct)
    {
        var (organization, id) = (http.Caller().OrganizationId, http.Named(NamedKind.Connection).Id);
        if (await connections.FindAsync(db, organization, id, ct) is { FromServer: true })
            return Refusal.Conflict("from-server", $"The connection {connection} is in the configuration of the server. Remove it there.").AsResult();
        // A registry that failed left nothing that Packboat can go on with, but an environment did.
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // Nobody can ask for something with it in the meantime.
        await Rights.LockAsync(db, organization, ct);
        var removed = await db.CloudConnections.Where(row => row.OrganizationId == organization && row.Id == id &&
            !db.Resources.Any(made => made.OrganizationId == organization && made.CloudConnectionId == id) &&
            !db.CloudOperations.Any(made => made.OrganizationId == organization && made.ConnectionId == id && made.Status != CloudOperationStatus.Discarded &&
                !(made.Kind == CloudOperationKind.Registry && made.Status == CloudOperationStatus.Failed))).ExecuteDeleteAsync(ct);
        if (removed == 0 && await db.CloudConnections.AnyAsync(row => row.OrganizationId == organization && row.Id == id, ct))
            return Refusal.Conflict("in-use", $"Packboat made environments or registries with {connection}, and needs it to change them.").AsResult();
        await db.ShortNames.Where(row => row.OrganizationId == organization && row.Kind == NamedKind.Connection && row.TargetId == id).ExecuteDeleteAsync(ct);
        await transaction.CommitAsync(ct);
        return Results.NoContent();
    }

    private static IResult Taken(string name) => Refusal.Conflict("name-taken", $"There already is a connection {name}, to another resource group. Send another name.").AsResult();
    private static IResult Changed(string name) => Refusal.Conflict(AzureDeployments.Busy, $"Somebody else changed {name} at the same moment. Try again.").AsResult();

    private static AzureConnection Describe(CloudConnection row, string name)
    {
        var scope = row.AzureScope();
        return new(name, row.Name, scope.TenantId, scope.SubscriptionId, scope.ClientId == Guid.Empty ? null : scope.ClientId, scope.ResourceGroup, scope.Location, row.FromServer);
    }
}
