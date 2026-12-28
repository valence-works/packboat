using System.Text.Json.Serialization;

namespace Packboat.Client;

/// <summary>A login for Azure, and the resource group in which Packboat works with it.</summary>
/// <param name="Name">The short name, such as production. It never changes.</param>
/// <param name="Title">The name as people read it.</param>
/// <param name="Tenant">The ID of the tenant that has the login.</param>
/// <param name="Subscription">The ID of the subscription.</param>
/// <param name="Client">The ID of the login. A server that works as itself can leave it out.</param>
/// <param name="ResourceGroup">Everything that Packboat makes goes here.</param>
/// <param name="Region">Where the resource group is, such as westeurope.</param>
/// <param name="FromServer">Whether it is in the configuration of the server. Then it can only change there.</param>
public sealed record AzureConnection(string Name, string Title, Guid Tenant, Guid Subscription, Guid? Client, string ResourceGroup, string Region, bool FromServer);

/// <summary>Connects Packboat to a resource group in Azure, or gives an existing connection a new secret.</summary>
/// <param name="Tenant">The ID of the tenant that has the login.</param>
/// <param name="Subscription">The ID of the subscription.</param>
/// <param name="Client">The ID of the login.</param>
/// <param name="ResourceGroup">An existing resource group. The login needs the roles Contributor and Role Based Access Control Administrator there.</param>
/// <param name="Secret">The secret of the login. Packboat encrypts it, and nobody can read it again.</param>
/// <param name="Name">The short name for a new connection. Without it, Packboat makes one from the title or the resource group.</param>
/// <param name="Title">The name as people read it. Without it, that is the resource group.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SaveAzureConnection(Guid Tenant, Guid Subscription, Guid Client, string ResourceGroup, string Secret, string? Name = null, string? Title = null)
{
    /// <summary>Leaves out the secret, so that it can't end up in a log.</summary>
    public override string ToString() => $"{Tenant}/{Subscription}/{Client}/{ResourceGroup}";
}
