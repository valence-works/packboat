using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace Nuplane.Portal.Persistence;

public static partial class WorkspaceAddresses
{
    public static bool IsBaseImage(string value) => value.Length <= 512 && BaseImagePattern().IsMatch(value);
    public static bool IsRegistry(string value) => RegistryPattern().IsMatch(value);
    public static bool IsRepository(string value) => value.Length <= 200 && RepositoryPattern().IsMatch(value);

    private const string Segment = "[a-z0-9]+(?:(?:[._]|__|-+)[a-z0-9]+)*";
    private const string Repository = Segment + "(?:/" + Segment + ")*";

    [GeneratedRegex(@"\A(?:mcr\.microsoft\.com|ghcr\.io|docker\.io)/" + Repository + @"(?::[A-Za-z0-9_][A-Za-z0-9_.-]{0,127}|@sha256:[a-f0-9]{64})\z")]
    private static partial Regex BaseImagePattern();

    [GeneratedRegex(@"\A[a-z0-9]{5,50}\.azurecr\.io\z")]
    private static partial Regex RegistryPattern();

    [GeneratedRegex(@"\A" + Repository + @"\z")]
    private static partial Regex RepositoryPattern();
}

public sealed class WorkspaceCredentials(IConfiguration configuration)
{
    public bool Enabled
    {
        get
        {
            var key = ReadKey();
            if (key is null) return false;
            CryptographicOperations.ZeroMemory(key);
            return true;
        }
    }

    public string Protect(Guid organization, Guid resource, string username, string password)
    {
        using var cipher = CreateCipher();
        var plaintext = Encoding.UTF8.GetBytes(PortalJson.Encode(new Credential(username, password)));
        var payload = new byte[12 + 16 + plaintext.Length];
        RandomNumberGenerator.Fill(payload.AsSpan(0, 12));
        try
        {
            cipher.Encrypt(payload.AsSpan(0, 12), plaintext, payload.AsSpan(28), payload.AsSpan(12, 16), Binding(organization, resource));
            return Convert.ToBase64String(payload);
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    public Credential Read(WorkspaceResource resource) => Read(resource.OrganizationId, resource.Id, resource.Credential!);

    public Credential Read(Guid organization, Guid resource, string credential)
    {
        using var cipher = CreateCipher();
        var payload = Convert.FromBase64String(credential);
        var plaintext = new byte[payload.Length - 28];
        try
        {
            cipher.Decrypt(payload.AsSpan(0, 12), payload.AsSpan(28), payload.AsSpan(12, 16), plaintext,
                Binding(organization, resource));
            return PortalJson.Decode<Credential>(Encoding.UTF8.GetString(plaintext));
        }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    private AesGcm CreateCipher()
    {
        var key = ReadKey() ?? throw new InvalidOperationException("Workspace credentials require a configured encryption key.");
        try { return new AesGcm(key, 16); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    internal byte[]? ReadKey()
    {
        if (configuration["Workspace:CredentialKey"] is not { Length: 44 } encoded) return null;
        var key = new byte[32];
        if (Convert.TryFromBase64String(encoded, key, out var length) && length == key.Length) return key;
        CryptographicOperations.ZeroMemory(key);
        return null;
    }

    private static byte[] Binding(Guid organization, Guid resource) => Encoding.UTF8.GetBytes($"{organization:N}/{resource:N}");

    public sealed class Credential(string username, string password)
    {
        public string Username { get; } = username;
        public string Password { get; } = password;
    }
}
