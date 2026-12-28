using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal;

/// <param name="Title">The name as people read it.</param>
internal sealed record ResourceInput(string? Title, string? Address, string? Username, string? Password);

/// <summary>Saves the package feeds, registries and base images that already exist somewhere, for the portal and for programs.</summary>
internal sealed class ResourceRegistration(PortalDb db, WorkspaceCredentials credentials, ConfiguredFeed feed, IConfiguration config, IHostEnvironment environment, IHttpClientFactory clients)
{
    /// <param name="name">The short name. Without it, it gets one from its title when a program first asks.</param>
    public async Task<(WorkspaceResource? Resource, Refusal? Refusal)> AddAsync(Guid org, ResourceKind kind, ResourceInput input, string? name, CancellationToken ct)
    {
        var (title, address) = (input.Title?.Trim(), input.Address?.Trim());
        if (title is not { Length: > 0 and <= 100 } || address is not { Length: > 0 and <= 512 }) return (null, Refusal.Invalid("invalid-address", "Enter a resource name and address."));
        var (id, key) = (Guid.NewGuid(), title.ToUpperInvariant());
        Task<bool> IsTakenAsync() => db.Resources.AnyAsync(row => row.OrganizationId == org && row.Kind == kind && row.NameKey == key, ct);
        var kindOfName = kind == ResourceKind.Feed ? NamedKind.Feed : NamedKind.Registry;
        // A program looks for its short name first. When that exists now, somebody saved the same thing in the meantime.
        async Task<Refusal> TakenAsync() => name is not null && await db.ShortNames.AnyAsync(row => row.OrganizationId == org && row.Kind == kindOfName && row.Name == name, ct)
            ? Refusal.Conflict(AzureDeployments.Busy, "Somebody else saved this at the same moment. Try again.") : Refusal.Conflict("title-taken", "That resource name already exists for this type.");
        if (await IsTakenAsync()) return (null, await TakenAsync());
        var (credential, refusal) = await CheckAsync(kind, address, input, ct);
        if (refusal is not null) return (null, refusal);

        var resource = new WorkspaceResource { Id = id, OrganizationId = org, Kind = kind, Name = title, NameKey = key, Address = address, Credential = Protect(org, id, credential) };
        db.Resources.Add(resource);
        if (name is not null) db.ShortNames.Add(new() { OrganizationId = org, Kind = kindOfName, TargetId = id, Name = name });
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            if (await IsTakenAsync()) return (null, await TakenAsync());
            if (name is null) throw;
            return (null, Refusal.Conflict(AzureDeployments.Busy, "Somebody else saved this at the same moment. Try again."));
        }
        return (resource, null);
    }

    /// <summary>Replaces the username and password, after trying them.</summary>
    public async Task<Refusal?> RenewAsync(WorkspaceResource resource, ResourceInput input, CancellationToken ct)
    {
        var (credential, refusal) = await CheckAsync(resource.Kind, resource.Address, input, ct);
        if (refusal is not null) return refusal;
        var (org, id, secret) = (resource.OrganizationId, resource.Id, Protect(resource.OrganizationId, resource.Id, credential));
        await db.Resources.Where(row => row.OrganizationId == org && row.Id == id).ExecuteUpdateAsync(set => set.SetProperty(row => row.Credential, secret), ct);
        return null;
    }

    private string? Protect(Guid org, Guid id, WorkspaceCredentials.Credential? credential) => credential is null ? null : credentials.Protect(org, id, credential.Username, credential.Password);

    private async Task<(WorkspaceCredentials.Credential? Credential, Refusal? Refusal)> CheckAsync(ResourceKind kind, string address, ResourceInput input, CancellationToken ct)
    {
        var username = input.Username?.Trim();
        if (!string.IsNullOrEmpty(username) != !string.IsNullOrEmpty(input.Password) || username is { Length: > 200 } || input.Password is { Length: > 4096 } ||
            (username?.Any(character => char.IsControl(character) || character == ':') ?? false) || (input.Password?.Any(char.IsControl) ?? false))
            return (null, Refusal.Invalid("invalid-login", "Enter both a username and a valid password or token, or leave both blank."));
        var credential = string.IsNullOrEmpty(username) ? null : new WorkspaceCredentials.Credential(username, input.Password!);

        if (kind == ResourceKind.BaseImage)
            return credential is null && WorkspaceAddresses.IsBaseImage(address) ? (null, null)
                : (null, Refusal.Invalid("invalid-base-image", "Enter a public image from ghcr.io, mcr.microsoft.com, or docker.io with a tag or SHA-256 digest."));
        var localRegistry = kind == ResourceKind.Registry && WorkspaceNetwork.DevelopmentRegistry(address, environment, config);
        if (kind == ResourceKind.Registry && (localRegistry ? credential is not null : !config.GetValue<bool>("Workspace:AzureRegistries") || !WorkspaceAddresses.IsRegistry(address) || credential is null))
            return (null, Refusal.Invalid("invalid-registry", "Enter a public Azure Container Registry hostname and repository-scoped token credentials."));
        if (credential is not null && !credentials.Enabled)
            return (null, Refusal.Conflict("no-encryption-key", "Private connections require a workspace credential encryption key on this portal."));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            if (kind == ResourceKind.Feed) await feed.VerifyAsync(address, credential, timeout.Token);
            else await VerifyRegistryAsync(address, credential, localRegistry, timeout.Token);
            return (credential, null);
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException ||
            error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            // Without a status, there was no answer at all.
            var away = error is OperationCanceledException || error is HttpRequestException { StatusCode: var status } && status is null or HttpStatusCode.TooManyRequests or >= HttpStatusCode.InternalServerError;
            return (null, new(away ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status409Conflict, away ? "unreachable" : "refused", kind == ResourceKind.Feed
                ? "Could not verify the NuGet v3 feed. Check the URL, credentials, and package content endpoint on the same origin."
                : "Could not authenticate to the registry. Check the hostname and credentials."));
        }
    }

    private async Task VerifyRegistryAsync(string host, WorkspaceCredentials.Credential? credential, bool local, CancellationToken ct)
    {
        using var client = clients.CreateClient(WorkspaceNetwork.Client);
        using var request = new HttpRequestMessage(HttpMethod.Get, local ? $"http://{host}/v2/" : $"https://{host}/oauth2/token?service={host}");
        if (credential is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(credential.Username + ":" + credential.Password)));
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
    }
}
