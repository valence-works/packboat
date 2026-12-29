using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Nuplane.Portal.Persistence;

namespace Nuplane.Portal.Runner;

internal interface IEnvironmentSecretStore
{
    void Save(Guid org, Guid environment, Guid source, SecretRevision revision, string value);
    string? Resolve(Guid org, Guid environment, Guid source, SecretRevision revision);
}

internal static class EnvironmentSecretServices
{
    // The default name is the content root, which ties stored secrets to one folder. Never change this name.
    internal static IServiceCollection AddEnvironmentSecrets(this IServiceCollection services)
    {
        services.AddDataProtection().SetApplicationName("Packboat.Runner");
        return services.AddSingleton<IEnvironmentSecretStore, LocalEnvironmentSecretStore>();
    }
}

// The operator keeps the local runner's data protection keys outside the application artifact tree.
internal sealed class LocalEnvironmentSecretStore(ArtifactPaths paths, IDataProtectionProvider protection) : IEnvironmentSecretStore
{
    private string Location(Guid org, Guid env, Guid reference) =>
        Path.Combine(paths.Project(org, Guid.Empty), "environments", env.ToString("N"), "protected", reference.ToString("N"));
    private IDataProtector Scope(Guid org, Guid env, Guid id, SecretRevision revision) =>
        protection.CreateProtector($"packboat.secret.v1.{org:N}.{env:N}.{id:N}.{revision.Number}.{revision.Reference:N}");

    public void Save(Guid org, Guid environment, Guid source, SecretRevision revision, string value)
    {
        var file = Location(org, environment, revision.Reference);
        var bytes = Scope(org, environment, source, revision).Protect(System.Text.Encoding.UTF8.GetBytes(value));
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        // A crash halfway must not leave a file that can never be read.
        var unfinished = $"{file}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            try
            {
                using (var stream = new FileStream(unfinished, options)) stream.Write(bytes);
                File.Move(unfinished, file, overwrite: false);
            }
            finally { File.Delete(unfinished); }
        }
        // The operator looks for this file, and the system names another one or none.
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new IOException($"The file '{file}' can't be written.", error); }
    }

    public string? Resolve(Guid org, Guid environment, Guid source, SecretRevision revision)
    {
        if (revision.Revoked) return null;
        try
        {
            var bytes = Scope(org, environment, source, revision).Unprotect(File.ReadAllBytes(Location(org, environment, revision.Reference)));
            try { return System.Text.Encoding.UTF8.GetString(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or UnauthorizedAccessException) { return null; }
    }
}

internal sealed partial class LocalBerths
{
    private async Task<SecretSnapshot> SecretSnapshotAsync(Guid org, CancellationToken ct)
    {
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var store = Store(org);
            return new(store.Sources ?? [], ReadSettings(org, store));
        }
        finally { gate.Release(); }
    }

    private async Task<IResult> ChangeSecretAsync(Guid org, SecretCommand command, CancellationToken ct)
    {
        var gate = admissions.GetOrAdd(org, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var store = Store(org);
            if (environmentId is not { } env ||
                command.Action != "ReportRevocation" && (SettingsPending(org) || applicationJobs.ContainsKey(org)) ||
                command.Revision != store.Catalog.Revision) return Results.Conflict();
            var sources = store.Sources ?? [];
            var source = sources.SingleOrDefault(s => s.Id == command.Source);
            switch (command.Action)
            {
                case "ReportRevocation" when source is not null && command.Version is { } invalid &&
                    source.Versions.SingleOrDefault(v => v.Number == invalid) is { } target && (!target.Revoked || target.RestartPending):
                    return await ReportRevocationAsync(org, store, source, target, ct);
                case "Create" when command.Source is null && ContainerSettings.ValidKey(command.Name) &&
                    !sources.Any(s => s.Name == command.Name) && SettingChanges.Valid(command.Value):
                    var first = new SecretRevision(1, Guid.NewGuid());
                    source = new(Guid.NewGuid(), command.Name!, 1, [first], []);
                    secrets.Save(org, env, source.Id, first, command.Value!);
                    break;
                case "Stage" when source is not null && SettingChanges.Valid(command.Value) &&
                    (source.Current == source.Versions.Length || source.Versions[^1].Revoked):
                    var version = new SecretRevision(source.Versions.Length + 1, Guid.NewGuid());
                    secrets.Save(org, env, source.Id, version, command.Value!);
                    source = source with { Versions = [..source.Versions, version] };
                    break;
                case "Grant" when source is not null && command.Recipient is { } recipient &&
                    !source.Grants.Any(g => !g.Revoked && g.Recipient == recipient):
                    source = source with { Grants = [..source.Grants, new(Guid.NewGuid(), recipient)] };
                    break;
                case "Revoke" when source is not null && source.Grants.Any(g => g.Id == command.Grant && !g.Revoked):
                    source = source with { Grants = source.Grants.Select(g => g.Id == command.Grant ? g with { Revoked = true } : g).ToArray() };
                    break;
                case "Retire" when source is not null && command.Version is { } number && number != source.Current &&
                    source.Active(number) is not null &&
                    !Groups(org).Any(r => r.Application.SecretLinks?.Any(l => l.Source == source.Id && l.Version == number) == true):
                    source = source with { Versions = source.Versions.Select(v => v.Number == number ? v with { Revoked = true } : v).ToArray() };
                    break;
                default: return Results.Conflict();
            }
            SaveSettings(SettingsFile(org), store with { Catalog = store.Catalog with { Revision = store.Catalog.Revision + 1 },
                Sources = [..sources.Where(s => s.Id != source.Id), source] });
            return Results.Ok(source);
        }
        finally { gate.Release(); }
    }

    // One random key for each place, and every password follows from it. So a container that is made again gets the same one,
    // also after its application was removed and its volume stayed.
    private static readonly Guid PasswordSource = new("6f0c5a52-3f5e-4c1b-9a38-0d5a7c1e2b94");
    private static readonly SecretRevision PasswordKey = new(1, new("b1d7c6de-8e0f-4b52-8a57-3c9f64a0e7d1"));

    internal bool MakePasswords(Guid org, ApplicationRequest request)
    {
        var starts = request.Starts.Where(start => start.Variables?.Any(variable => variable.Password is not null) == true).ToArray();
        if (starts.Length == 0) return true;
        if (request.Application.Definition is not { } definition) return false;
        var place = environmentId ?? Guid.Empty;
        var key = secrets.Resolve(org, place, PasswordSource, PasswordKey);
        if (key is null)
        {
            key = RandomNumberGenerator.GetHexString(64);
            // One that is there but can't be read never gets a successor, because programs keep the passwords that it made.
            try { secrets.Save(org, place, PasswordSource, PasswordKey, key); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw new PasswordKeyException(error); }
        }
        foreach (var variables in starts.Select(start => start.Variables!))
            for (var index = 0; index < variables.Length; index++)
                if (variables[index] is { Password: { } password })
                    variables[index] = new(variables[index].Name, Password(key, definition.Id, password), true);
        return true;
    }

    internal static string Password(string key, Guid definition, string name) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Convert.FromHexString(key), System.Text.Encoding.UTF8.GetBytes($"{definition:N}/{name}")))[..48];

    private bool ResolveProtectedInputs(Guid org, ApplicationRequest request)
    {
        var app = request.Application;
        if (!MakePasswords(org, request)) return false;
        if (app.SecretLinks is null) return true;
        if (environmentId is not { } env || app.Definition is null || app.SecretLinks.Length == 0) return false;
        var sources = Store(org).Sources ?? [];
        var seen = new HashSet<(string, string)>();
        foreach (var link in app.SecretLinks)
        {
            if (!seen.Add((link.Service, link.Variable)) ||
                sources.SingleOrDefault(s => s.Id == link.Source) is not { } source ||
                !source.Permits(link, app.Definition) || link.Version > source.Current || !link.Pinned && link.Version != source.Current ||
                request.Starts.SingleOrDefault(r => r.Launch.Source?.Container?.ServiceName == link.Service)?.Variables is not { } values)
                return false;
            var index = Array.FindIndex(values, v => v.Name == link.Variable && v.Secret);
            if (index < 0 || values[index].Value != link.Reference.ToString("N") ||
                secrets.Resolve(org, env, source.Id, source.Active(link.Version)!) is not { } value) return false;
            values[index] = values[index] with { Value = value };
        }
        return true;
    }

    private static SharedSecret[]? Promote(SettingStore store, SecretRelease? release) => release is null ? store.Sources :
        store.Sources!.Select(s => s.Id == release.Source ? s with { Current = release.Version } : s).ToArray();

    // Recheck every protected input on a replacement, including an ordinary setting change.
    private Dictionary<string,string>? ProtectedValues(Guid org, SettingStore store, ContainerApplication app,
        string service, SecretRelease? release)
    {
        var values = new Dictionary<string,string>();
        foreach (var link in app.SecretLinks?.Where(l => l.Service == service) ?? [])
        {
            var source = store.Sources?.SingleOrDefault(s => s.Id == link.Source);
            if (source is null) return null;
            var selected = source.ForRelease(link, release);
            if (!source.Permits(selected, app.Definition) || source.Active(selected.Version) is not { } revision ||
                secrets.Resolve(org, environmentId!.Value, source.Id, revision) is not { } value) return null;
            values.Add(link.Variable, value);
        }
        return values;
    }
}

/// <summary>The key of the passwords that this runner makes can't be read or written.</summary>
internal sealed class PasswordKeyException(Exception cause) : Exception("The key of the passwords that Packboat makes can't be read or written.", cause);
