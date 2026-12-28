using Packboat.CloudAccess;

namespace Packboat.Cli;

internal sealed record AzureConnection(string Id, AzureLogin Login, string Secret);

/// <summary>The file azure.env, with every Azure login of this installation. Only the portal and the worker get it.</summary>
internal sealed class AzureConnections
{
    public const string FileName = "azure.env";
    private const string Prefix = "Cloud__Connections__";
    private readonly string file;
    private readonly Settings settings;

    public AzureConnections(Installation installation)
    {
        file = Path.Combine(installation.Folder, FileName);
        settings = File.Exists(file) ? Settings.Parse(File.ReadAllText(file)) : new();
    }

    public AzureConnection[] All => [.. settings.Where(setting => setting.Key.StartsWith(Prefix, StringComparison.Ordinal) && setting.Key.EndsWith("__Provider", StringComparison.Ordinal))
        .Select(setting => setting.Key[Prefix.Length..^"__Provider".Length]).Select(id => new AzureConnection(id, new(
            Guid.Parse(Azure(id, "TenantId")), Guid.Parse(Azure(id, "SubscriptionId")), Guid.Parse(Azure(id, "ClientId")), Azure(id, "ResourceGroup")), Azure(id, "ClientSecret")))];

    /// <summary>
    /// Environments and applications belong to one connection, and Packboat recognizes it by all its values. So a renewed login only
    /// gets another secret, and another login for the same resource group is refused.
    /// </summary>
    public AzureConnection? Existing(AzureLogin login)
    {
        if (All.FirstOrDefault(known => known.Login.Subscription == login.Subscription && Same(known.Login.Group, login.Group)) is not { } existing) return null;
        if (existing.Login.Client == login.Client && existing.Login.Tenant == login.Tenant) return existing;
        throw new CommandException($"Packboat already works in the resource group {login.Group}, with the login {existing.Login.Client}. " +
            $"What it made there belongs to that login, so give that one a new secret instead.");
    }

    public void Renew(AzureConnection connection, string secret) => settings[Azure(connection.Id) + "ClientSecret"] = secret;

    public void Add(AzureLogin login, string secret, Guid principal, string region, string organization)
    {
        var id = Guid.NewGuid().ToString();
        settings[$"{Prefix}{id}__OrganizationId"] = organization;
        settings[$"{Prefix}{id}__Name"] = login.Group;
        settings[$"{Prefix}{id}__Provider"] = "azure";
        foreach (var (name, value) in new[]
        {
            ("Authentication", "ClientSecret"), ("TenantId", login.Tenant.ToString()), ("SubscriptionId", login.Subscription.ToString()), ("ClientId", login.Client.ToString()),
            ("ClientSecret", secret), ("PublisherPrincipalId", principal.ToString()), ("ResourceGroup", login.Group), ("Location", region)
        }) settings[Azure(id) + name] = value;
    }

    public void Save() => Installation.WriteSecret(file, settings.ToString());

    private string Azure(string id, string name) => settings[Azure(id) + name];
    private static string Azure(string id) => $"{Prefix}{id}__Azure__";
    private static bool Same(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
