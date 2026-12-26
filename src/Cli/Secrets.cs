using System.Security.Cryptography;

namespace Packboat.Cli;

internal static class Secrets
{
    public static string Random() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>The portal and the worker encrypt saved credentials with this key.</summary>
    public static string Key() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    /// <summary>For people to type over once, so without letters that look alike.</summary>
    public static string OneTimePassword() => string.Join('-', Enumerable.Range(0, 4)
        .Select(_ => RandomNumberGenerator.GetString("abcdefghjkmnpqrstuvwxyz23456789", 5)));
}
