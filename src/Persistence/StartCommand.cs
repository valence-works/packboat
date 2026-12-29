using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace Nuplane.Portal.Persistence;

/// <summary>
/// What a container starts with instead of what its image says, as "command" in Docker Compose. The entrypoint of the image stays,
/// so in Azure these are the arguments. Everybody who may see the application can read it, so a secret is only named here.
/// </summary>
public static class StartCommand
{
    private const int MaxParts = 32, MaxLength = 2048, MaxTotal = 4096;

    public const string Off = "A service can’t have its own start command on this server. The operator can allow it with Oci:Commands.";

    /// <summary>
    /// A command can run anything that an image holds. That adds nothing for an organization that may run every image of a registry where everybody can publish,
    /// but it does where an operator chose the images. There it is off until the operator allows it.
    /// </summary>
    public static bool Allowed(Guid organization, string? localRegistry, IConfiguration config) =>
        config.GetValue<bool?>("Oci:Commands") ?? OciSources.RunsAnything(organization, localRegistry, config);

    public static string? Problem(string[]? command) => command switch
    {
        null => null,
        [null or "", ..] => "Start with the name of a program or its first option.",
        { Length: 0 or > MaxParts } => $"Use 1 to {MaxParts} parts.",
        _ when command.Any(part => part is null || part.Length > MaxLength || part.Any(char.IsControl)) || command.Sum(part => part.Length) > MaxTotal =>
            $"Write each part on one line, with up to {MaxLength} characters and {MaxTotal} in total.",
        _ => null
    };

    public static string? Encode(string[]? command) => command is null ? null : PortalJson.Encode(command);
    public static string[] Decode(string? command) => command is null ? [] : PortalJson.Decode<string[]>(command);

    /// <summary>Whether a text is what <see cref="Encode"/> makes of a good command.</summary>
    public static bool IsValid(string command)
    {
        try { return Problem(Decode(command)) is null; }
        catch (Exception error) when (error is JsonException or InvalidDataException) { return false; }
    }
}
