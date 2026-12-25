using Microsoft.Extensions.Configuration;

namespace Nuplane.Portal.Persistence;

/// <summary>
/// The name an installation puts in front of what it stores outside its own database, such as registry repositories and Pulumi projects.
/// Azure grants and saved images refer to it, so it never changes after the installation.
/// </summary>
public static class InstallationNamespace
{
    /// <summary>Installations from before the product was called Packboat set nothing and keep this name.</summary>
    public const string Original = "nuplane";

    public static string Of(IConfiguration configuration) => configuration["Portal:Namespace"] switch
    {
        null or Original => Original,
        "packboat" => "packboat",
        _ => throw new InvalidOperationException("Portal:Namespace must be packboat or nuplane.")
    };
}
